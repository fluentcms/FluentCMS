using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace FluentCMS.Rendering;

public static partial class PreviewEndpointRouteBuilderExtensions
{
    private const string Malformed = "The preview link is malformed. Open the preview again from the admin.";

    // What the host puts in the address where the template says {token:post}: the admin posts the token itself.
    private const string PostedToken = "posted";

    // The host's code for a request that names a site its token is not of, or one that does not exist.
    private const string SiteOutsideTokenCode = "FCMS3121";

    // A token has to fit a cookie of 4 KB, so this leaves room for one and refuses anything else early.
    private const int MaxBodyBytes = 16 * 1024;

    private static readonly FormOptions PostedForm = new() { ValueCountLimit = 8, KeyLengthLimit = 256, ValueLengthLimit = MaxBodyBytes };

    // {Path}, which the type's preview template points to with type, id and locale: POST with the token in the form, or GET
    // with it in the query; and GET {Path}/exit.
    public static IEndpointConventionBuilder MapFluentCmsPreview(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var services = endpoints.ServiceProvider;
        var mapped = services.GetService<PreviewMapped>()
            ?? throw new InvalidOperationException("Call AddFluentCmsRendering before MapFluentCmsPreview.");
        var options = services.GetRequiredService<IOptions<RenderingOptions>>().Value;
        if (options.Preview.AdminOrigin is null)
        {
            throw new InvalidOperationException($"{RenderingOptions.Section}:Preview:AdminOrigin is not set; preview needs the origin of the FluentCMS admin that frames it.");
        }

        using (var scope = services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<PreviewReader>().EnsureClient();
        }

        mapped.IsMapped = true;
        var group = endpoints.MapGroup(options.Preview.Path);
        group.MapGet("", (RequestDelegate)StartAsync);
        group.MapPost("", (RequestDelegate)PostAsync);
        group.MapGet("/exit", (RequestDelegate)ExitAsync);
        return group;
    }

    internal static async Task StartAsync(HttpContext context)
    {
        // The admin's published view opens the same template without its token.
        if (!context.Request.Query.TryGetValue("token", out var token))
        {
            await ExitAsync(context);
            return;
        }

        if (token == PostedToken)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, "The preview token did not reach the site: a redirect or a login in front of it dropped the form that the admin posted. The preview template needs the final address of the site's preview.");
            return;
        }

        if (await StartAsync(context, token) && context.RequestServices.GetRequiredService<PreviewMapped>().IsFirstTokenInAddress())
        {
            var logger = Logger(context);
            var type = context.Request.Query["type"].ToString();
            TokenInAddress(logger, type);
        }
    }

    // The preview token is what proves the post, which comes from another site, so there is no antiforgery token to ask for.
    // The token in the address, if any, is not read.
    internal static async Task PostAsync(HttpContext context) =>
        await StartAsync(context, await PostedTokenAsync(context.Request));

    // Null for a body that is not a form with a token, or that is over the limit.
    private static async Task<string?> PostedTokenAsync(HttpRequest request)
    {
        if (request.ContentLength > MaxBodyBytes
            || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !type.MediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A chunked body has no Content-Length, so the server counts it as it arrives.
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxBodyBytes;
        }

        try
        {
            var form = await request.ReadFormAsync(PostedForm, request.HttpContext.RequestAborted);
            return form["token"];
        }
        catch (Exception exception) when (exception is InvalidDataException or BadHttpRequestException)
        {
            return null;
        }
    }

    // The token reads the draft, which proves it for that entry and locale; the cookie keeps it for the token's remaining
    // life, and the redirect goes to the path the route builds from the draft's own fields, never from the query. True when
    // the preview started.
    private static async Task<bool> StartAsync(HttpContext context, string? token)
    {
        var query = context.Request.Query;

        // The admin opens the link in its frame, and the cookie is partitioned under the admin's site, so it reaches only
        // that frame. A link opened any other way, such as one sent to a visitor, would show the draft on the site itself.
        if (context.Request.Headers["Sec-Fetch-Dest"].ToString() is not ("iframe" or "frame"))
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "A preview opens in the preview pane of the admin.");
            return false;
        }

        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        if (PreviewSession.Parse(token, query["type"], query["id"], query["locale"], options) is not { } session)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Malformed);
            return false;
        }

        if (session.Lifetime(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()) is not { } lifetime)
        {
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "The preview token has ended. Open the preview again from the admin.");
            return false;
        }

        if (session.ToCookie() is not { } cookie)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Malformed);
            return false;
        }

        string path;
        try
        {
            path = await context.RequestServices.GetRequiredService<PreviewReader>().DraftPathAsync(session, context.RequestAborted);
        }
        catch (FluentCmsProblemException problem) when (PreviewReader.IsRefused(problem))
        {
            // Anyone can send a made-up token, so the same refusal is a warning once an hour.
            var cause = CauseOf(problem);
            var level = context.RequestServices.GetRequiredService<WarnedFailures>().LevelOf($"preview:{session.Entry.Type}:{cause}");
            var logger = Logger(context);
            var hint = SiteHint(problem, options.Preview.Site);
            TokenRefused(logger, level, session.Entry.Type, cause, hint);
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "The preview token was refused for this entry and locale. Open the preview again from the admin.");
            return false;
        }
        catch (FluentCmsProblemException problem) when (PreviewReader.IsQueryRefused(problem) && !context.RequestAborted.IsCancellationRequested)
        {
            QueryRefused(Logger(context), session.Entry.Type, CauseOf(problem));
            await RefuseAsync(context, StatusCodes.Status500InternalServerError, "The site could not read the draft. Its log names the cause.");
            return false;
        }
        catch (Exception exception) when (exception is FluentCmsProblemException or HttpRequestException or TaskCanceledException or JsonException or NotSupportedException
            && !context.RequestAborted.IsCancellationRequested)
        {
            HostFailed(Logger(context), CauseOf(exception));
            await RefuseAsync(context, StatusCodes.Status502BadGateway, "The FluentCMS host could not check the preview. Try again in a moment.");
            return false;
        }
        catch (PreviewReader.PreviewRouteException failure)
        {
            // The route failed or refused what it built from the draft's fields, such as a slug that would leave the site.
            var refusal = RouteRefusal.OfDraft(failure.InnerException!);

            // Counted apart, so that unfinished drafts hide no real fault.
            var place = failure.IsUnfinished ? "preview-unfinished" : "preview-path";
            var level = context.RequestServices.GetRequiredService<WarnedFailures>().LevelOf($"{place}:{session.Entry.Type}", refusal.Kind, session.Entry.Id);
            if (failure.IsUnfinished && level == LogLevel.Warning)
            {
                level = LogLevel.Information;
            }

            var logger = Logger(context);
            var thrown = refusal.ExceptionFor(logger, level);
            NoPath(logger, level, thrown, session.Entry.Type, refusal.Text, session.Entry.Id);
            await RefuseAsync(context, StatusCodes.Status400BadRequest, "The draft has no path on this site, so it cannot be previewed here.");
            return false;
        }

        PreviewCookie.Start(context.Response, cookie, lifetime);
        Redirect(context, path);
        return true;
    }

    // A plain GET link, since it only ends the visitor's own preview. It goes to the published page of the entry the query
    // or the cookie names, or to the site's root when there is none.
    internal static async Task ExitAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var query = context.Request.Query;
        var entry = EntryOf(query["type"], query["id"], query["locale"], options) ?? PreviewCookie.Read(context.Request, options)?.Entry;
        PreviewCookie.End(context.Response);

        string? path = null;
        try
        {
            path = entry is null ? null : await context.RequestServices.GetRequiredService<PreviewReader>().PublishedPathAsync(entry, context.RequestAborted);
        }
        catch (PreviewReader.PreviewRouteException failure)
        {
            // Said as of a draft, with nothing of the entry. No warning, since the preview did end.
            var refusal = RouteRefusal.OfDraft(failure.InnerException!);
            var level = context.RequestServices.GetRequiredService<WarnedFailures>().LevelOf($"preview-exit:{entry!.Type}", refusal.Kind, entry.Id) == LogLevel.Warning ? LogLevel.Information : LogLevel.Debug;
            var logger = Logger(context);
            var thrown = refusal.ExceptionFor(logger, level);
            NoPublishedPath(logger, level, thrown, entry.Type, refusal.Text, entry.Id);
        }

        Redirect(context, path ?? "/");
    }

    private static PreviewEntry? EntryOf(string? type, string? id, string? locale, RenderingOptions options) =>
        type is not null && options.Routes.Find(type) is not null && Guid.TryParseExact(id, "D", out var entry)
        && PreviewSession.SiteLocale(locale, options) is { } siteLocale
            ? new PreviewEntry(type, entry, siteLocale)
            : null;

    private static Task RefuseAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        Secure(context);
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message, context.RequestAborted);
    }

    // A relative Location, so no Host header makes it absolute: the route's path below the app's PathBase, joined before it
    // is escaped, since a header holds ASCII only. A PathBase of '/', which a proxy's X-Forwarded-Prefix may set, joined
    // by hand would make //host of a slug; whatever the join gives, a Location that a browser reads as another host is '/'.
    internal static string LocationOf(PathString pathBase, string path)
    {
        var location = pathBase.Add(PathString.FromUriComponent(path)).ToUriComponent();
        return location.Length == 0 || location[0] != '/' || location.StartsWith("//", StringComparison.Ordinal) || location.StartsWith("/\\", StringComparison.Ordinal)
            ? "/"
            : location;
    }

    private static void Redirect(HttpContext context, string path)
    {
        context.Response.StatusCode = StatusCodes.Status303SeeOther;
        Secure(context);
        context.Response.Headers.Location = LocationOf(context.Request.PathBase, path);
    }

    // The headers of a preview, also where the middleware did not see the endpoints' path, as under a PathBase that the
    // app's own middleware sets.
    private static void Secure(HttpContext context) =>
        PreviewHeaders.Apply(context.Response.Headers, context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value.Preview.AdminOrigin!);

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PreviewEndpointRouteBuilderExtensions));

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview: the admin sent the preview token in the address, where access logs record it. With a host and an admin of 1.4.0 or later, {{token:post}} in place of {{token}} in a preview template, such as that of '{Type}', keeps it out.")]
    private static partial void TokenInAddress(ILogger logger, string type);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview: the FluentCMS host could not check the token: {Cause}.")]
    private static partial void HostFailed(ILogger logger, string cause);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview: the FluentCMS host refused the app's read of the draft of '{Type}', not the token: {Cause}. Check the fields of the type's route.")]
    private static partial void QueryRefused(ILogger logger, string type, string cause);

    [LoggerMessage("Preview: the FluentCMS host refused the token for the draft of '{Type}': {Cause}.{SiteHint}")]
    private static partial void TokenRefused(ILogger logger, LogLevel level, string type, string cause, string siteHint);

    [LoggerMessage("Preview: the route of '{Type}' {Result} for the entry {Id}, so its draft cannot be previewed; a path of the site starts with a single '/' and has no spaces.")]
    private static partial void NoPath(ILogger logger, LogLevel level, Exception? exception, string type, string result, Guid id);

    [LoggerMessage("Preview: the route of '{Type}' {Result} for the published entry {Id}, so the end of its preview went to the site's root; a path of the site starts with a single '/' and has no spaces.")]
    private static partial void NoPublishedPath(ILogger logger, LogLevel level, Exception? exception, string type, string result, Guid id);

    // A site that is misspelled refuses every token, as one of another site is refused.
    private static string SiteHint(FluentCmsProblemException problem, string? site) =>
        site is not null ? $" The draft was read in the site '{site}' of {RenderingOptions.Section}:Preview:Site{(problem.Code == SiteOutsideTokenCode ? ": the token is of another site, or no site has this slug or id" : "")}."
        : problem.Code == SiteOutsideTokenCode ? " The token is not of the site that the app's client names in X-Cms-Site, or no site has that slug or id."
        : "";

    // What went wrong, for the log: never the token and never the request's query.
    private static string CauseOf(Exception exception) => exception switch
    {
        FluentCmsProblemException problem => $"the host answered {(int)problem.Status}{(problem.Code is null ? "" : $" ({problem.Code})")}",
        HttpRequestException request => $"{request.GetType().Name} ({request.HttpRequestError})",
        _ => exception.GetType().Name,
    };
}

// Set when the endpoints are mapped: in an app that does not preview, the preview cookie means nothing.
internal sealed class PreviewMapped
{
    private int tokenInAddress;

    public bool IsMapped { get; set; }

    // True once for the app, so that the hint of the log is not repeated on every preview.
    public bool IsFirstTokenInAddress() => Interlocked.Exchange(ref tokenInAddress, 1) == 0;
}
