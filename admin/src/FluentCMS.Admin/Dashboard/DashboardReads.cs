using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Lists;
using FluentCMS.Admin.Shell;

namespace FluentCMS.Admin.Dashboard;

internal sealed record DraftRow(SchemaTypeDescription Type, ContentEntry Entry);

// The user's drafts and modified entries of every type: the total, and the five changed last.
internal sealed record DraftsResult(long Total, IReadOnlyList<DraftRow> Rows);

internal sealed record PublishedResult(long Total, DateTimeOffset? Last);

internal sealed record TypeCount(SchemaTypeDescription Type, long Count);

// The types the most entries first. The tile counts every type; the card lists, counts and totals the collections.
internal sealed record CountsResult(IReadOnlyList<TypeCount> Types)
{
    public long Total => Types.Sum(type => type.Count);

    public IReadOnlyList<TypeCount> Collections { get; } = [.. Types.Where(type => type.Type.Kind == "collection")];

    public long CollectionTotal => Collections.Sum(type => type.Count);
}

// A row of the activity, with the entry's label when the user may read it and it was found in the row's locale.
internal sealed record ActivityLine(ActivityRecord Row, SchemaTypeDescription? Type, string? Title, string? Href);

internal sealed record SystemResult(HealthAnswer? Health, DiagnosticsAnswer? Diagnostics, long? Running, long? DeadLettered);

// The reads of one view of the home page, in one site and content locale (README of admin/design, "What feeds the
// dashboard"): per content type one read of the user's drafts, one of what was published since Monday and one count, the
// recent activity with the labels of its entries, and the system card. Only the parts the access allows are read, each read
// is made once, and a retry makes again only the requests that failed. Leaving the view cancels what is still under way. The
// lists are read in the view's site and locale, so a read that waits for its turn while the shell switches is not sent in the
// new ones with the types of the view.
internal sealed class DashboardReads : IDisposable
{
    private const int DraftRows = 5;
    private const int ActivityRows = 6;
    internal const int ReadsAtOnce = 6;

    private readonly CancellationTokenSource _cancellation = new();
    private readonly SemaphoreSlim _limit = new(ReadsAtOnce);
    private readonly ManagementClient _client;
    private readonly IManagementApi _api;
    private readonly DashboardParts _parts;
    private readonly string? _site;
    private readonly string? _locale;

    // A null locale is the site's default.
    public DashboardReads(ManagementClient client, IManagementApi api, DashboardParts parts, string? site, string? locale, Guid? me, DateTimeOffset weekStart)
    {
        ArgumentNullException.ThrowIfNull(parts);
        (_client, _api, _parts, _site, _locale) = (client, api, parts, site, locale);
        var token = _cancellation.Token;
        if (parts.Drafts && me is { } user)
        {
            var reads = PerType(parts.WithDrafts, type => DraftsQuery(user));
            Drafts = new(async cancellation => DraftsOf(await reads(cancellation)), OnChanged, token);
        }

        if (parts.Content)
        {
            var published = PerType(parts.Readable, type => PublishedQuery(weekStart));
            Published = new(async cancellation => PublishedOf(await published(cancellation)), OnChanged, token);
            var counts = PerType(parts.Readable, type => CountQuery(Drafted(type)));
            Counts = new(async cancellation => CountsOf(await counts(cancellation)), OnChanged, token);
        }

        if (parts.Activity)
        {
            var rows = new Kept<ActivityPage>(ReadActivityAsync);
            Activity = new(async cancellation => await LinesAsync((await rows.GetAsync(cancellation)).Items, cancellation), OnChanged, token);
        }

        if (parts.System)
        {
            var health = new Kept<HealthAnswer>(cancellation => SendAsync("system/health", DashboardJsonContext.Default.HealthAnswer, cancellation));
            var diagnostics = new Kept<DiagnosticsAnswer>(cancellation => SendAsync("system/diagnostics", DashboardJsonContext.Default.DiagnosticsAnswer, cancellation));
            var running = new Kept<JobCountAnswer>(cancellation => SendAsync("jobs?status=running&pageSize=1", DashboardJsonContext.Default.JobCountAnswer, cancellation));
            var dead = new Kept<JobCountAnswer>(cancellation => SendAsync("jobs?status=dead_lettered&pageSize=1", DashboardJsonContext.Default.JobCountAnswer, cancellation));
            System = new(async cancellation =>
            {
                var reads = (
                    Health: parts.Health ? health.GetAsync(cancellation) : null,
                    Diagnostics: parts.Health ? diagnostics.GetAsync(cancellation) : null,
                    Running: parts.Jobs ? running.GetAsync(cancellation) : null,
                    Dead: parts.Jobs ? dead.GetAsync(cancellation) : null);
                await Task.WhenAll(new Task?[] { reads.Health, reads.Diagnostics, reads.Running, reads.Dead }.OfType<Task>());
                return new SystemResult(
                    reads.Health is null ? null : await reads.Health,
                    reads.Diagnostics is null ? null : await reads.Diagnostics,
                    reads.Running is null ? null : (await reads.Running).Total,
                    reads.Dead is null ? null : (await reads.Dead).Total);
            }, OnChanged, token);
        }
    }

    public event Action? Changed;

    public DashboardParts Parts => _parts;

    public DashboardRead<DraftsResult>? Drafts { get; }

    public DashboardRead<PublishedResult>? Published { get; }

    public DashboardRead<CountsResult>? Counts { get; }

    public DashboardRead<IReadOnlyList<ActivityLine>>? Activity { get; }

    public DashboardRead<SystemResult>? System { get; }

    public void Start()
    {
        _ = Drafts?.LoadAsync();
        _ = Published?.LoadAsync();
        _ = Counts?.LoadAsync();
        _ = Activity?.LoadAsync();
        _ = System?.LoadAsync();
    }

    public void Dispose()
    {
        Changed = null;
        _cancellation.Cancel();
        _cancellation.Dispose();
    }

    // The route of an entry: a singleton's is its type's.
    public static string EntryRoute(SchemaTypeDescription type, Guid id)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == "singleton" ? ContentRoutes.Type(type.Name) : ContentRoutes.Entry(type.Name, id);
    }

    internal static ContentQuery DraftsQuery(Guid me) => new()
    {
        Filter = new And(
            new FieldFilter("status", FilterOperator.In, new[] { "draft", EntryStatuses.Modified }),
            new FieldFilter("updatedBy", FilterOperator.Equal, me)),
        Sort = [new SortField("updatedAt", Descending: true)],
        PageSize = DraftRows,
    };

    internal static ContentQuery PublishedQuery(DateTimeOffset weekStart) => new()
    {
        Filter = new FieldFilter("publishedAt", FilterOperator.GreaterThanOrEqual, weekStart),
        Sort = [new SortField("publishedAt", Descending: true)],
        PageSize = 1,
        Status = ContentStatus.Published,
    };

    // A read of the Management API is of drafts unless it says otherwise, which a user who may not read them is refused.
    internal static ContentQuery CountQuery(bool drafts) => new()
    {
        PageSize = 1,
        Fields = ["id"],
        Status = drafts ? null : ContentStatus.Published,
    };

    private bool Drafted(SchemaTypeDescription type) => _parts.WithDrafts.Any(drafted => drafted.Name == type.Name);

    private void OnChanged() => Changed?.Invoke();

    private Func<CancellationToken, Task<IReadOnlyList<(SchemaTypeDescription Type, ContentPage Page)>>> PerType(
        IReadOnlyList<SchemaTypeDescription> types, Func<SchemaTypeDescription, ContentQuery> query)
    {
        var reads = types.Select(type => (Type: type, Read: new Kept<ContentPage>(cancellation => ListAsync(type, query(type), cancellation)))).ToList();
        return async cancellation =>
        {
            var pages = await Task.WhenAll(reads.Select(read => read.Read.GetAsync(cancellation)));
            return [.. reads.Select((read, index) => (read.Type, pages[index]))];
        };
    }

    // A read of the entries of one type, under the limit the page's reads share, so that many types do not reach the
    // Management API's limit of requests per user at once.
    private async Task<ContentPage> ListAsync(SchemaTypeDescription type, ContentQuery query, CancellationToken cancellation)
    {
        await _limit.WaitAsync(cancellation);
        try
        {
            return await _client.ListEntriesAsync(type.Name, query, _site, _locale, cancellation);
        }
        finally
        {
            _limit.Release();
        }
    }

    private static DraftsResult DraftsOf(IReadOnlyList<(SchemaTypeDescription Type, ContentPage Page)> pages) => new(
        pages.Sum(read => read.Page.Total ?? read.Page.Items.Count),
        [.. pages.SelectMany(read => read.Page.Items.Select(entry => new DraftRow(read.Type, entry)))
            .OrderByDescending(row => row.Entry.UpdatedAt)
            .Take(DraftRows)]);

    private static PublishedResult PublishedOf(IReadOnlyList<(SchemaTypeDescription Type, ContentPage Page)> pages) => new(
        pages.Sum(read => read.Page.Total ?? read.Page.Items.Count),
        pages.SelectMany(read => read.Page.Items).Max(entry => entry.PublishedAt));

    private static CountsResult CountsOf(IReadOnlyList<(SchemaTypeDescription Type, ContentPage Page)> pages) =>
        new([.. pages.Select(read => new TypeCount(read.Type, read.Page.Total ?? read.Page.Items.Count)).OrderByDescending(type => type.Count)]);

    private Task<ActivityPage> ReadActivityAsync(CancellationToken cancellation) =>
        SendAsync($"activity?action=content.*&pageSize={ActivityRows}", DashboardJsonContext.Default.ActivityPage, cancellation);

    private async Task<T> SendAsync<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> answer, CancellationToken cancellation) =>
        (await _api.SendAsync(new ApiRequest(HttpMethod.Get, path) { NoLocale = true }, answer, cancellation)).Value;

    // A content row names its entry by id only, so the labels are read: one read per type the user may read and locale of the
    // rows, of their entries, so that a row is named in the locale its link opens. A label that could not be read leaves its
    // row without one.
    private async Task<IReadOnlyList<ActivityLine>> LinesAsync(IReadOnlyList<ActivityRecord> rows, CancellationToken cancellation)
    {
        var types = _parts.Readable.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var named = rows
            .Where(row => row.TargetType is not null && types.ContainsKey(row.TargetType) && Guid.TryParse(row.TargetId, out _))
            .GroupBy(row => (Type: row.TargetType!, row.Locale))
            .Select(group => (Type: types[group.Key.Type], group.Key.Locale, Ids: group.Select(row => Guid.Parse(row.TargetId!)).Distinct().ToList()))
            .ToList();
        var labels = await Task.WhenAll(named.Select(item => LabelsAsync(item.Type, item.Locale, item.Ids, cancellation)));
        var found = new Dictionary<(string Type, string? Locale, Guid Id), string>();
        foreach (var label in labels.SelectMany(label => label))
        {
            found.TryAdd((label.Type.Name, label.Locale, label.Id), label.Title);
        }

        return [.. rows.Select(row =>
        {
            var type = row.TargetType is { } name && types.TryGetValue(name, out var readable) ? readable : null;
            if (type is not null && Guid.TryParse(row.TargetId, out var id) && found.TryGetValue((type.Name, row.Locale, id), out var title))
            {
                return new ActivityLine(row, type, title, ContentRoutes.InLocale(EntryRoute(type, id), row.Locale));
            }

            return new ActivityLine(row, type, null, null);
        })];
    }

    // A row without a locale is read in the content locale.
    private async Task<IReadOnlyList<(SchemaTypeDescription Type, string? Locale, Guid Id, string Title)>> LabelsAsync(
        SchemaTypeDescription type, string? locale, List<Guid> ids, CancellationToken cancellation)
    {
        try
        {
            var page = await ListAsync(type, new ContentQuery
            {
                Filter = new FieldFilter("id", FilterOperator.In, ids),
                PageSize = ids.Count,
                Status = Drafted(type) ? null : ContentStatus.Published,
                Locale = string.IsNullOrEmpty(locale) ? null : locale,
            }, cancellation);
            return [.. page.Items.Select(entry => (type, locale, entry.Id, AdminLabels.Entry(type, entry)))];
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A label that cannot be read leaves the row of the activity without it.
        catch (Exception)
#pragma warning restore CA1031
        {
            return [];
        }
    }

    // A request of a part, made once: a retry makes again only one that failed.
    private sealed class Kept<T>(Func<CancellationToken, Task<T>> send)
    {
        private Task<T>? _sent;

        public Task<T> GetAsync(CancellationToken cancellation) =>
            _sent is { IsFaulted: false, IsCanceled: false } sent ? sent : _sent = send(cancellation);
    }
}
