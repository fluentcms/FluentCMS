using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FluentCMS.Admin.EndToEnd;

// The members of a case, made as a front end makes them and not through the admin: a visitor registers through the Members
// API, verifies the address with the link of the mail the run's SMTP sink took, and signs in through the shop's code flow
// with PKCE on the hosted login page, each sign-in a session of the shop.
public sealed partial class EndToEndHost
{
    public const string ShopClient = "e2e-shop";

    public const string ShopName = "End-to-end shop";

    // No server holds it: the flow stops at the redirect, whose code is redeemed with the token endpoint.
    private const string ShopRedirect = "https://shop.test/signed-in";

    public async Task<Member> RegisterMemberAsync(string displayName)
    {
        var member = new Member($"member-{Guid.NewGuid():N}@example.com", NewPassword());
        using var client = Client();
        using (var registered = await client.PostAsJsonAsync(new Uri("api/members/v1/register", UriKind.Relative), new { email = member.Email, password = member.Password, displayName }, Token))
        {
            await ExpectAsync(registered, HttpStatusCode.Accepted, "Registering a member");
        }

        var token = await VerificationTokenAsync(member.Email);
        using (var verified = await client.PostAsJsonAsync(new Uri("api/members/v1/verify-email", UriKind.Relative), new { email = member.Email, token }, Token))
        {
            await ExpectAsync(verified, HttpStatusCode.NoContent, "Verifying a member");
        }

        using var api = await ManagementClientAsync();
        var found = await api.GetFromJsonAsync<JsonObject>(new Uri($"api/management/v1/members?search={Uri.EscapeDataString(member.Email)}", UriKind.Relative), Token);
        return member with { Id = found!["items"]!.AsArray().Single(item => (string?)item!["email"] == member.Email)!["id"]!.GetValue<Guid>() };
    }

    // One sign-in of the member through the shop, in a cookie jar of its own, so that each call is a session of its own.
    public async Task SignInMemberAsync(Member member)
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var authorize = "connect/authorize" + QueryString(new Dictionary<string, string>
        {
            ["client_id"] = ShopClient,
            ["response_type"] = "code",
            ["redirect_uri"] = ShopRedirect,
            ["scope"] = "openid profile",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["state"] = "e2e",
        });

        using var browser = CookieClient();
        using var challenge = await browser.GetAsync(new Uri(authorize, UriKind.Relative), Token);
        var login = challenge.Headers.Location ?? throw new InvalidOperationException($"The authorization answered {(int)challenge.StatusCode} with no redirect to the login page.");
        var page = await browser.GetStringAsync(login, Token);
        var form = new Dictionary<string, string>
        {
            ["Input.Email"] = member.Email,
            ["Input.Password"] = member.Password,
            ["__RequestVerificationToken"] = AntiforgeryToken().Match(page) is { Success: true } match
                ? WebUtility.HtmlDecode(match.Groups[1].Value)
                : throw new InvalidOperationException("The member login page has no antiforgery token."),
        };

        using var content = new FormUrlEncodedContent(form);
        var response = await browser.PostAsync(login, content, Token);
        for (var hops = 0; response.Headers.Location is { } next && !next.OriginalString.StartsWith(ShopRedirect, StringComparison.Ordinal); hops++)
        {
            response.Dispose();
            response = hops < 10 ? await browser.GetAsync(next, Token) : throw new InvalidOperationException("Too many redirects in the member's sign-in.");
        }

        string code;
        using (response)
        {
            code = response.Headers.Location is { } back ? Query(back, "code") ?? "" : "";
            if (code.Length == 0)
            {
                throw new InvalidOperationException($"The member's sign-in ended with {(int)response.StatusCode} and no code for the shop.");
            }
        }

        using var redeemed = await browser.PostAsync(new Uri("connect/token", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = ShopRedirect,
            ["client_id"] = ShopClient,
            ["code_verifier"] = verifier,
        }), Token);
        await ExpectAsync(redeemed, HttpStatusCode.OK, "Redeeming the member's code");
    }

    // The token of the member's verification link, once the mail has reached the sink; the mail is sent after the answer.
    private async Task<string> VerificationTokenAsync(string email)
    {
        string? token = null;
        await Ui.UntilAsync(
            () => (token = _smtp!.Messages
                .Where(message => message.Contains(email, StringComparison.OrdinalIgnoreCase))
                .Select(message => VerifyLink().Match(Decoded(message)))
                .Where(link => link.Success)
                .Select(link => Query(new Uri(link.Value), "token"))
                .FirstOrDefault()) is not null,
            $"a verification mail to {email} reaches the SMTP sink");
        return token!;
    }

    // The body as text, whether the mail went as quoted-printable or as base64.
    private static string Decoded(string message)
    {
        var parts = message.Split("\r\n\r\n", 2);
        var body = parts.Length == 2 ? parts[1] : message;
        if (parts[0].Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", "", StringComparison.Ordinal)));
        }

        return QuotedPrintable().Replace(body.Replace("=\r\n", "", StringComparison.Ordinal), hex => ((char)Convert.ToByte(hex.Groups[1].Value, 16)).ToString());
    }

    private HttpClient CookieClient()
    {
        var server = _certificates!.Server;
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate is not null && certificate.RawData.AsSpan().SequenceEqual(server.RawData),
        };
        return new HttpClient(handler) { BaseAddress = Origin, Timeout = TimeSpan.FromSeconds(30) };
    }

    private static string? Query(Uri address, string name) => System.Web.HttpUtility.ParseQueryString(address.Query)[name];

    private static string QueryString(Dictionary<string, string> values) =>
        "?" + string.Join('&', values.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

    private static async Task ExpectAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        if (response.StatusCode != expected)
        {
            throw new InvalidOperationException($"{what} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Token)}");
        }
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryToken();

    [GeneratedRegex(@"https://\S+/account/members/verify-email\?\S+")]
    private static partial Regex VerifyLink();

    [GeneratedRegex("=([0-9A-F]{2})")]
    private static partial Regex QuotedPrintable();
}

// A member of the members pool; the password is made per run and never written out.
public sealed record Member(string Email, string Password, Guid Id = default)
{
    public override string ToString() => Email;
}
