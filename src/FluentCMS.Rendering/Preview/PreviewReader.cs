using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// The reads of the preview. A draft is read on a client of its own that carries the token and never the app's key, at the
// address of the app's FluentCmsClient (AddHttpClient<FluentCmsClient>): the host refuses a request with both.
internal sealed class PreviewReader(IHttpClientFactory clients, IServiceProvider services, IOptions<RenderingOptions> options)
{
    public const string ClientName = "FluentCMS.Rendering.Preview";

    // The name AddHttpClient<FluentCmsClient> registers the app's client under.
    private const string AppClientName = nameof(FluentCmsClient);

    public FluentCmsClient DraftClient(string token)
    {
        var http = clients.CreateClient(ClientName);
        using (var app = clients.CreateClient(AppClientName))
        {
            http.BaseAddress = app.BaseAddress ?? throw MissingClient();
            http.Timeout = app.Timeout;
        }

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Preview", token);
        return new FluentCmsClient(http);
    }

    // Checked when the endpoints are mapped, so an app without the client stops at start.
    public void EnsureClient()
    {
        using var app = clients.CreateClient(AppClientName);
        if (app.BaseAddress is null)
        {
            throw MissingClient();
        }
    }

    // The path of the draft, built by the route from the draft's own fields. Null when the host refuses the token.
    public async Task<string?> DraftPathAsync(PreviewSession session, CancellationToken cancellationToken)
    {
        try
        {
            return await PathAsync(DraftClient(session.Token), session.Entry, QueryStatus.Draft, cancellationToken);
        }
        catch (FluentCmsProblemException problem) when (IsRefused(problem))
        {
            return null;
        }
    }

    // The path of the published entry, read with the app's key. Null when it is not published, cannot be read or its route
    // gives no local path.
    public async Task<string?> PublishedPathAsync(PreviewEntry entry, CancellationToken cancellationToken)
    {
        if (services.GetService<FluentCmsClient>() is not { } cms)
        {
            return null;
        }

        try
        {
            return await PathAsync(cms, entry, null, cancellationToken);
        }
        catch (Exception exception) when (exception is FluentCmsProblemException or HttpRequestException or TaskCanceledException or JsonException or NotSupportedException or PreviewRouteException
            && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // The host answers 401 for a token that is invalid or has ended, 403 for one without the read, and 400 or 404 with a
    // code of the API for a read outside its entry or an entry that is gone. A 400 or 404 without a code is not the API.
    public static bool IsRefused(FluentCmsProblemException problem) =>
        problem.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
        || (problem.Status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound && problem.Code is not null);

    private async Task<string> PathAsync(FluentCmsClient cms, PreviewEntry entry, QueryStatus? status, CancellationToken cancellationToken)
    {
        var route = options.Value.Routes.Find(entry.Type) ?? throw new InvalidOperationException($"The type '{entry.Type}' has no route.");
        var row = await cms.GetAsync<RouteRow>(entry.Type, entry.Id, new ContentQuery { Locale = entry.Locale, Status = status, Fields = route.Fields }, cancellationToken);
        if (row.Id != entry.Id)
        {
            throw new FluentCmsProblemException(HttpStatusCode.NotFound, "entry", null, "The host answered another entry.", [], null);
        }

        var fields = route.Fields.ToDictionary(field => field, field => ValueOf(row.Fields, field), StringComparer.Ordinal);
        try
        {
            return route.PathOf(new RouteEntry(entry.Type, entry.Id, entry.Locale, fields));
        }
        catch (Exception exception)
        {
            throw new PreviewRouteException(exception);
        }
    }

    // A field of the route by its path, such as slug or seo.slug; a value that is not a string, a number or a boolean is none.
    private static string? ValueOf(Dictionary<string, JsonElement>? fields, string path)
    {
        var parts = path.Split('.');
        if (fields is null || !fields.TryGetValue(parts[0], out var value))
        {
            return null;
        }

        foreach (var part in parts.Skip(1))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return null;
            }
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        };
    }

    private static InvalidOperationException MissingClient() =>
        new("Preview reads the draft from the host of the app's FluentCmsClient: register it with AddHttpClient<FluentCmsClient> and set its BaseAddress.");

    // The app's route failed or gave no local path for the entry's fields, which an author may have saved so.
    public sealed class PreviewRouteException(Exception inner) : Exception("The route gave no path of the site for the entry.", inner);

    private sealed class RouteRow : Entry
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Fields { get; set; }
    }
}
