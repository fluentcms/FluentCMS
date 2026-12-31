using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Lists;

namespace FluentCMS.Admin.Api;

// One user action that creates, with what the server keys its Idempotency-Key with, fixed when the action starts: a retry
// passes the same action, so it is the same request even after the shell switched site or locale. A null site or locale is
// the default one, and stays so.
internal sealed record UserAction(string IdempotencyKey, string? Site, string? Locale);

// A form's read of an entry in one locale, with the site and locale it was read in, which its save sends again so that a
// view that switched in between cannot write another locale under a matching tag. A locale the entry does not have yet has
// no entry, and its tag is ApiRequest.NewLocale, which the save sends to add it. A create's read has the Location it answered.
internal sealed record EntryRead(ContentEntry? Entry, string EntityTag, string? Site, string? Locale, Uri? Location = null)
{
    public bool IsNewLocale => Entry is null;
}

// The typed calls of the core areas (AQ5), over the one pipeline.
internal sealed class ManagementClient(IManagementApi api, ICurrentSite currentSite, IContentLocale contentLocale)
{
    public const string SchemaPath = "schema";
    public const string AccessPath = "me/access";

    private const string NotFound = "FCMS3104";

    private static ManagementJsonContext Json => ManagementJsonContext.Default;

    // The caller's own reads: neither reads a site or a locale, and a stale site or locale would fail them, while me/sites is
    // what the shell reads to recover from one.
    public async Task<MeResponse> GetMeAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(new ApiRequest(HttpMethod.Get, "me") { NoSite = true, NoLocale = true }, Json.MeResponse, cancellationToken)).Value;

    public async Task<IReadOnlyList<MySiteInfo>> GetMySitesAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(new ApiRequest(HttpMethod.Get, "me/sites") { NoSite = true, NoLocale = true }, Json.ItemListMySiteInfo, cancellationToken)).Value.Items;

    // The account page's calls (spec 4.3), the caller's own like GetMeAsync. The two-factor and logins routes answer 403 to a
    // key or a service account.
    public async Task<IReadOnlyList<MySession>> GetMySessionsAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Get, "me/sessions"), Json.ItemListMySession, cancellationToken)).Value.Items;

    public async Task EndMySessionAsync(Guid id, CancellationToken cancellationToken) =>
        await api.SendAsync(Me(HttpMethod.Delete, $"me/sessions/{id:D}"), cancellationToken);

    public async Task<MyTwoFactor> GetTwoFactorAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Get, "me/two-factor"), Json.MyTwoFactor, cancellationToken)).Value;

    public async Task<AuthenticatorSetup> EnrolAuthenticatorAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Post, "me/two-factor/enrol"), Json.AuthenticatorSetup, cancellationToken)).Value;

    public async Task<IReadOnlyList<string>> VerifyAuthenticatorAsync(string code, CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Post, "me/two-factor/verify", Code(code)), Json.RecoveryCodeList, cancellationToken)).Value.RecoveryCodes;

    public async Task<IReadOnlyList<string>> NewRecoveryCodesAsync(string code, CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Post, "me/two-factor/recovery-codes", Code(code)), Json.RecoveryCodeList, cancellationToken)).Value.RecoveryCodes;

    // An authenticator code or a recovery code.
    public async Task DisableTwoFactorAsync(string code, CancellationToken cancellationToken) =>
        await api.SendAsync(Me(HttpMethod.Post, "me/two-factor/disable", Code(code)), cancellationToken);

    public async Task<IReadOnlyList<MyLogin>> GetMyLoginsAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Get, "me/logins"), Json.ItemListMyLogin, cancellationToken)).Value.Items;

    public async Task RemoveMyLoginAsync(string provider, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        await api.SendAsync(Me(HttpMethod.Delete, $"me/logins/{Uri.EscapeDataString(provider)}"), cancellationToken);
    }

    public async Task<MyPreferences> GetMyPreferencesAsync(CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Get, "me/preferences"), Json.MyPreferences, cancellationToken)).Value;

    public async Task<MyPreferences> SetMyPreferencesAsync(MyPreferences preferences, CancellationToken cancellationToken) =>
        (await api.SendAsync(Me(HttpMethod.Put, "me/preferences", JsonSerializer.SerializeToNode(preferences, Json.MyPreferences)), Json.MyPreferences, cancellationToken)).Value;

    // Changes the members named, such as timeZone, with null for none chosen, and keeps the others as they are stored, whatever
    // another tab changed meanwhile (#3450). The answer is every preference as stored after it.
    public async Task<MyPreferences> ChangeMyPreferencesAsync(IReadOnlyDictionary<string, string?> members, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(members);
        var body = new JsonObject();
        foreach (var (member, value) in members)
        {
            body[member] = value;
        }

        return (await api.SendAsync(Me(HttpMethod.Patch, "me/preferences", body), Json.MyPreferences, cancellationToken)).Value;
    }

    // What the caller may do in the site, in the locale named or else the site's default: a grant limited to locales counts
    // only in them, so the server narrows both reads by the locale.
    public async Task<MyAccessInfo> GetMyAccessAsync(string? site, string? locale, CancellationToken cancellationToken)
    {
        var answer = await api.SendAsync(Pinned(HttpMethod.Get, AccessPath, site, locale), Json.MyAccessInfo, cancellationToken);
        return answer.Value with { Version = answer.SchemaVersion };
    }

    public async Task<SchemaDescription> GetSchemaAsync(string? site, string? locale, CancellationToken cancellationToken)
    {
        var answer = await api.SendAsync(Pinned(HttpMethod.Get, SchemaPath, site, locale), Json.SchemaDescription, cancellationToken);
        return answer.Value with { Version = answer.SchemaVersion };
    }

    // The entry in every locale it has, by locale, with the status of each (GET /content/{type}/{id}?locale=all), in the site
    // named. An entry the caller may read in no locale is a 404, as a missing one.
    public async Task<IReadOnlyDictionary<string, ContentEntry>> GetEntryLocalesAsync(string type, Guid id, string? site, CancellationToken cancellationToken)
    {
        var read = await api.SendAsync(Pinned(HttpMethod.Get, Entry(type, id), site, "all"), Json.ContentEntry, cancellationToken);
        return EveryLocaleRows.Read([read.Value], null, []).Locales.GetValueOrDefault(id) ?? new Dictionary<string, ContentEntry>();
    }

    public async Task<IReadOnlyList<PluginInfo>> GetPluginsAsync(string? site, CancellationToken cancellationToken) =>
        (await api.SendAsync(SiteRead("plugins", site), Json.ItemListPluginInfo, cancellationToken)).Value.Items;

    public async Task<ContentPage> ListEntriesAsync(string type, ContentQuery? query, CancellationToken cancellationToken) =>
        (await api.SendAsync(new ApiRequest(HttpMethod.Get, ListPath(type, query)), Json.ContentPage, cancellationToken)).Value;

    // A read of a list in the site and locale of a view, not in the shell's when it is sent, as a read that waited for its
    // turn would be after a switch.
    public async Task<ContentPage> ListEntriesAsync(string type, ContentQuery? query, string? site, string? locale, CancellationToken cancellationToken) =>
        (await api.SendAsync(Pinned(HttpMethod.Get, ListPath(type, query), site, locale), Json.ContentPage, cancellationToken)).Value;

    private static string ListPath(string type, ContentQuery? query) =>
        query?.ToQueryString() is { Length: > 0 } queryString ? $"{Content(type)}?{queryString}" : Content(type);

    // What the locale holds, without the fallback chain, since a read that fell back has no entity tag. A 404 with
    // fallback=none is also what a missing locale answers, so a read of every locale tells it from a missing entry.
    public async Task<EntryRead> GetEntryAsync(string type, Guid id, string? locale, CancellationToken cancellationToken)
    {
        var site = currentSite.Site;
        locale ??= contentLocale.Locale;
        try
        {
            var read = await api.SendAsync(Pinned(HttpMethod.Get, $"{Entry(type, id)}?fallback=none", site, locale), Json.ContentEntry, cancellationToken);
            return new EntryRead(read.Value, read.EntityTag ?? throw new InvalidOperationException($"The read of {type} {id} has no entity tag."), site, locale);
        }
        catch (ApiProblemException missing) when (missing.Problem is { Status: (int)HttpStatusCode.NotFound, Code: NotFound })
        {
            await api.SendAsync(Pinned(HttpMethod.Get, $"{Entry(type, id)}?fields=id", site, "all"), cancellationToken);
            return new EntryRead(null, ApiRequest.NewLocale, site, locale);
        }
    }

    // Fixes the key, the site and the locale of a create when the user starts it; a retry of the action passes it again.
    public UserAction StartAction(string? locale = null) =>
        new(ApiRequest.NewIdempotencyKey(), currentSite.Site, locale ?? contentLocale.Locale);

    // The answer is the read the form goes on editing, in the action's site and locale.
    public async Task<EntryRead> CreateEntryAsync(string type, JsonObject fields, UserAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(action.IdempotencyKey);
        var request = Pinned(HttpMethod.Post, Content(type), action.Site, action.Locale, WithoutSystemMembers(fields), idempotencyKey: action.IdempotencyKey);
        var answer = await api.SendAsync(request, Json.ContentEntry, cancellationToken);
        return Read(answer, action.Site, action.Locale) with { Location = answer.Location };
    }

    // The id of a singleton's one entry, or null while it has none in the locale; null reads the view's.
    public async Task<Guid?> FindSingletonAsync(string type, string? locale, CancellationToken cancellationToken)
    {
        var page = await ListEntriesAsync(type, new ContentQuery { PageSize = 1, Fields = ["id"], Locale = locale }, cancellationToken);
        return page.Items.Count > 0 ? page.Items[0].Id : null;
    }

    // Saves in exactly the site and locale of the read, with its tag: the version it was based on, or "0" to add the locale.
    // The answer is the read the next save is based on. A read with a tag holds no fallback, so the save says so, and a
    // value copied from another locale, or a translation that is the same text, is stored rather than taken as an echo.
    public async Task<EntryRead> SaveEntryAsync(string type, Guid id, JsonObject fields, EntryRead basedOn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basedOn);
        ArgumentException.ThrowIfNullOrWhiteSpace(basedOn.EntityTag);
        var request = Pinned(HttpMethod.Put, $"{Entry(type, id)}?fallback=none", basedOn.Site, basedOn.Locale, WithoutSystemMembers(fields), ifMatch: basedOn.EntityTag);
        return Read(await api.SendAsync(request, Json.ContentEntry, cancellationToken), basedOn.Site, basedOn.Locale);
    }

    // The user's own unsaved changes to an entry, or to one not created yet, that the server keeps (ADR 0015), or null when it
    // keeps none: a 204 has no body, which reads as no JSON.
    public async Task<AutosaveRead?> GetAutosaveAsync(FormDraftKey key, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await api.SendAsync(Autosave(HttpMethod.Get, key), Json.AutosaveAnswer, cancellationToken);
            return new AutosaveRead(answer.Value, answer.EntityTag ?? AutosaveRead.NoTag);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The tag is that of the last read or write, or AutosaveRead.NoTag for none yet; any other write since is a 412.
    public async Task<AutosaveRead> KeepAutosaveAsync(FormDraftKey key, int baseVersion, JsonObject fields, string tag, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["baseVersion"] = baseVersion, ["fields"] = WithoutSystemMembers(fields) };
        var answer = await api.SendAsync(Autosave(HttpMethod.Put, key, body, tag), Json.AutosaveAnswer, cancellationToken);
        return new AutosaveRead(answer.Value, answer.EntityTag ?? AutosaveRead.NoTag);
    }

    public async Task RemoveAutosaveAsync(FormDraftKey key, string tag, CancellationToken cancellationToken) =>
        await api.SendAsync(Autosave(HttpMethod.Delete, key, ifMatch: tag), cancellationToken);

    // In the site and locale of the read, as a save. Unpublish takes no If-Match.
    public async Task<PublishedRead> PublishEntryAsync(string type, Guid id, EntryRead basedOn, bool bypassGate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basedOn);
        var request = Pinned(HttpMethod.Post, $"{Entry(type, id)}/publish{(bypassGate ? "?bypassGate=true" : "")}", basedOn.Site, basedOn.Locale, ifMatch: basedOn.IsNewLocale ? null : basedOn.EntityTag);
        var answer = await api.SendAsync(request, Json.PublishAnswer, cancellationToken);
        return new PublishedRead(new EntryRead(answer.Value.Entry, answer.EntityTag ?? $"\"{answer.Value.Entry.Version}\"", basedOn.Site, basedOn.Locale), answer.Value.Warnings);
    }

    public async Task<EntryRead> UnpublishEntryAsync(string type, Guid id, EntryRead basedOn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basedOn);
        var request = Pinned(HttpMethod.Post, $"{Entry(type, id)}/unpublish", basedOn.Site, basedOn.Locale);
        return Read(await api.SendAsync(request, Json.ContentEntry, cancellationToken), basedOn.Site, basedOn.Locale);
    }

    public async Task<EntryRead> DiscardDraftAsync(string type, Guid id, EntryRead basedOn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basedOn);
        var request = Pinned(HttpMethod.Post, $"{Entry(type, id)}/discard", basedOn.Site, basedOn.Locale, ifMatch: basedOn.IsNewLocale ? null : basedOn.EntityTag);
        return Read(await api.SendAsync(request, Json.ContentEntry, cancellationToken), basedOn.Site, basedOn.Locale);
    }

    // One chunk of POST /content/{type}/bulk by ids, in the site and locale the run started in. The key is the chunk's, so
    // that a resent chunk is the same request and is answered once.
    public async Task<BulkAnswer> BulkAsync(string type, BulkOperation operation, IReadOnlyList<Guid> ids, UserAction action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(action);
        var body = new JsonObject
        {
            ["operation"] = JsonNamingPolicy.CamelCase.ConvertName(operation.ToString()),
            ["items"] = new JsonArray([.. ids.Select(id => (JsonNode)new JsonObject { ["id"] = id.ToString("D") })]),
        };
        var request = Pinned(HttpMethod.Post, $"{Content(type)}/bulk", action.Site, action.Locale, body, idempotencyKey: action.IdempotencyKey);
        return (await api.SendAsync(request, Json.BulkAnswer, cancellationToken)).Value;
    }

    // Moves the entry to the trash in every locale it has (DELETE /content/{type}/{id}), in the site and locale of the read.
    public async Task DeleteEntryAsync(string type, Guid id, string? site, string? locale, CancellationToken cancellationToken) =>
        await api.SendAsync(Pinned(HttpMethod.Delete, Entry(type, id), site, locale), cancellationToken);

    // The entry as the trash holds it in one locale, with no fallback, or null when it has no row there. The trash answers
    // only a caller who may restore or purge entries of the type; anyone else gets the problem.
    public async Task<ContentEntry?> FindInTrashAsync(string type, Guid id, string? site, string? locale, CancellationToken cancellationToken)
    {
        var query = new ContentQuery { Filter = new FieldFilter("id", FilterOperator.Equal, id), PageSize = 1 };
        var page = await api.SendAsync(Pinned(HttpMethod.Get, $"{Content(type)}/trash?{query.ToQueryString()}", site, locale), Json.ContentPage, cancellationToken);
        return page.Value.Items.FirstOrDefault(entry => entry.Id == id);
    }

    // Brings the entry back from the trash with every locale it had, as drafts.
    public async Task<ContentEntry> RestoreEntryAsync(string type, Guid id, string? site, string? locale, CancellationToken cancellationToken) =>
        (await api.SendAsync(Pinned(HttpMethod.Post, $"{Content(type)}/trash/{id:D}/restore", site, locale), Json.ContentEntry, cancellationToken)).Value;

    // The versions of the entry in the locale of the read, newest first (spec 4.11): the newest limit of them, or all at once.
    public async Task<IReadOnlyList<EntryVersionInfo>> GetVersionsAsync(string type, Guid id, string? site, string? locale, int? limit, CancellationToken cancellationToken)
    {
        var query = limit is { } most ? $"?limit={most.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "";
        return (await api.SendAsync(Pinned(HttpMethod.Get, $"{Entry(type, id)}/versions{query}", site, locale), Json.ItemListEntryVersionInfo, cancellationToken)).Value.Items;
    }

    // A version's values as a read gives them, without what the caller may not read today.
    public async Task<ContentEntry> GetVersionAsync(string type, Guid id, int number, string? site, string? locale, CancellationToken cancellationToken) =>
        (await api.SendAsync(Pinned(HttpMethod.Get, Version(type, id, number), site, locale), Json.ContentEntry, cancellationToken)).Value;

    public async Task<VersionDiffInfo> DiffVersionsAsync(string type, Guid id, int from, int to, string? site, string? locale, CancellationToken cancellationToken) =>
        (await api.SendAsync(Pinned(HttpMethod.Get, $"{Version(type, id, from)}/diff/{to.ToString(System.Globalization.CultureInfo.InvariantCulture)}", site, locale), Json.VersionDiffInfo, cancellationToken)).Value;

    // A new draft from the version, on the tag of the read, in its site and locale; a draft saved since is a 412.
    public async Task<EntryRead> RestoreVersionAsync(string type, Guid id, int number, EntryRead basedOn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(basedOn);
        var request = Pinned(HttpMethod.Post, $"{Version(type, id, number)}/restore", basedOn.Site, basedOn.Locale, ifMatch: basedOn.EntityTag);
        return Read(await api.SendAsync(request, Json.ContentEntry, cancellationToken), basedOn.Site, basedOn.Locale);
    }

    // A wall-clock time in a time zone, which the server turns into an instant by the zone's rules on that day, in the site
    // and locale named. A second schedule of the same action replaces the first, which is how one is moved.
    public async Task<ScheduleAnswer> ScheduleEntryAsync(string type, Guid id, string action, DateTime at, string timeZone, string? site, string? locale, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZone);
        var body = new JsonObject
        {
            ["action"] = action,
            ["at"] = at.ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            ["timeZone"] = timeZone,
        };
        var request = Pinned(HttpMethod.Post, $"{Entry(type, id)}/schedule", site, locale, body);
        return (await api.SendAsync(request, Json.ScheduleAnswer, cancellationToken)).Value;
    }

    public async Task CancelScheduleAsync(string type, Guid id, string action, string? site, string? locale, CancellationToken cancellationToken) =>
        await api.SendAsync(Pinned(HttpMethod.Delete, $"{Entry(type, id)}/schedule/{Uri.EscapeDataString(action)}", site, locale), cancellationToken);

    // A token of the default lifetime for the draft of the entry in the site and locale of the read; tokenLocale binds it to
    // one locale, and is null for a type that is not localized.
    public async Task<PreviewTokenAnswer> MintPreviewTokenAsync(string type, Guid id, string? site, string? locale, string? tokenLocale, CancellationToken cancellationToken)
    {
        var body = new JsonObject();
        if (tokenLocale is not null)
        {
            body["locale"] = tokenLocale;
        }

        var request = Pinned(HttpMethod.Post, $"{Entry(type, id)}/preview-token", site, locale, body);
        var answer = await api.SendAsync(request, Json.PreviewTokenAnswer, cancellationToken);
        return answer.Value with { AnsweredAt = answer.Date };
    }

    // The entry as it is now, which a 412 of a save holds, as a read in the site and locale of the save; its version is the
    // tag a save on it sends. Null when the answer holds none that reads.
    public static EntryRead? CurrentOf(ApiProblem problem, EntryRead basedOn)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(basedOn);
        try
        {
            return problem.Current?.Deserialize(Json.ContentEntry) is { } entry
                ? new EntryRead(entry, $"\"{entry.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"", basedOn.Site, basedOn.Locale)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static EntryRead Read(ApiResponse<ContentEntry> answer, string? site, string? locale) =>
        new(answer.Value, answer.EntityTag ?? $"\"{answer.Value.Version}\"", site, locale);

    // A null site or locale is sent as none, so that the shell's or the view's cannot slip in after the request was made.
    private static ApiRequest Pinned(HttpMethod method, string path, string? site, string? locale, JsonNode? body = null, string? ifMatch = null, string? idempotencyKey = null) =>
        new(method, path)
        {
            Body = body,
            IfMatch = ifMatch,
            IdempotencyKey = idempotencyKey,
            Site = site,
            NoSite = site is null,
            Locale = locale,
            NoLocale = locale is null,
        };

    private static ApiRequest Autosave(HttpMethod method, FormDraftKey key, JsonNode? body = null, string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Pinned(method, $"{(key.Entry is { } id ? Entry(key.Type, id) : Content(key.Type))}/autosave", key.Site, key.Locale, body, ifMatch);
    }

    private static ApiRequest SiteRead(string path, string? site) => Pinned(HttpMethod.Get, path, site, locale: null);

    private static ApiRequest Me(HttpMethod method, string path, JsonNode? body = null) =>
        new(method, path) { Body = body, NoSite = true, NoLocale = true };

    private static JsonObject Code(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return new JsonObject { ["code"] = code };
    }

    // The server refuses a system member in a write (deletedAt is FCMS1406), so a form's document is sent without them.
    private static JsonObject WithoutSystemMembers(JsonObject fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var body = new JsonObject();
        foreach (var (name, value) in fields.Where(member => !ContentEntry.IsSystemMember(member.Key, member.Value)))
        {
            body[name] = value?.DeepClone();
        }

        return body;
    }

    private static string Content(string type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return $"content/{Uri.EscapeDataString(type)}";
    }

    private static string Entry(string type, Guid id) => $"{Content(type)}/{id:D}";

    private static string Version(string type, Guid id, int number) =>
        $"{Entry(type, id)}/versions/{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}
