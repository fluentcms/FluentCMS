using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Api.OpenApi;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Idempotency;
using FluentCMS.Core.Identity.PreviewTokens;
using FluentCMS.Localization;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace FluentCMS.Core.Api.Management;

// The content group of spec 4.10: every operation of IContentService over HTTP, as the request's principal. The routes
// carry identity and intent only, and the content service decides the rest. Reads default to the draft, which is what
// an editor works on, and answer an unknown type and one the principal cannot read with the same 404, as Delivery does.
// A write leaves an unreadable type to the engine, since a principal may hold a write without the read. Every entry the
// group answers is in the Management shape, with the pending schedules of its locale.
internal static class ContentEndpoints
{
    private const string NoAutosave = "Nothing is kept.";

    private static readonly string Prefix = FluentCmsEndpointGroups.Prefixes.Single(item => item.Group == FluentCmsEndpointGroup.Management).Prefix;

    public static IServiceCollection AddManagementContentApi(this IServiceCollection services) =>
        services.AddFluentCmsEndpoints(FluentCmsEndpointGroup.Management, Map);

    private static void Map(RouteGroupBuilder management)
    {
        var content = management.MapGroup("/content/{type}").WithFluentCmsOperation(Origin.Api).RequireManagementScope()
            .AddEndpointFilter((context, next) =>
            {
                context.HttpContext.RequestServices.GetRequiredService<ManagementShape>().Asked = true;
                return next(context);
            });

        content.MapGet("", ListAsync)
            .Describe(new("list", "Lists the entries, drafts unless status=published is asked") { Query = ContentParameters.List, Response = ContentPayload.List });
        content.MapPost("", CreateAsync)
            .Describe(new("create", "Creates an entry as a draft") { Request = ContentPayload.Entry, Status = StatusCodes.Status201Created, Idempotent = true });
        content.MapPost("/bulk", BulkAsync)
            .Describe(new("bulk", "Applies one operation to the entries listed or matched by the filter") { Query = ContentParameters.Filter, Request = ContentPayload.Bulk, Response = ContentPayload.Bulk, Idempotent = true });
        content.MapGet("/trash", ListTrashAsync)
            .Describe(new("listTrash", "Lists the entries in the trash") { Query = ContentParameters.List, Response = ContentPayload.List });
        content.MapPost("/trash/{id}/restore", RestoreAsync)
            .Describe(new("restore", "Restores an entry from the trash"));
        content.MapDelete("/trash/{id}", PurgeAsync)
            .Describe(new("purge", "Deletes an entry in the trash for good") { Response = ContentPayload.None, Status = StatusCodes.Status204NoContent });

        content.MapGet("/autosave", GetNewAutosaveAsync)
            .Describe(new("getNewAutosave", "Reads what the signed-in user typed for an entry not created yet and has not saved") { Response = ContentPayload.Autosave, Empty = NoAutosave });
        content.MapPut("/autosave", SetNewAutosaveAsync)
            .Describe(new("setNewAutosave", "Keeps what the signed-in user typed for an entry not created yet") { Request = ContentPayload.Autosave, Response = ContentPayload.Autosave, IfMatch = ContentPrecondition.Tag });
        content.MapDelete("/autosave", RemoveNewAutosaveAsync)
            .Describe(new("removeNewAutosave", "Removes what the signed-in user typed for an entry not created yet") { Response = ContentPayload.None, Status = StatusCodes.Status204NoContent, IfMatch = ContentPrecondition.Tag });

        content.MapGet("/{id}", GetAsync)
            .Describe(new("get", "Reads an entry, its draft unless status=published is asked") { Query = ContentParameters.Single });
        content.MapPut("/{id}", UpdateAsync)
            .Describe(new("update", "Replaces the draft") { Query = ContentParameters.ReadFallback, Request = ContentPayload.Entry, IfMatch = ContentPrecondition.Required });
        content.MapPatch("/{id}", PatchAsync)
            .Describe(new("patch", "Applies a JSON merge patch to the draft") { Request = ContentPayload.Entry, IfMatch = ContentPrecondition.Required });
        content.MapDelete("/{id}", DeleteAsync)
            .Describe(new("delete", "Moves an entry to the trash") { Response = ContentPayload.None, Status = StatusCodes.Status204NoContent });

        content.MapPost("/{id}/publish", PublishAsync)
            .Describe(new("publish", "Publishes the draft") { Query = ContentParameters.BypassGate, Response = ContentPayload.Published, IfMatch = ContentPrecondition.Optional });
        content.MapPost("/{id}/unpublish", UnpublishAsync)
            .Describe(new("unpublish", "Withdraws the published version"));
        content.MapPost("/{id}/discard", DiscardAsync)
            .Describe(new("discard", "Discards the draft and goes back to the published version") { IfMatch = ContentPrecondition.Optional });
        content.MapPost("/{id}/schedule", ScheduleAsync)
            .Describe(new("schedule", "Schedules a publish or an unpublish") { Request = ContentPayload.Schedule, Response = ContentPayload.Schedule });
        content.MapDelete("/{id}/schedule/{action}", CancelScheduleAsync)
            .Describe(new("cancelSchedule", "Cancels a scheduled publish or unpublish") { Response = ContentPayload.None, Status = StatusCodes.Status204NoContent });

        content.MapPost("/{id}/preview-token", PreviewTokenAsync)
            .Describe(new("previewToken", "Mints a short-lived token that reads this entry's draft on the Delivery API") { Request = ContentPayload.PreviewToken, Response = ContentPayload.PreviewToken });

        content.MapGet("/{id}/autosave", GetAutosaveAsync)
            .Describe(new("getAutosave", "Reads what the signed-in user changed in the entry and has not saved") { Response = ContentPayload.Autosave, Empty = NoAutosave });
        content.MapPut("/{id}/autosave", SetAutosaveAsync)
            .Describe(new("setAutosave", "Keeps what the signed-in user changed in the entry, beside its draft") { Request = ContentPayload.Autosave, Response = ContentPayload.Autosave, IfMatch = ContentPrecondition.Tag });
        content.MapDelete("/{id}/autosave", RemoveAutosaveAsync)
            .Describe(new("removeAutosave", "Removes what the signed-in user changed in the entry and has not saved") { Response = ContentPayload.None, Status = StatusCodes.Status204NoContent, IfMatch = ContentPrecondition.Tag });

        content.MapGet("/{id}/versions", VersionsAsync)
            .Describe(new("listVersions", "Lists the versions of one locale, newest first") { Query = ContentParameters.Limit, Response = ContentPayload.Versions });
        content.MapGet("/{id}/versions/{number}", VersionAsync)
            .Describe(new("getVersion", "Reads a version") { ETag = false });
        content.MapPost("/{id}/versions/{number}/restore", RestoreVersionAsync)
            .Describe(new("restoreVersion", "Makes a version the draft") { IfMatch = ContentPrecondition.Optional });
        content.MapGet("/{id}/versions/{from}/diff/{to}", DiffAsync)
            .Describe(new("diff", "Compares two versions") { Response = ContentPayload.Diff });
    }

    private static Task<IResult> ListAsync(string type, HttpContext httpContext, [FromServices] IContentService content) =>
        ReadAsync(httpContext, type, async () =>
            Results.Json(ContentJson.List(await content.QueryAsync(type, Query(httpContext, single: false), httpContext.RequestAborted))));

    // A draft read says whether its publish would be let through, and whether its last schedule was refused; a list does not,
    // which would ask for every entry, and nor does a read that names its fields, which answers those alone. The gates come
    // last: one that runs past its time is left running, and may still use the services of the request.
    private static Task<IResult> GetAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content, [FromServices] ContentService core) =>
        ReadAsync(httpContext, type, async () =>
        {
            var options = RequestQuery.Options(Query(httpContext, single: true));
            var entryId = EntryId(id);
            var entry = await content.GetAsync(type, entryId, options, httpContext.RequestAborted) ?? throw new EntryNotFoundException(type, entryId);
            if (options is { Status: QueryStatus.Draft, Select.Count: 0 })
            {
                if (await core.ReadRefusedScheduleAsync(type, entryId, options.Locale, httpContext.RequestAborted) is { } refused)
                {
                    entry[ContentService.RefusedScheduleKey] = refused;
                }

                if (await core.ReadPublishGateAsync(type, entryId, options.Locale, httpContext.RequestAborted) is { } gate)
                {
                    entry[ContentService.PublishGateKey] = gate;
                }
            }

            return Entry(httpContext, entry, versioned: options.Status == QueryStatus.Draft);
        });

    private static Task<IResult> CreateAsync(string type, HttpContext httpContext, [FromServices] IContentService content, [FromServices] SchemaModel schema) =>
        WriteAsync(httpContext, type, async () =>
        {
            var body = RequestBody.Document(await RequestBody.ObjectAsync(httpContext.Request));
            var created = await content.CreateAsync(type, body, httpContext.RequestAborted);

            // A site named in the query stays in the Location, which would otherwise read the default site.
            var name = schema.FindContentType(type)!.Name;
            var site = httpContext.Request.Query[RequestBridge.SiteParameter] is [{ } named] && !string.IsNullOrWhiteSpace(named)
                ? $"?{RequestBridge.SiteParameter}={Uri.EscapeDataString(named.Trim())}"
                : "";
            httpContext.Response.Headers.Location = $"{httpContext.Request.PathBase}{Prefix}/content/{Uri.EscapeDataString(name)}/{created.Get<Guid>("id"):D}{site}";
            return Entry(httpContext, created, statusCode: StatusCodes.Status201Created);
        },
        idempotent: true,
        replay: stored => ReplayCreateAsync(httpContext, type, stored, content));

    // A repeated create answers the entry it made as the caller may read it now, so that a grant narrowed since then is not
    // got round by a retry (#4064). An entry it can no longer read, deleted or out of its reach, is answered without a body:
    // the status and Location still say that the write happened, so that the client does not create it again.
    private static async Task<IResult> ReplayCreateAsync(HttpContext httpContext, string type, StoredResponse stored, IContentService content)
    {
        if (stored.Headers.TryGetValue(HeaderNames.Location, out var location))
        {
            httpContext.Response.Headers.Location = location;
        }

        var entry = await TypeAccess.ReadableOrNullAsync(httpContext, type) is ({ } schemaType, { } access) && access.CanReadDraft(schemaType) && CreatedId(stored.Body) is { } id
            ? await content.GetAsync(type, id, new GetOptions { Status = QueryStatus.Draft, Fallback = LocaleFallback.None }, httpContext.RequestAborted)
            : null;
        return entry is null ? Results.StatusCode(stored.Status) : Entry(httpContext, entry, statusCode: stored.Status);
    }

    private static Guid? CreatedId(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("id", out var id) && id.TryGetGuid(out var value) ? value : null;
    }

    private static Task<IResult> UpdateAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var expected = IfMatch.Required(httpContext.Request);
            var options = ContentRequests.Update(httpContext.Request);
            var body = RequestBody.Document(await RequestBody.ObjectAsync(httpContext.Request));
            return Entry(httpContext, await content.UpdateAsync(type, entryId, body, expected, options, httpContext.RequestAborted));
        },
        fallback: true);

    private static Task<IResult> PatchAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var expected = IfMatch.Required(httpContext.Request);
            var patch = RequestBody.Document(await RequestBody.ObjectAsync(httpContext.Request));
            return Entry(httpContext, await content.PatchAsync(type, entryId, patch, expected, httpContext.RequestAborted));
        });

    private static Task<IResult> DeleteAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            await content.DeleteAsync(type, EntryId(id), httpContext.RequestAborted);
            return Results.NoContent();
        },
        oneLocale: false);

    private static Task<IResult> PublishAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var options = new PublishOptions { ExpectedVersion = IfMatch.Optional(httpContext.Request), BypassGate = ContentRequests.BypassGate(httpContext.Request) };
            var result = await content.PublishAsync(type, entryId, options, httpContext.RequestAborted);
            SetETag(httpContext, result.Entry);
            return Results.Json(ManagementJson.Published(result));
        },
        bypassGate: true);

    private static Task<IResult> UnpublishAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
            Entry(httpContext, await content.UnpublishAsync(type, EntryId(id), cancellationToken: httpContext.RequestAborted)));

    private static Task<IResult> DiscardAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            return Entry(httpContext, await content.DiscardDraftAsync(type, entryId, new LocaleWriteOptions { ExpectedVersion = IfMatch.Optional(httpContext.Request) }, httpContext.RequestAborted));
        });

    private static Task<IResult> ScheduleAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var request = ContentRequests.Schedule(await RequestBody.ObjectAsync(httpContext.Request));
            return Results.Json(ManagementJson.Schedule(await content.ScheduleAsync(type, entryId, request, cancellationToken: httpContext.RequestAborted)));
        });

    private static Task<IResult> CancelScheduleAsync(string type, string id, string action, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            await content.CancelScheduleAsync(type, entryId, ContentRequests.Action(action), cancellationToken: httpContext.RequestAborted);
            return Results.NoContent();
        });

    // The body is optional. The token reads the site the request is in.
    private static async Task<IResult> PreviewTokenAsync(string type, string id, HttpContext httpContext, [FromServices] PreviewTokenService tokens)
    {
        await TypeAccess.EnsureReadableAsync(httpContext, type);
        ContentRequests.OnlyParameters(httpContext.Request, filter: false);
        var body = httpContext.Request.ContentLength == 0 || (httpContext.Request.ContentLength is null && string.IsNullOrEmpty(httpContext.Request.ContentType))
            ? (System.Text.Json.JsonElement?)null
            : await RequestBody.ObjectAsync(httpContext.Request);
        var issued = await tokens.MintAsync(type, EntryId(id), ContentRequests.PreviewToken(body), httpContext.RequestAborted);
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Json(ManagementJson.PreviewToken(issued));
    }

    private static Task<IResult> GetNewAutosaveAsync(string type, HttpContext httpContext, [FromServices] ContentService core) =>
        ReadAutosaveAsync(httpContext, type, null, core);

    private static Task<IResult> SetNewAutosaveAsync(string type, HttpContext httpContext, [FromServices] ContentService core) =>
        WriteAutosaveAsync(httpContext, type, null, core);

    private static Task<IResult> RemoveNewAutosaveAsync(string type, HttpContext httpContext, [FromServices] ContentService core) =>
        DeleteAutosaveAsync(httpContext, type, null, core);

    private static Task<IResult> GetAutosaveAsync(string type, string id, HttpContext httpContext, [FromServices] ContentService core) =>
        ReadAutosaveAsync(httpContext, type, id, core);

    private static Task<IResult> SetAutosaveAsync(string type, string id, HttpContext httpContext, [FromServices] ContentService core) =>
        WriteAutosaveAsync(httpContext, type, id, core);

    private static Task<IResult> RemoveAutosaveAsync(string type, string id, HttpContext httpContext, [FromServices] ContentService core) =>
        DeleteAutosaveAsync(httpContext, type, id, core);

    private static Task<IResult> ReadAutosaveAsync(HttpContext httpContext, string type, string? id, ContentService core) =>
        VersionReadAsync(httpContext, type, async () =>
            await core.GetAutosaveAsync(type, AutosaveEntry(id), httpContext.RequestAborted) is { } kept ? Autosave(httpContext, kept) : Results.NoContent());

    private static Task<IResult> WriteAutosaveAsync(HttpContext httpContext, string type, string? id, ContentService core) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = AutosaveEntry(id);
            var expected = IfMatch.RequiredTag(httpContext.Request);
            var (baseVersion, fields) = ContentRequests.Autosave(await RequestBody.ObjectAsync(httpContext.Request));
            return Autosave(httpContext, await core.SetAutosaveAsync(type, entryId, baseVersion, fields, expected, httpContext.RequestAborted));
        });

    private static Task<IResult> DeleteAutosaveAsync(HttpContext httpContext, string type, string? id, ContentService core) =>
        WriteAsync(httpContext, type, async () =>
        {
            await core.RemoveAutosaveAsync(type, AutosaveEntry(id), IfMatch.RequiredTag(httpContext.Request), httpContext.RequestAborted);
            return Results.NoContent();
        });

    private static Guid? AutosaveEntry(string? id) => id is null ? null : EntryId(id);

    private static IResult Autosave(HttpContext httpContext, AutosaveInfo autosave)
    {
        httpContext.Response.Headers.ETag = $"\"{autosave.Tag}\"";
        return Results.Json(ManagementJson.Autosave(autosave));
    }

    private static Task<IResult> VersionsAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        VersionReadAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var limit = ContentRequests.Limit(httpContext.Request);
            return Results.Json(ManagementJson.Versions(await content.GetVersionsAsync(type, entryId, limit: limit, cancellationToken: httpContext.RequestAborted)));
        },
        limit: true);

    private static Task<IResult> VersionAsync(string type, string id, string number, HttpContext httpContext, [FromServices] IContentService content) =>
        VersionReadAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var version = Number(number, nameof(number));
            var found = await content.GetVersionAsync(type, entryId, version, cancellationToken: httpContext.RequestAborted)
                ?? throw new ValidationException([new ValidationError(nameof(number), ApiErrorCodes.NotFound, $"The entry has no version {version} in this locale.")]);
            return Results.Json(ContentJson.Entry(found));
        });

    private static Task<IResult> RestoreVersionAsync(string type, string id, string number, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var version = Number(number, nameof(number));
            var expected = IfMatch.Optional(httpContext.Request);
            return Entry(httpContext, await content.RestoreVersionAsync(type, entryId, version, new LocaleWriteOptions { ExpectedVersion = expected }, httpContext.RequestAborted));
        });

    private static Task<IResult> DiffAsync(string type, string id, string from, string to, HttpContext httpContext, [FromServices] IContentService content) =>
        VersionReadAsync(httpContext, type, async () =>
        {
            var entryId = EntryId(id);
            var (earlier, later) = (Number(from, nameof(from)), Number(to, nameof(to)));
            var changes = await content.DiffAsync(type, entryId, earlier, later, cancellationToken: httpContext.RequestAborted);
            return Results.Json(ManagementJson.Diff(earlier, later, changes));
        });

    // The filter of a bulk request is the list's, in the query string; the rest is the body.
    private static Task<IResult> BulkAsync(string type, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            var filter = ContentRequests.BulkFilter(httpContext.Request, ApiRequest.Of(httpContext));
            var request = ContentRequests.Bulk(await RequestBody.ObjectAsync(httpContext.Request), filter);
            var result = await content.BulkAsync(type, request, httpContext.RequestAborted);
            return Results.Json(ManagementJson.Bulk(result, httpContext.User.Identity?.IsAuthenticated == true, httpContext.RequestServices.GetService<ErrorCodeCatalogue>()));
        },
        bulk: true,
        idempotent: true);

    private static Task<IResult> ListTrashAsync(string type, HttpContext httpContext, [FromServices] IContentService content) =>
        ReadAsync(httpContext, type, async () =>
            Results.Json(ContentJson.List(await content.QueryTrashAsync(type, Query(httpContext, single: false), httpContext.RequestAborted))));

    private static Task<IResult> RestoreAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () => Entry(httpContext, await content.RestoreAsync(type, EntryId(id), httpContext.RequestAborted)), oneLocale: false);

    private static Task<IResult> PurgeAsync(string type, string id, HttpContext httpContext, [FromServices] IContentService content) =>
        WriteAsync(httpContext, type, async () =>
        {
            await content.PurgeAsync(type, EntryId(id), httpContext.RequestAborted);
            return Results.NoContent();
        },
        oneLocale: false);

    // A read with the list grammar, whose errors name the parameters the client sent.
    private static async Task<IResult> ReadAsync(HttpContext httpContext, string type, Func<Task<IResult>> handler)
    {
        await TypeAccess.EnsureReadableAsync(httpContext, type);
        try
        {
            return await handler();
        }
        catch (ValidationException exception)
        {
            throw RequestErrors.ForRequest(exception, httpContext.Request);
        }
    }

    // Versions and an autosave are of one locale and take no query parameters but the site and the locale, and their list a limit.
    private static async Task<IResult> VersionReadAsync(HttpContext httpContext, string type, Func<Task<IResult>> handler, bool limit = false)
    {
        await TypeAccess.EnsureReadableAsync(httpContext, type);
        ContentRequests.OnlyParameters(httpContext.Request, filter: false, limit: limit);
        EnsureOneLocale(httpContext);
        return await handler();
    }

    // A bulk request checks its own parameters, since it takes a filter. Delete, restore and purge act on every locale.
    // A create and a bulk request take an Idempotency-Key, once the request itself is known to be well formed. A full
    // update also takes fallback, how its values were read, and a publish bypassGate.
    private static async Task<IResult> WriteAsync(HttpContext httpContext, string type, Func<Task<IResult>> handler, bool bulk = false, bool oneLocale = true, bool idempotent = false, bool fallback = false, bool bypassGate = false, Func<StoredResponse, Task<IResult>>? replay = null)
    {
        await TypeAccess.EnsureKnownAsync(httpContext, type);
        if (!bulk)
        {
            ContentRequests.OnlyParameters(httpContext.Request, filter: false, fallback, bypassGate: bypassGate);
        }

        if (oneLocale)
        {
            EnsureOneLocale(httpContext);
        }

        return await (idempotent ? IdempotentRequests.RunAsync(httpContext, handler, replay) : handler());
    }

    // The bridge reads locale=all as the default locale, which a write would then change without saying so.
    private static void EnsureOneLocale(HttpContext httpContext)
    {
        if (ApiRequest.Of(httpContext).Locale == ILocaleResolver.All)
        {
            throw new ValidationException([new ValidationError(RequestBridge.LocaleParameter, QueryErrorCodes.InvalidParameter, "The request needs one locale.")]);
        }
    }

    private static ContentQuery Query(HttpContext httpContext, bool single)
    {
        var query = RequestQuery.Parse(httpContext.Request, ApiRequest.Of(httpContext), single);
        return query with { Status = query.Status ?? QueryStatus.Draft };
    }

    // An entry read as its draft carries its version as the ETag, which a client sends back as If-Match.
    private static IResult Entry(HttpContext httpContext, ContentDocument entry, bool versioned = true, int statusCode = StatusCodes.Status200OK)
    {
        if (versioned)
        {
            SetETag(httpContext, entry);
        }

        return Results.Json(ContentJson.Entry(entry), statusCode: statusCode);
    }

    // A read that took values through the fallback chain may carry another locale's version, which is no precondition for
    // this one; fallback=none reads what the locale holds.
    private static void SetETag(HttpContext httpContext, ContentDocument entry)
    {
        if (entry.TryGetValue("version", out var value) && value is int version && !entry.ContainsKey("fallbacks"))
        {
            IfMatch.SetETag(httpContext.Response, version);
        }
    }

    private static Guid EntryId(string id) =>
        Guid.TryParseExact(id, "D", out var entryId)
            ? entryId
            : throw new ValidationException([new ValidationError("id", QueryErrorCodes.InvalidValue, $"'{id}' is not an entry id.")]);

    private static int Number(string value, string path) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : throw new ValidationException([new ValidationError(path, QueryErrorCodes.InvalidValue, $"'{value}' is not a version number.")]);
}
