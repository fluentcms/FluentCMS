using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// The reads of the preview. A draft is read on a client of its own that carries the token and never the app's key, at the
// address of the app's FluentCmsClient (AddHttpClient<FluentCmsClient>): the host refuses a request with both. It names the
// site of Preview:Site, else that of the default headers of the app's client, so that the host refuses a token of another
// one. The handlers of the app's client are left out: one may add the key, keep the draft as a published answer or log
// the token. Those of ConfigureHttpClientDefaults run here too.
internal sealed class PreviewReader(IHttpClientFactory clients, IServiceProvider services, IOptions<RenderingOptions> options)
{
    public const string ClientName = "FluentCMS.Rendering.Preview";

    private const string OutsideTokenCode = "FCMS3028";
    private const string InvalidTokenCode = "FCMS3029";
    private const string ExpiredTokenCode = "FCMS3030";

    private const string SiteHeader = "X-Cms-Site";

    // The name AddHttpClient<FluentCmsClient> registers the app's client under.
    private const string AppClientName = nameof(FluentCmsClient);

    public FluentCmsClient DraftClient(string token)
    {
        var http = clients.CreateClient(ClientName);
        using (var app = clients.CreateClient(AppClientName))
        {
            http.BaseAddress = app.BaseAddress ?? throw MissingClient();
            http.Timeout = app.Timeout;
            IEnumerable<string>? site = options.Value.Preview.Site is { } stated ? [stated]
                : app.DefaultRequestHeaders.TryGetValues(SiteHeader, out var named) ? named
                : null;
            if (site is not null)
            {
                http.DefaultRequestHeaders.Remove(SiteHeader);
                http.DefaultRequestHeaders.TryAddWithoutValidation(SiteHeader, site);
            }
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

    // The path of the draft, built by the route from the draft's own fields.
    public Task<string> DraftPathAsync(PreviewSession session, CancellationToken cancellationToken) =>
        PathAsync(DraftClient(session.Token), session.Entry, QueryStatus.Draft, cancellationToken);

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

    // The host answers 401 for a token that is invalid or has ended, 403 for one without the read or a read outside its
    // entry, and 404 with a code of the API for an entry that is gone. A 400 is the app's own query, such as a field of a
    // route that the type does not have, unless it carries a code of the preview token. A 404 without a code is not the API.
    public static bool IsRefused(FluentCmsProblemException problem) =>
        problem.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
        || (problem.Status is HttpStatusCode.NotFound && problem.Code is not null)
        || (problem.Status is HttpStatusCode.BadRequest && problem.Code is OutsideTokenCode or InvalidTokenCode or ExpiredTokenCode);

    // The host refused the query the app built, which no other token would change. A 400 without a code is not the API,
    // such as a proxy's.
    public static bool IsQueryRefused(FluentCmsProblemException problem) =>
        problem.Status is HttpStatusCode.BadRequest && problem.Code is not null && !IsRefused(problem);

    private async Task<string> PathAsync(FluentCmsClient cms, PreviewEntry entry, QueryStatus? status, CancellationToken cancellationToken)
    {
        var route = options.Value.Routes.Find(entry.Type) ?? throw new InvalidOperationException($"The type '{entry.Type}' has no route.");
        var row = await cms.GetAsync<RouteRow>(entry.Type, entry.Id, new ContentQuery { Locale = entry.Locale, Status = status, Fields = route.Fields }, cancellationToken);
        if (row.Id != entry.Id)
        {
            throw new FluentCmsProblemException(HttpStatusCode.NotFound, "entry", null, "The host answered another entry.", [], null);
        }

        var values = ContentRoutes.RowOf(row);
        var fields = route.Fields.ToDictionary(field => field, field => ContentRoute.ValueOf(values, field), StringComparer.Ordinal);
        try
        {
            return route.PathOf(new RouteEntry(entry.Type, entry.Id, entry.Locale, fields));
        }
        catch (Exception exception)
        {
            throw new PreviewRouteException(exception, exception is NullReferenceException or ArgumentNullException && fields.ContainsValue(null));
        }
    }

    private static InvalidOperationException MissingClient() =>
        new("Preview reads the draft from the host of the app's FluentCmsClient: register it with AddHttpClient<FluentCmsClient> and set its BaseAddress.");

    // The app's route failed or gave no local path for the entry's fields, which an author may have saved so.
    public sealed class PreviewRouteException(Exception inner, bool isUnfinished) : Exception("The route gave no path of the site for the entry.", inner)
    {
        // The route met the null of a field that the entry has no value for yet.
        public bool IsUnfinished { get; } = isUnfinished;
    }

    private sealed class RouteRow : Entry
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Fields { get; set; }
    }
}
