using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

public static partial class PreviewEndpointRouteBuilderExtensions
{
    private const string Malformed = "The preview link is malformed. Open the preview again from the admin.";

    // GET {Path}, which the type's preview template points to with type, id, locale and token, and GET {Path}/exit.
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
        group.MapGet("/exit", (RequestDelegate)ExitAsync);
        return group;
    }

    // The token reads the draft, which proves it for that entry and locale; the cookie keeps it for the token's remaining
    // life, and the redirect goes to the path the route builds from the draft's own fields, never from the query.
    internal static async Task StartAsync(HttpContext context)
    {
        var query = context.Request.Query;

        // The admin's published view opens the same template without its token.
        if (!query.ContainsKey("token"))
        {
            await ExitAsync(context);
            return;
        }

        // The admin opens the link in its frame, and the cookie is partitioned under the admin's site, so it reaches only
        // that frame. A link opened any other way, such as one sent to a visitor, would show the draft on the site itself.
        if (context.Request.Headers["Sec-Fetch-Dest"].ToString() is not ("iframe" or "frame"))
        {
            await RefuseAsync(context, StatusCodes.Status403Forbidden, "A preview opens in the preview pane of the admin.");
            return;
        }

        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        if (PreviewSession.Parse(query["token"], query["type"], query["id"], query["locale"], options) is not { } session)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Malformed);
            return;
        }

        if (session.Lifetime(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()) is not { } lifetime)
        {
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "The preview token has ended. Open the preview again from the admin.");
            return;
        }

        if (session.ToCookie() is not { } cookie)
        {
            await RefuseAsync(context, StatusCodes.Status400BadRequest, Malformed);
            return;
        }

        string? path;
        try
        {
            path = await context.RequestServices.GetRequiredService<PreviewReader>().DraftPathAsync(session, context.RequestAborted);
        }
        catch (FluentCmsProblemException problem) when (PreviewReader.IsQueryRefused(problem) && !context.RequestAborted.IsCancellationRequested)
        {
            QueryRefused(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PreviewEndpointRouteBuilderExtensions)), session.Entry.Type, CauseOf(problem));
            await RefuseAsync(context, StatusCodes.Status500InternalServerError, "The site could not read the draft. Its log names the cause.");
            return;
        }
        catch (Exception exception) when (exception is FluentCmsProblemException or HttpRequestException or TaskCanceledException or JsonException or NotSupportedException
            && !context.RequestAborted.IsCancellationRequested)
        {
            HostFailed(context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PreviewEndpointRouteBuilderExtensions)), CauseOf(exception));
            await RefuseAsync(context, StatusCodes.Status502BadGateway, "The FluentCMS host could not check the preview. Try again in a moment.");
            return;
        }
        catch (PreviewReader.PreviewRouteException)
        {
            // The route refused what it built from the draft's fields, such as a slug that would leave the site.
            await RefuseAsync(context, StatusCodes.Status400BadRequest, "The draft has no path on this site, so it cannot be previewed here.");
            return;
        }

        if (path is null)
        {
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, "The preview token was refused for this entry and locale. Open the preview again from the admin.");
            return;
        }

        PreviewCookie.Start(context.Response, cookie, lifetime);
        Redirect(context, path);
    }

    // A plain GET link, since it only ends the visitor's own preview. It goes to the published page of the entry the query
    // or the cookie names, or to the site's root when there is none.
    internal static async Task ExitAsync(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RenderingOptions>>().Value;
        var query = context.Request.Query;
        var entry = EntryOf(query["type"], query["id"], query["locale"], options) ?? PreviewCookie.Read(context.Request, options)?.Entry;
        PreviewCookie.End(context.Response);

        var path = entry is null ? null : await context.RequestServices.GetRequiredService<PreviewReader>().PublishedPathAsync(entry, context.RequestAborted);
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview: the FluentCMS host could not check the token: {Cause}.")]
    private static partial void HostFailed(ILogger logger, string cause);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview: the FluentCMS host refused the app's read of the draft of '{Type}', not the token: {Cause}. Check the fields of the type's route.")]
    private static partial void QueryRefused(ILogger logger, string type, string cause);

    // What went wrong, for the log: never the token and never the request's query.
    private static string CauseOf(Exception exception) => exception switch
    {
        FluentCmsProblemException problem => $"the host answered {(int)problem.Status}{(problem.Code is null ? "" : $" ({problem.Code})")}",
        HttpRequestException request => $"{request.GetType().Name} ({request.HttpRequestError})",
        _ => exception.GetType().Name,
    };
}

// Set when the endpoints are mapped: the headers of the preview are written only for an app that previews.
internal sealed class PreviewMapped
{
    public bool IsMapped { get; set; }
}
