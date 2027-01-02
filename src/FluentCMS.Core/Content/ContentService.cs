using System.Globalization;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Hooks;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Content.Validation;
using FluentCMS.Core.Events;
using FluentCMS.Core.Idempotency;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Localization;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Telemetry;
using FluentCMS.Jobs;
using FluentCMS.Localization;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Content;

// Where permissions, field limits, hooks, validation and versions meet. A write goes: the permission on the type, then
// in one transaction the entry and its row rule, the expected version, the field limits, BeforeValidate, validation,
// BeforeCreate or BeforeUpdate, the write and the AfterX hooks, and only after the commit the change sink and the
// response, which is read back like any other read so that a hook's values cannot reach it. A call from a hook joins the transaction.
internal sealed partial class ContentService(
    CmsDbContext context,
    SchemaModel schema,
    IOperationContextAccessor accessor,
    IAuthorizationEvaluator evaluator,
    ContentQueryEngine engine,
    ContentQueryOptions queryOptions,
    LocaleFallbackReader fallback,
    ILocaleResolver locales,
    HookPipeline hooks,
    PublishGates gates,
    ValidationPipeline validation,
    EntryStore store,
    RuntimeTypeWrites runtimeTypes,
    EntryCanonicalizer canonicalizer,
    EntryComposer composer,
    ContentEntryMapper mapper,
    ResponseRichText richText,
    RichTextOptions richTextOptions,
    ReferenceResolvers resolvers,
    IEnumerable<IEntryChangeSink> sinks,
    IEnumerable<IEntryChangeStager> stagers,
    EventBuffer events,
    ScheduleStore schedules,
    AutosaveStore autosaves,
    JobFactory jobs,
    ApiKeyPrincipals keys,
    IDataProvider provider,
    ContentWriteOptions writeOptions,
    TimeProvider time,
    TransferImportMode importMode,
    IServiceScopeFactory scopes,
    IdempotencyCommits commits,
    ILogger<ContentService> logger) : IContentService
{
    internal const int DeadlockReruns = 5;

    // The state of the write in progress, which BulkAsync also reads to tell what its last entry did. It holds because a
    // scope's service runs one write at a time: a hook that calls back runs in the flow of that write and joins it, and a
    // write from any other flow while one runs throws (OneAtATimeAsync) rather than mixing the changes of the two.
    private readonly List<EntryChange> _pending = [];

    // The draft versions moved in the transaction in progress, less what rolled back. A caller's transaction ends unseen,
    // so a publish looks only from where it began.
    private readonly List<(Guid Id, string Locale)> _moved = [];
    private readonly AsyncLocal<object?> _writeOfFlow = new();
    private object? _write;
    private bool _ownsTransaction;
    private int _savepoints;
    private int _writes;
    private int _commits;
    private Document? _committed;

    public Task<ContentDocument?> GetAsync(string type, Guid id, GetOptions? options = null, CancellationToken cancellationToken = default) =>
        GetAsync(type, id, options, everySystemField: false, cancellationToken);

    public Task<ContentDocument?> GetAsync(string type, Guid id, GetOptions? options, bool everySystemField, CancellationToken cancellationToken) =>
        ReadEntryAsync(type, id, options, everySystemField, resolvedLocale: null, cancellationToken);

    // A write's own reads pass on the locale its operation resolved for this site, which need not be resolved again, and
    // what it has read or written of the entry.
    private async Task<ContentDocument?> ReadEntryAsync(string type, Guid id, GetOptions? options, bool everySystemField, string? resolvedLocale, CancellationToken cancellationToken, KnownEntry? known = null)
    {
        ArgumentNullException.ThrowIfNull(type);

        options ??= new GetOptions();
        var query = new ContentQuery
        {
            Filter = new FieldFilter("id", FilterOperator.Equal, id),
            Page = new PageRequest { Size = 1, WithTotal = false },
            Select = options.Select,
            Populate = options.Populate,
            PopulateDepth = options.PopulateDepth,
            Status = options.Status,
            Locale = options.Locale,
            Fallback = options.Fallback,
            RichTextFormat = options.RichTextFormat,
        };

        var items = (await ReadAsync(type, query, id, everySystemField, cancellationToken, resolvedLocale: resolvedLocale, known: known)).Items;
        return items.Count > 0 ? items[0] : null;
    }

    public Task<PagedResult<ContentDocument>> QueryAsync(string type, ContentQuery query, CancellationToken cancellationToken = default) =>
        QueryAsync(type, query, everySystemField: false, cancellationToken);

    public Task<PagedResult<ContentDocument>> QueryAsync(string type, ContentQuery query, bool everySystemField, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(query);

        return ReadAsync(type, query, null, everySystemField, cancellationToken);
    }

    public Task<long> CountAsync(string type, CountOptions? options = null, CancellationToken cancellationToken = default) =>
        CountAsync(type, options?.Filter, options?.Status ?? QueryStatus.Published, cancellationToken);

    internal async Task<long> CountAsync(string type, ContentFilter? filter, QueryStatus status, CancellationToken cancellationToken)
    {
        using var span = Span("count", type);

        ArgumentNullException.ThrowIfNull(type);

        var operation = Current();
        var query = new ContentQuery
        {
            Filter = filter,
            Select = ["id"],
            Status = status,
            Site = operation.Site,
            Locale = await ResolveLocaleAsync(operation.Site, operation.Locale, cancellationToken),
            Fallback = LocaleFallback.None,
        };

        return await engine.CountAsync(type, query, cancellationToken);
    }

    public async Task<ContentDocument> CreateAsync(string type, ContentDocument entry, CancellationToken cancellationToken = default)
    {
        using var span = Span("create", type);

        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(entry);

        var write = await BeginAsync(type, ContentOperation.Create, cancellationToken);
        var id = Guid.CreateVersion7();
        var row = await InTransactionAsync(
            write.Type,
            async () =>
            {
                var sent = WithoutReadKeys(write.Type, entry);
                var writable = await evaluator.WritableFieldsAsync(write.Operation, write.Type, ContentOperation.Create, null, write.Target, cancellationToken);
                Reject(write, sent, writable);

                if (write.Type.Kind == SchemaTypeKind.Singleton && await store.AnyEntryAsync(write.Type, write.Site, cancellationToken))
                {
                    throw new ValidationException([new ValidationError("", ContentErrorCodes.SingletonExists, $"{write.Type.Name} is a singleton and already has its entry.")]);
                }

                var document = new Document
                {
                    DocumentId = id,
                    Locale = write.DocumentLocale,
                    Type = write.Type.Name,
                    SiteId = write.DocumentSite,
                    Status = EntryStatus.Draft,
                    DraftVersion = 1,
                    CreatedAt = write.Operation.Timestamp,
                    CreatedBy = write.Operation.AuditPrincipal.Id,
                    UpdatedAt = write.Operation.Timestamp,
                    UpdatedBy = write.Operation.AuditPrincipal.Id,
                };

                ContentDocument composed = new(sent);
                foreach (var field in write.Type.Fields)
                {
                    if (field.DefaultValue is { } value && !composed.ContainsKey(field.Name))
                    {
                        composed[field.Name] = value;
                    }
                }

                var working = Prepare(write, composed, document, null);
                var prepared = EntryJson.Fields(write.Type, working);
                (working, var fields) = await RunBeforeHooksAsync(write, HookKind.BeforeCreate, working, new SaveContext(null, Client(sent), writable, document), cancellationToken, prepared);

                await store.WriteDraftAsync(write.Type, document, isNewDocument: true, StoredRows.None, working, fields, write.Operation, cancellationToken);

                // A row rule on a create grant has no entry to read until now. Each grant then answers for its own
                // fields (spec 4.8): what was written must be allowed by a grant whose rule holds for this entry.
                var written = write.Target with { Found = true };
                if (!await evaluator.CanAccessEntryAsync(write.Operation, write.Type, ContentOperation.Create, id, written, QueryStatus.Draft, cancellationToken))
                {
                    throw new ContentAccessDeniedException(write.Type.Name, CorePermissions.OperationName(ContentOperation.Create));
                }

                var allowed = await evaluator.WritableFieldsAsync(write.Operation, write.Type, ContentOperation.Create, id, written, cancellationToken);
                Reject(write, sent, allowed);
                write.Access.RejectHookChanges(write.Type.Fields.Select(field => field.Name).Where(name => !JsonNode.DeepEquals(prepared[name], fields[name])), write.Type, allowed);

                await hooks.RunAsync(HookKind.AfterCreate, write.Type, write.Operation, working, null, cancellationToken);
                _pending.Add(new EntryChange(EntryChangeKind.DraftSaved, write.Type.Name, id, document.Locale, document.DraftVersion, write.Operation));
                return document;
            },
            cancellationToken);

        return await RespondAsync(write, row);
    }

    public Task<ContentDocument> UpdateAsync(string type, Guid id, ContentDocument entry, int expectedVersion, CancellationToken cancellationToken) =>
        UpdateAsync(type, id, entry, expectedVersion, null, cancellationToken);

    public Task<ContentDocument> UpdateAsync(string type, Guid id, ContentDocument entry, int expectedVersion, UpdateOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(entry);

        return SaveAsync(type, id, entry, expectedVersion, isPatch: false, echoes: options?.ReadFallback != LocaleFallback.None, cancellationToken);
    }

    public Task<ContentDocument> PatchAsync(string type, Guid id, ContentDocument patch, int expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(patch);

        return SaveAsync(type, id, patch, expectedVersion, isPatch: true, echoes: false, cancellationToken);
    }

    public async Task RequireUpdateAsync(string type, Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var span = Span("require-update", type);

        ArgumentNullException.ThrowIfNull(type);

        var write = await BeginAsync(type, ContentOperation.Update, cancellationToken, options?.Locale);
        var (documents, existing, target) = await ReachForSaveAsync(write, id, cancellationToken);
        if (!await ReadsDraftAsync(write, id, documents, existing, target, cancellationToken))
        {
            throw new EntryNotFoundException(write.Type.Name, id);
        }
    }

    public async Task DeleteAsync(string type, Guid id, CancellationToken cancellationToken = default)
    {
        using var span = Span("delete", type);

        ArgumentNullException.ThrowIfNull(type);

        var write = await BeginAsync(type, ContentOperation.Delete, cancellationToken);
        await InTransactionAsync(
            write.Type,
            async () =>
            {
                var (documents, row, stored) = await ReachAllLocalesAsync(write, ContentOperation.Delete, id, trashed: false, cancellationToken);

                var working = ContentCopy.Of(stored);
                var locales = LocalesOf(documents);
                await hooks.RunAsync(HookKind.BeforeDelete, write.Type, write.Operation, working, ContentCopy.Of(stored), locales, cancellationToken);

                // One statement marks every row, in whatever order the database takes them, so each is held first in the lock order.
                // A trash that committed while this one waited for them has marked and announced them already.
                // Its events carry the versions as held, which a save that committed while it waited may have moved (#3608).
                var held = await HoldEveryRowAsync(id, documents, rows => TrashConflictAsync(write, id, row, rows), cancellationToken);
                if (held.Any(document => document.DeletedAt is not null))
                {
                    throw new EntryNotFoundException(write.Type.Name, id);
                }

                await store.SetTrashedAsync(id, write.Operation.Timestamp, write.Operation.AuditPrincipal.Id, cancellationToken);
                await hooks.RunAsync(HookKind.AfterDelete, write.Type, write.Operation, working, ContentCopy.Of(stored), locales, cancellationToken);

                _pending.AddRange(held.Select(document => new EntryChange(EntryChangeKind.Trashed, write.Type.Name, id, document.Locale, document.DraftVersion, write.Operation)));
                return row;
            },
            cancellationToken);
    }

    public async Task<ContentDocument> RestoreAsync(string type, Guid id, CancellationToken cancellationToken = default)
    {
        using var span = Span("restore", type);

        ArgumentNullException.ThrowIfNull(type);

        var write = await BeginAsync(type, ContentOperation.Restore, cancellationToken);
        var restored = await InTransactionAsync(
            write.Type,
            async () =>
            {
                var (documents, row, stored) = await ReachAllLocalesAsync(write, ContentOperation.Restore, id, trashed: true, cancellationToken);

                var working = ContentCopy.Of(stored);
                var locales = LocalesOf(documents);
                await hooks.RunAsync(HookKind.BeforeRestore, write.Type, write.Operation, working, ContentCopy.Of(stored), locales, cancellationToken);
                // As for a trash, a restore that committed while this one waited for the rows has restored them.
                var held = await HoldEveryRowAsync(id, documents, rows => TrashConflictAsync(write, id, row, rows), cancellationToken);
                if (held.Any(document => document.DeletedAt is null))
                {
                    throw new EntryNotFoundException(write.Type.Name, id);
                }

                await store.SetTrashedAsync(id, null, null, cancellationToken);
                await hooks.RunAsync(HookKind.AfterRestore, write.Type, write.Operation, working, ContentCopy.Of(stored), locales, cancellationToken);

                _pending.AddRange(held.Select(document => new EntryChange(EntryChangeKind.Restored, write.Type.Name, id, document.Locale, document.DraftVersion, write.Operation)));
                return row;
            },
            cancellationToken);

        return await RespondAsync(write, restored);
    }

    // No ambient operation is not an anonymous one: it is a bug in the entry point, and nothing runs. A client's origin
    // never runs as the system principal, whatever set it.
    // The type is tagged by the name the schema resolves, so that a caller's arbitrary string never becomes a tag value.
    private System.Diagnostics.Activity? Span(string operation, string? type) =>
        FluentCmsTelemetry.ActivitySource.HasListeners()
            ? FluentCmsTelemetry.Start("content", operation, type is null ? null : schema.FindContentType(type)?.Name, accessor.Current)
            : null;

    private OperationContext Current()
    {
        var operation = accessor.Current
            ?? throw new InvalidOperationException("The content service runs inside an operation; the entry point sets IOperationContextAccessor.Current.");

        if (operation.Principal.IsSystem && !SystemOperation.Allows(operation.Origin) && !(operation.Origin == Origin.Import && importMode.Active))
        {
            throw new InvalidOperationException($"The system principal cannot come from the origin {operation.Origin}.");
        }

        return operation;
    }

    private async Task<string> ResolveLocaleAsync(SiteId site, string? locale, CancellationToken cancellationToken) =>
        await locales.ResolveAsync(new LocaleRequest(site) { Parameter = locale }, cancellationToken);

    // Reads ask the engine, which holds the permission on the type, the row rule, the site and the field limits as one query.
    private async Task<PagedResult<ContentDocument>> ReadAsync(string typeName, ContentQuery query, Guid? id, bool everySystemField, CancellationToken cancellationToken, bool trashed = false, string? resolvedLocale = null, KnownEntry? known = null)
    {
        // A read of the trash has the span of QueryTrashAsync.
        using var span = trashed ? null : Span(id is null ? "query" : "get", typeName);

        richText.ThrowIfUnknown(query.RichTextFormat);

        // The entry point resolves the site before the operation (spec 4.6), and an API key's binding comes first, so a
        // query cannot name another one. The grants are read against the site named, which is why this comes first.
        var operation = Current();
        if (query.Site is { } asked && asked != operation.Site && !operation.Principal.IsSystem)
        {
            throw new ValidationException([new ValidationError("site", QueryErrorCodes.InvalidParameter, "A query reads the site of its operation.")]);
        }

        var site = query.Site ?? operation.Site;
        var locale = resolvedLocale ?? await ResolveLocaleAsync(site, query.Locale ?? operation.Locale, cancellationToken);
        var everyLocale = locale == ILocaleResolver.All;
        if (trashed && everyLocale)
        {
            throw new ValidationException([new ValidationError("locale", QueryErrorCodes.InvalidParameter, "The trash is read in one locale.")]);
        }

        var oneLocale = everyLocale ? await ResolveLocaleAsync(site, null, cancellationToken) : locale;

        var bound = query with { Site = site, Locale = oneLocale };
        var budget = new PopulateBudget();
        IReadOnlyList<ContentDocument> found = [];
        ContentQueryResult? page = null;
        if (!everyLocale || id is null)
        {
            page = trashed ? await engine.ExecuteTrashAsync(typeName, bound, everySystemField, budget, cancellationToken)
                : everyLocale ? await engine.ExecuteEveryLocaleAsync(typeName, bound, await fallback.AnchorLocalesAsync(site, cancellationToken), cancellationToken)
                : await engine.ExecuteAsync(typeName, bound, everySystemField, known, budget, cancellationToken);
            found = page.Items;
        }

        // The type is known here, or the engine refused it; a read of every locale by id has not asked the engine yet.
        var type = schema.FindContentType(typeName)
            ?? throw new ValidationException([new ValidationError("type", QueryErrorCodes.UnknownField, $"'{typeName}' is not a content type that can be read.")]);

        var access = new FieldAccess(await evaluator.ResolveAsync(operation, cancellationToken), schema);
        if (everyLocale)
        {
            var ids = id is { } single ? [single] : found.Select(entry => (Guid)entry["id"]!).ToList();
            var items = await ReadEveryLocaleAsync(type, bound, ids, site, operation, access, budget, cancellationToken);
            return new PagedResult<ContentDocument>(items, page?.Total, page?.Page, page?.PageSize ?? 1, page?.NextCursor) { SearchTruncated = page?.SearchTruncated ?? false };
        }

        var target = new AccessTarget(type.Scope == ContentScope.Global ? operation.Site : site, locale);
        foreach (var entry in found)
        {
            access.OmitUnreadable(entry, type, target);
        }

        if (type.Localized)
        {
            found = await ApplyFallbackAsync(type, bound, found, id, site, locale, access, target, budget, cancellationToken);
        }

        if (!ResponseRichText.IsJson(query.RichTextFormat))
        {
            await richText.ApplyAsync(type, found, query.RichTextFormat!, resolvers, locale, cancellationToken);
        }

        return new PagedResult<ContentDocument>(found, page?.Total, page?.Page, page?.PageSize ?? found.Count, page?.NextCursor) { SearchTruncated = page?.SearchTruncated ?? false };
    }

    private async Task<IReadOnlyList<ContentDocument>> ApplyFallbackAsync(SchemaType type, ContentQuery query, IReadOnlyList<ContentDocument> found, Guid? id, SiteId site, string locale, FieldAccess access, AccessTarget target, PopulateBudget budget, CancellationToken cancellationToken)
    {
        var chain = await fallback.ChainAsync(site, locale, query.Fallback, cancellationToken);
        if (found.Count > 0 || id is not { } single || query.Fallback == LocaleFallback.None)
        {
            await fallback.ApplyAsync(type.Name, query, found, chain, budget, cancellationToken);
            return found;
        }

        // An entry read by id that has no row in this locale is served by the first locale of the chain that has one,
        // and every localized field it holds then counts as fallen back. A list does not do this: decision 44.
        if (await fallback.ReadFromChainAsync(type.Name, query, single, chain, budget, cancellationToken) is not { } served)
        {
            return [];
        }

        // Read under the locale that served it, and limited as well by what the requested locale lets the principal read.
        served.Remove(LocaleFallbackReader.FallbacksKey, out var map);
        access.OmitUnreadable(served, type, target);
        if (map is ContentDocument fields)
        {
            foreach (var name in fields.Keys.Where(name => !served.ContainsKey(name)).ToList())
            {
                fields.Remove(name);
            }

            served[LocaleFallbackReader.FallbacksKey] = fields;
        }

        return [served];
    }

    private async Task<List<ContentDocument>> ReadEveryLocaleAsync(SchemaType type, ContentQuery query, IReadOnlyList<Guid> ids, SiteId site, OperationContext operation, FieldAccess access, PopulateBudget budget, CancellationToken cancellationToken)
    {
        var byEntry = await fallback.ReadAllAsync(type.Name, query with { Fallback = LocaleFallback.None }, ids, site, budget, cancellationToken);
        List<ContentDocument> items = [];
        Dictionary<string, List<ContentDocument>> byLocale = new(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var map = byEntry[id];
            foreach (var (code, value) in map)
            {
                var entry = (ContentDocument)value!;
                access.OmitUnreadable(entry, type, new AccessTarget(type.Scope == ContentScope.Global ? operation.Site : site, code));
                if (!byLocale.TryGetValue(code, out var entries))
                {
                    entries = [];
                    byLocale[code] = entries;
                }

                entries.Add(entry);
            }

            if (map.Count > 0)
            {
                items.Add(new ContentDocument { ["id"] = id, ["locales"] = map });
            }
        }

        // Rendered per locale, so that the media of every entry in one locale is resolved at once.
        if (!ResponseRichText.IsJson(query.RichTextFormat))
        {
            foreach (var (code, entries) in byLocale)
            {
                await richText.ApplyAsync(type, entries, query.RichTextFormat!, resolvers, code, cancellationToken);
            }
        }

        return items;
    }

    // What a typed write may name: a class holds a default for whatever the principal could not read.
    internal async Task<(Func<SchemaField, bool> CanRead, bool IsSystem)> TypedWriteLimitsAsync(string typeName, CancellationToken cancellationToken)
    {
        var operation = Current();
        var type = schema.FindContentType(typeName)
            ?? throw new ValidationException([new ValidationError("type", QueryErrorCodes.UnknownField, $"'{typeName}' is not a content type.")]);

        var target = new AccessTarget(operation.Site, await ResolveLocaleAsync(operation.Site, operation.Locale, cancellationToken));
        var permissions = await evaluator.ResolveAsync(operation, cancellationToken);
        return (field => permissions.CanReadField(type, field.Name, target), permissions.IsSystem);
    }

    private async Task<WriteScope> BeginAsync(string typeName, ContentOperation operationKind, CancellationToken cancellationToken, string? locale = null) =>
        await BeginAsync(Current(), typeName, operationKind, locale, cancellationToken);

    private async Task<WriteScope> BeginAsync(OperationContext operation, string typeName, ContentOperation operationKind, string? locale, CancellationToken cancellationToken)
    {
        var type = await TypeOfAsync(typeName, writes: operationKind != ContentOperation.Read, cancellationToken);
        var resolved = await ResolveLocaleAsync(operation.Site, locale ?? operation.Locale, cancellationToken);
        if (resolved == ILocaleResolver.All)
        {
            throw new ValidationException([new ValidationError("locale", QueryErrorCodes.InvalidParameter, "A write needs one locale.")]);
        }

        var target = new AccessTarget(operation.Site, resolved);
        var permissions = await evaluator.ResolveAsync(operation, cancellationToken);
        if (!permissions.Allows(type, operationKind, target))
        {
            throw new ContentAccessDeniedException(type.Name, CorePermissions.OperationName(operationKind));
        }

        return new WriteScope(operation, type, operation.Site, resolved, target, permissions, new FieldAccess(permissions, schema));
    }

    // A type to write that this instance does not know may be one of the definitions that it cannot take.
    private async Task<SchemaType> TypeOfAsync(string typeName, bool writes, CancellationToken cancellationToken)
    {
        if (schema.FindContentType(typeName) is { } type)
        {
            return type;
        }

        if (writes)
        {
            await runtimeTypes.EnsureAsync(schema, cancellationToken);
        }

        throw new ValidationException([new ValidationError("type", QueryErrorCodes.UnknownField, $"'{typeName}' is not a content type.")]);
    }

    // A flow joins only the write it started, so work it left running after that write cannot join a later one. Once a hook
    // of the scope was left running it may still use the scope's context and may call back in here, joining whatever write
    // runs then, so no write runs in the scope after it, and none that ran then commits.
    private async Task<T> OneAtATimeAsync<T>(Func<Task<T>> write)
    {
        hooks.ThrowIfLeftRunning();

        if (Volatile.Read(ref _write) is { } running && ReferenceEquals(_writeOfFlow.Value, running))
        {
            return await write();
        }

        var mine = new object();
        if (Interlocked.CompareExchange(ref _write, mine, null) is not null)
        {
            throw new InvalidOperationException("The content service of this scope is already running a write from another flow. A scope runs one operation at a time; give each concurrent operation a scope of its own.");
        }

        try
        {
            _writeOfFlow.Value = mine;
            return await write();
        }
        finally
        {
            Interlocked.Exchange(ref _write, null);
        }
    }

    // A write of an entry of the type. One of a type defined at run time asks whether this build can take the newest
    // definitions before anything of it runs, and again behind its last statement, for definitions stored while it ran (#4331).
    private Task<T> InTransactionAsync<T>(SchemaType type, Func<Task<T>> work, CancellationToken cancellationToken) =>
        InTransactionAsync(
            type.Storage != SchemaStorage.Document
                ? work
                : async () =>
                {
                    await runtimeTypes.EnsureAsync(schema, cancellationToken);
                    var result = await work();
                    await runtimeTypes.EnsureAsync(schema, cancellationToken);
                    return result;
                },
            cancellationToken);

    // Runs writes as one transaction and tells the sink what committed. A write inside another transaction takes a
    // savepoint, so that one that fails leaves nothing behind for that transaction to commit. Internal for #2703.
    internal Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken) =>
        OneAtATimeAsync(() =>
        {
            _writes++;
            return TransactAsync(work, cancellationToken);
        });

    private async Task<T> TransactAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var tracked = TrackerSnapshot.Take(context);
        if (context.Database.CurrentTransaction is { } outer)
        {
            try
            {
                return await InSavepointAsync(outer, work, cancellationToken);
            }
            catch (Exception) when (hooks.LeftRunning)
            {
                tracked.Restore();
                throw;
            }
            catch (EntryRowsAddedException added) when (!_ownsTransaction && added.Conflict is { } conflict)
            {
                throw conflict;
            }
            catch (Exception exception) when (exception is not EntryBusyException && provider.IsLockTimeout(exception))
            {
                throw new EntryBusyException(writeOptions.LockTimeout, exception);
            }
        }

        var keyRerun = false;
        var rowsRerun = false;
        for (var deadlocks = 0; ; )
        {
            try
            {
                return await InOwnTransactionAsync(work, cancellationToken);
            }
            catch (Exception) when (hooks.LeftRunning)
            {
                // Never run again, and whatever it failed with, what it left tracked goes: the hook left running still holds
                // the context, and so may a caller that goes on after the failure.
                tracked.Restore();
                throw;
            }
            catch (EntryRowsAddedException added) when (rowsRerun && added.Conflict is { } conflict)
            {
                throw conflict;
            }
            catch (EntryRowsAddedException) when (!rowsRerun)
            {
                // A locale was added to the entry between the read of its rows and their holds. Run once more, on the context
                // as it was: the rows are then read with it, and its checks, hooks and events run as for the others (#3524).
                rowsRerun = true;
                tracked.Restore();
            }
            catch (Exception exception) when (!keyRerun && provider.IsUniqueViolation(exception))
            {
                // Another writer committed the same key between this write's checks and its insert, which only a database
                // that does not serialise writers lets happen. Run once more, on the context as it was: the checks then
                // see that writer and refuse as they would have had it come first (spec 4.4). A write joined to this one
                // runs again with it.
                keyRerun = true;
                tracked.Restore();
            }
            catch (Exception exception) when (deadlocks < DeadlockReruns && provider.IsDeadlock(exception))
            {
                // Another writer deadlocked with this one and won. The writers that met can meet again on the rerun, so a
                // victim runs again a few times, each after a jittered pause, which lets one of them commit (#2959).
                tracked.Restore();
                await PauseAfterDeadlockAsync(++deadlocks, cancellationToken);
            }
            catch (Exception exception) when (exception is not EntryBusyException && provider.IsLockTimeout(exception))
            {
                // Not run again: the holder may hold on for as long as its hooks run, so the caller decides when to try (#3573).
                throw new EntryBusyException(writeOptions.LockTimeout, exception);
            }
        }
    }

    internal static Task PauseAfterDeadlockAsync(int deadlocks, CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(20 * deadlocks * (1 + Random.Shared.NextDouble())), cancellationToken);

    private async Task<T> InOwnTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        // On SQLite this takes the write lock at once, so a second writer waits here and then sees the first one's version.
        var committed = false;
        T result;
        var transaction = await provider.BeginWriteAsync(context, writeOptions.LockTimeout, cancellationToken);
        _ownsTransaction = true;
        events.Open();
        try
        {
            result = await work();
            await StageAsync([.. _pending], cancellationToken);
            hooks.ThrowIfLeftRunning();
            await transaction.CommitAsync(CancellationToken.None);
            committed = true;
            _commits++;
            _committed = result as Document;

            // A keyed request goes on from here although its client goes away, so that its answer is kept for a retry.
            commits.Committed();
        }
        finally
        {
            _ownsTransaction = false;
            _moved.Clear();
            events.Close();
            if (!committed)
            {
                _pending.Clear();
                events.Clear();
            }

            await EndAsync(transaction);
        }

        await PublishCommittedAsync();
        return result;
    }

    // A hook that was left may hold the connection in a command, its reader open. SqlClient without MARS then refuses the
    // rollback and throws it out of the disposal (Npgsql closes the reader first, so its rollback succeeds). The caller gets
    // what the write failed with rather than that refusal, but the transaction and its locks stay until the scope disposes
    // the context, whose closed connection rolls them back; the scope's guard keeps it from committing meanwhile.
    private async Task EndAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.DisposeAsync();
        }
        catch (Exception exception) when (hooks.LeftRunning)
        {
            ContentLog.RollbackLeftToScope(logger, exception);
        }
    }

    private async Task<T> InSavepointAsync<T>(IDbContextTransaction outer, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var pending = _pending.Count;
        var moved = _moved.Count;
        var buffered = events.Mark;
        var savepoint = string.Create(CultureInfo.InvariantCulture, $"cms_content_{++_savepoints}");
        if (outer.SupportsSavepoints)
        {
            await outer.CreateSavepointAsync(savepoint, cancellationToken);
        }

        T result;
        try
        {
            result = await work();

            // The end of a transaction someone else began cannot be seen, so in-process handlers are never told. The rows of
            // the outbox handlers go in with the transaction, and commit or roll back with it.
            if (!_ownsTransaction)
            {
                await StageAsync([.. _pending.Skip(pending)], cancellationToken);
            }

            // In the try, so that a savepoint that may not be released is rolled back.
            hooks.ThrowIfLeftRunning();
        }
        catch
        {
            _pending.RemoveRange(pending, _pending.Count - pending);
            _moved.RemoveRange(moved, _moved.Count - moved);
            events.Truncate(buffered);

            // Without a savepoint the failed write's rows cannot be undone alone, and the transaction must not be
            // able to commit them, so all of it goes. SQL Server with MARS reports none. The rollback goes to the
            // driver's transaction, so that EF still holds it, ended: a write the caller goes on with then fails, as
            // its commit does, rather than running and committing on its own (#2711). A transaction the database
            // ended itself, as SQL Server ends a deadlock victim's, has nothing left to roll back.
            var driver = outer.GetDbTransaction();
            if (driver.Connection is not null && outer.SupportsSavepoints)
            {
                await outer.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            }
            else if (driver.Connection is not null)
            {
                await driver.RollbackAsync(CancellationToken.None);
            }

            throw;
        }

        if (outer.SupportsSavepoints)
        {
            await outer.ReleaseSavepointAsync(savepoint, CancellationToken.None);
        }

        if (!_ownsTransaction)
        {
            _pending.RemoveRange(pending, _pending.Count - pending);
            events.Truncate(buffered);
        }

        return result;
    }

    // Still inside the transaction: what the outbox handlers must not lose is written with the write, and a failure here fails it.
    private async Task StageAsync(IReadOnlyList<EntryChange> changes, CancellationToken cancellationToken)
    {
        foreach (var stager in stagers)
        {
            await stager.StageAsync(context, changes, cancellationToken);
        }

        if (_ownsTransaction)
        {
            await events.StageAsync(context, cancellationToken);
        }
    }

    // The write has committed: neither a failing sink nor a cancelled caller may turn it into a failure (spec 4.11).
    private async Task PublishCommittedAsync()
    {
        List<EntryChange> changes = [.. _pending];
        _pending.Clear();
        var buffered = events.Take();
        foreach (var change in changes)
        {
            foreach (var sink in sinks)
            {
                try
                {
                    await sink.PublishAsync(change, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    ContentLog.SinkFailed(logger, exception, change.Kind, change.Type, change.Id, change.Locale);
                }
            }
        }

        try
        {
            await events.DispatchAsync(buffered);
        }
        catch (Exception exception)
        {
            ContentLog.EventsFailed(logger, exception);
        }
    }

    // What a save of the draft is checked against. A locale the entry does not have yet is read against the locale it does
    // have, and belongs to the same owner.
    private static AccessTarget SaveTarget(WriteScope write, List<Document> documents, Document? existing) =>
        (existing is null ? write.Target with { RowLocale = documents[0].Locale } : write.Target) with
        {
            EntryLocales = [.. documents.Select(item => item.Locale).Append(write.DocumentLocale).Distinct(StringComparer.OrdinalIgnoreCase)],
            Found = true,
        };

    // The rows of an entry as a save finds them, once BeginAsync let the principal update the type: what a save, its autosave
    // and RequireUpdateAsync refuse, they refuse here. Existing is null for a locale that the save would add.
    private async Task<(List<Document> Documents, Document? Existing, AccessTarget Target)> ReachForSaveAsync(WriteScope write, Guid id, CancellationToken cancellationToken)
    {
        var documents = await store.DocumentsAsync(write.Type, id, write.Site, trashed: false, cancellationToken);
        if (documents.Count == 0)
        {
            throw new EntryNotFoundException(write.Type.Name, id);
        }

        var existing = documents.Find(item => item.Locale == write.DocumentLocale);
        var target = SaveTarget(write, documents, existing);
        return await evaluator.CanAccessEntryAsync(write.Operation, write.Type, ContentOperation.Update, id, target, QueryStatus.Draft, cancellationToken)
            ? (documents, existing, target)
            : throw new EntryNotFoundException(write.Type.Name, id);
    }

    // Whether the principal may read the draft in the locale of the write or in another one the entry has, each by the grants
    // of its own locale. Any of them tells that the entry is there. A row in the locale of the write that the principal may not
    // read is not told apart from none, or the answer would say that it is there.
    private async Task<bool> ReadsDraftAsync(WriteScope write, Guid id, List<Document> documents, Document? existing, AccessTarget target, CancellationToken cancellationToken)
    {
        if (existing is not null && await ReadsAsync(target))
        {
            return true;
        }

        foreach (var document in documents.Where(document => document != existing))
        {
            if (await ReadsAsync(target with { Locale = document.Locale, RowLocale = null }))
            {
                return true;
            }
        }

        return false;

        ValueTask<bool> ReadsAsync(AccessTarget row) =>
            evaluator.CanAccessEntryAsync(write.Operation, write.Type, ContentOperation.Read, id, row, QueryStatus.Draft, cancellationToken);
    }

    private async Task<ContentDocument> SaveAsync(string typeName, Guid id, ContentDocument changes, int expectedVersion, bool isPatch, bool echoes, CancellationToken cancellationToken)
    {
        using var span = Span(isPatch ? "patch" : "update", typeName);

        var write = await BeginAsync(typeName, ContentOperation.Update, cancellationToken);
        var type = write.Type;
        KnownEntry? known = null;
        var writes = 0;
        var row = await InTransactionAsync(
            write.Type,
            async () =>
            {
                known = new KnownEntry();
                writes = _writes;
                var (documents, existing, target) = await ReachForSaveAsync(write, id, cancellationToken);
                var addsLocale = existing is null;

                var document = existing ?? new Document
                {
                    DocumentId = id,
                    Locale = write.DocumentLocale,
                    Type = type.Name,
                    SiteId = documents[0].SiteId,
                    Status = EntryStatus.Draft,
                    DraftVersion = 0,
                    CreatedAt = write.Operation.Timestamp,
                    CreatedBy = documents[0].CreatedBy,
                    UpdatedAt = write.Operation.Timestamp,
                    UpdatedBy = write.Operation.AuditPrincipal.Id,
                };

                if (document.DraftVersion != expectedVersion)
                {
                    throw await ConflictAsync(write, id, expectedVersion, document.DraftVersion, cancellationToken);
                }

                var writable = await evaluator.WritableFieldsAsync(write.Operation, type, ContentOperation.Update, id, target, cancellationToken);
                var draft = await store.ReadDraftAsync(type, document, cancellationToken);
                var (stored, rows) = draft;
                var sent = WithoutReadKeys(type, changes);
                if (echoes)
                {
                    sent = await WithoutFallbackEchoesAsync(write, id, sent, stored, cancellationToken);
                }

                // A write answers what a read showed, so what that read left out is not the client's to change.
                var needsRead = NeedsWhatARead(write, sent, isPatch);
                var shown = needsRead ? await ReadShownAsync(write, id, documents, addsLocale, addsLocale ? null : Known(known, type, document, draft), cancellationToken) : null;
                var unseen = needsRead ? await UnseenNestedTargetsAsync(write, stored, shown, cancellationToken) : null;
                var refused = WithoutUnchangedInside(write, isPatch ? sent : WithoutUnchanged(write, sent, shown, writable, addsLocale), stored, shown, unseen, writable, addsLocale);
                Reject(write, refused, writable);

                var composed = isPatch
                    ? composer.Patch(type, stored, refused)
                    : EntryComposer.Replace(type, stored, refused, field => Keeps(write, field, writable, addsLocale));
                var working = Prepare(write, composed, document, stored);
                composer.CarryProtected(type, stored, working, includingGroups: !isPatch || !write.Permissions.IsSystem, unseen);
                await KeepUnreadableTargetsAsync(write, stored, shown, working, isPatch, cancellationToken);

                var movedBefore = _moved.Count;
                (working, var fields) = await RunBeforeHooksAsync(write, HookKind.BeforeUpdate, working, new SaveContext(stored, Client(refused), writable, document), cancellationToken);

                var sharedChanged = SharedChanged(type, fields, stored);
                var next = expectedVersion + 1;
                var read = document.Status;

                // A Published entry's draft is what is published. A Modified one is decided once its swap holds the row.
                var status = document.PublishedVersion is null ? read : read == EntryStatus.Published && SameFields(type, fields, stored) ? EntryStatus.Published : EntryStatus.Modified;

                // Adding a locale writes the shared row as this write read it, so it moves the other locales as a change would.
                var movesShared = sharedChanged || addsLocale;
                var advanced = await AdvanceVersionsAsync(write, id, addsLocale ? null : document, expectedVersion, status, movesShared ? documents : [], cancellationToken, decide: addsLocale ? null : StatusOf(write, fields, cancellationToken), movedBefore: movedBefore);
                if (addsLocale)
                {
                    document.DraftVersion = next;
                }
                else
                {
                    await SettleOwnStatusAsync(write, document, read, fields, cancellationToken);
                }

                // The write changes a row of its own type, which a row rule on a relation to that type may read.
                known.Readable.Forget(type);
                known.References = await store.WriteDraftAsync(type, document, isNewDocument: addsLocale, rows, working, fields, write.Operation, cancellationToken);
                known.ReferencesVersion = document.DraftVersion;
                if (movesShared)
                {
                    await RecomputeOtherLocalesAsync(write, document, cancellationToken, advanced, sharedChanged ? null : AddedMessage(document));
                }

                var skipped = await SkipStalePublishesAsync(write, sharedChanged ? documents : [document], document, cancellationToken);

                // A write may not take an entry out of the reach of the rule that let the principal change it. With no
                // rule there is nothing to ask: the write has not moved the entry out of its site.
                if (write.Permissions.RowRuleOf(type, ContentOperation.Update, write.Target) is not null
                    && !await evaluator.CanAccessEntryAsync(write.Operation, type, ContentOperation.Update, id, write.Target with { Found = true }, QueryStatus.Draft, cancellationToken))
                {
                    throw new ContentAccessDeniedException(type.Name, CorePermissions.OperationName(ContentOperation.Update));
                }

                EntryStore.ApplySystem(working, document);
                await hooks.RunAsync(HookKind.AfterUpdate, type, write.Operation, working, ContentCopy.Of(stored), cancellationToken);
                _pending.Add(new EntryChange(EntryChangeKind.DraftSaved, type.Name, id, document.Locale, document.DraftVersion, write.Operation));
                _pending.AddRange(skipped);
                return document;
            },
            cancellationToken);

        // Another write in this scope since, by a hook, a validator or a handler of what committed, may have changed the
        // references, so the response then reads them.
        return await RespondAsync(write, row, _writes == writes ? known : null);
    }

    // The documents and the draft rows come from this transaction, as a read of the entry in the write's site, locale and
    // state would find them.
    private static KnownEntry Known(KnownEntry known, SchemaType type, Document document, StoredDraft draft)
    {
        if (draft.Rows.Shared is { } shared && (!type.Localized || draft.Rows.Localized is not null))
        {
            known.Row = new QueryRow { Document = document, Shared = shared, Localized = draft.Rows.Localized! };
        }

        known.References = draft.References;
        known.ReferencesVersion = document.DraftVersion;
        return known;
    }

    // A full update sends what a read gave it: a field the principal can see but not change is no write as long as it
    // is the same. The comparison is with what that read showed, on this row and with the relation targets it may read,
    // so the answer tells it nothing it could not read anyway. A value that names a hidden field is never the same.
    private ContentDocument WithoutUnchanged(WriteScope write, ContentDocument changes, ContentDocument? shown, WritableFields writable, bool addsLocale)
    {
        ContentDocument result = [];
        foreach (var (key, value) in changes)
        {
            var unchanged = shown is not null
                && write.Type.FindField(key) is { Hidden: false } field
                && (field.ReadOnly || !writable.Includes(key))
                && (!addsLocale || !field.Localizable)
                && shown.TryGetValue(key, out var visible)
                && write.Access.IsClean(field, value, write.Type)
                && canonicalizer.TryRead(field, value, out var read)
                && canonicalizer.TryRead(field, visible, out var seen)
                && JsonNode.DeepEquals(Visible(field, read), Visible(field, seen));

            if (!unchanged)
            {
                result[key] = value;
            }
        }

        return result;
    }

    private bool NeedsWhatARead(WriteScope write, ContentDocument sent, bool isPatch) =>
        !write.Permissions.IsSystem
        && (!isPatch
            || FieldStorage.Of(schema, write.Type).Any(item => item.Kind == FieldStorageKind.Reference && item.Field.Multiple && sent.ContainsKey(QueryPaths.ApiPath(write.Type, item).Split('.')[0]))
            || sent.Keys.Any(key => write.Type.FindField(key)?.FieldType is FieldTypeNames.Blocks or FieldTypeNames.Component or FieldTypeNames.RichText));

    private async Task<HashSet<Guid>> UnseenNestedTargetsAsync(WriteScope write, ContentDocument stored, ContentDocument? shown, CancellationToken cancellationToken)
    {
        var nested = new NestedTargets(schema);
        var seen = shown is null ? null : nested.Collect(write.Type, shown);
        HashSet<Guid> unseen = [];
        foreach (var (name, ids) in nested.Collect(write.Type, stored))
        {
            var left = ids.Except(seen?.GetValueOrDefault(name) ?? []).ToList();
            if (left.Count > 0)
            {
                unseen.UnionWith(await KeptTargetsAsync(write, name, left, cancellationToken));
            }
        }

        return unseen;
    }

    // Which of the targets a read left out stay. All of them, so that the result, and any warning on it later, is the same
    // whatever the id is. Only a principal whose read of that type has no row rule and no locale limit may lose one that
    // is not there, trashed counting as there: a read tells it that anyway, and it is how a ghost gets cleared.
    private async Task<List<Guid>> KeptTargetsAsync(WriteScope write, string targetName, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (schema.FindContentType(targetName) is not { } target
            || !write.Permissions.ReadsEveryRow(target, write.Target))
        {
            return ids;
        }

        return await store.ExistingTargetsAsync(target, ids, write.Site, cancellationToken);
    }

    // A locale being added has no row to read, so this reads a locale it has for the shared fields. One that has since
    // been disabled cannot be read, and the next one may. known is what the write read of its own locale's row; the row
    // is not the entry once the write has changed it.
    private async Task<ContentDocument?> ReadShownAsync(WriteScope write, Guid id, List<Document> documents, bool addsLocale, KnownEntry? known, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var locale in addsLocale ? documents.Select(document => document.Locale) : [write.Locale])
            {
                if (await ReadDraftOrNullAsync(write, id, locale, LocaleFallback.None, cancellationToken, known) is { } shown)
                {
                    return shown;
                }
            }

            return null;
        }
        finally
        {
            if (known is not null)
            {
                known.Row = null;
            }
        }
    }

    // What a read gave comes back with the targets it may not read missing. They are not the client's to remove, so each
    // goes back where it was in a multiple relation, which leaves a list sent as it was read unchanged, and a single
    // relation sent empty keeps its target. A patch names what it changes, so an explicit null on a single one clears.
    // The system principal reads everything and keeps nothing.
    private async Task KeepUnreadableTargetsAsync(WriteScope write, ContentDocument stored, ContentDocument? shown, ContentDocument working, bool isPatch, CancellationToken cancellationToken)
    {
        if (write.Permissions.IsSystem)
        {
            return;
        }

        ContentDocument seen = [];
        foreach (var field in write.Type.Fields)
        {
            if (shown is not null && shown.TryGetValue(field.Name, out var visible) && canonicalizer.TryRead(field, visible, out var read))
            {
                seen[field.Name] = read;
            }
        }

        foreach (var item in FieldStorage.Of(schema, write.Type).Where(item => item.Kind == FieldStorageKind.Reference && (!isPatch || item.Field.Multiple)))
        {
            var before = IdsOf(EntryPaths.ValueAt(stored, item, write.Type));
            var unseen = before.Except(IdsOf(EntryPaths.ValueAt(seen, item, write.Type))).ToList();
            if (unseen.Count == 0)
            {
                continue;
            }

            var kept = await KeptTargetsAsync(write, EntryPaths.ReferenceTarget(item.Field), unseen, cancellationToken);
            var sent = IdsOf(EntryPaths.ValueAt(working, item, write.Type));
            if (item.Field.Multiple)
            {
                for (var index = 0; index < before.Count; index++)
                {
                    if (kept.Contains(before[index]) && !sent.Contains(before[index]))
                    {
                        sent.Insert(Math.Min(index, sent.Count), before[index]);
                    }
                }

                EntryPaths.SetAt(working, item, write.Type, sent.ToArray());
            }
            else if (sent.Count == 0 && kept.Count > 0)
            {
                EntryPaths.SetAt(working, item, write.Type, kept[0]);
            }
        }
    }

    private static List<Guid> IdsOf(object? value) => value switch
    {
        Guid id => [id],
        Guid[] ids => [.. ids],
        _ => [],
    };

    // What a read adds is no value to write.
    private static ContentDocument WithoutReadKeys(SchemaType type, ContentDocument changes)
    {
        List<string> added = [.. ((string[])[LocaleFallbackReader.FallbacksKey, PublishGateKey, RefusedScheduleKey]).Where(key => changes.ContainsKey(key) && !HasField(type, key))];
        if (added.Count == 0)
        {
            return changes;
        }

        var result = new ContentDocument(changes);
        foreach (var key in added)
        {
            result.Remove(key);
        }

        return result;
    }

    // A full update sends back what a read gave it, and for a field empty in this locale that was another locale's
    // value. Sent unchanged it is not a translation, so it counts as not sent; a different value is an edit. A patch
    // names what it changes, and so does an update whose values were read without fallback, which can echo nothing.
    // The chain is only read when there is such a field.
    private async Task<ContentDocument> WithoutFallbackEchoesAsync(WriteScope write, Guid id, ContentDocument sent, ContentDocument stored, CancellationToken cancellationToken)
    {
        List<(SchemaField Field, object? Read)> candidates = [];
        foreach (var field in write.Type.Fields.Where(field => field.Localizable && !field.Hidden && sent.ContainsKey(field.Name)))
        {
            if (LocaleFallbackReader.IsMissing(stored.GetValueOrDefault(field.Name))
                && canonicalizer.TryRead(field, sent[field.Name], out var read)
                && !LocaleFallbackReader.IsMissing(read))
            {
                candidates.Add((field, read));
            }
        }

        if (candidates.Count == 0
            || await ReadDraftOrNullAsync(write, id, write.Locale, LocaleFallback.Chain, cancellationToken) is not { } served
            || served.GetValueOrDefault(LocaleFallbackReader.FallbacksKey) is not ContentDocument fallenBack)
        {
            return sent;
        }

        var result = new ContentDocument(sent);
        foreach (var (field, read) in candidates)
        {
            if (fallenBack.ContainsKey(field.Name)
                && canonicalizer.TryRead(field, served.GetValueOrDefault(field.Name), out var chain)
                && JsonNode.DeepEquals(Visible(field, read), Visible(field, chain)))
            {
                result.Remove(field.Name);
            }
        }

        return result;
    }

    private static JsonObject Client(ContentDocument sent) => (JsonObject)EntryJson.ToNode(sent)!;

    private JsonNode? Visible(SchemaField field, object? value)
    {
        var node = EntryJson.ToNode(value);
        HiddenFields.Remove(schema, node, field);
        return node;
    }

    private static bool Keeps(WriteScope write, SchemaField field, WritableFields writable, bool addsLocale) =>
        field.Hidden
        || field.ReadOnly
        || !writable.Includes(field.Name)
        || !write.Permissions.CanReadField(write.Type, field.Name, write.Target)
        || (addsLocale && !field.Localizable);

    private static void Reject(WriteScope write, ContentDocument changes, WritableFields writable)
    {
        try
        {
            write.Access.RejectUnwritable(changes, write.Type, writable);
        }
        catch (ArgumentException exception)
        {
            // JSON that repeats a key cannot be read, and so cannot be shown to stay within the limits.
            throw new ValidationException([new ValidationError("", ValidationErrorCodes.InvalidValue, exception.Message)]);
        }
    }

    // A hidden field shows to no one, and the rest as the principal's grants say. A nested source goes with the field
    // that holds it, since an allow-list names top-level fields.
    private static bool MayDerive(WriteScope write, SchemaType owner, SchemaField source) =>
        !source.Hidden && (owner != write.Type || write.Permissions.CanReadField(write.Type, source.Name, write.Target));

    // The canonicalizer refuses a value as it reads it, before EntryErrors sorts what the principal may hear of, and its
    // refusal of a block names the block's type and node: on a field the principal cannot read it names nothing (#3608).
    // The entry is read again only then, and a value too deep to read, which the canonicalizer refuses first, is left out.
    private ContentDocument Canonicalize(WriteScope write, ContentDocument entry, Func<ContentDocument> canonicalize)
    {
        try
        {
            return canonicalize();
        }
        catch (ValidationException refused) when (!write.Permissions.IsSystem && refused.Errors.Any(error => !ReadsTopField(write, error.Path)))
        {
            JsonObject now;
            try
            {
                now = EntryJson.Fields(write.Type, entry);
            }
            catch (System.Text.Json.JsonException)
            {
                now = [];
            }

            var errors = new EntryErrors(schema, write.Type, write.Permissions, write.Target).Hide(refused.Errors, now, EntryErrors.UnreadableStored);
            if (errors.SequenceEqual(refused.Errors))
            {
                throw;
            }

            throw new ValidationException(errors);
        }
    }

    private static bool ReadsTopField(WriteScope write, string path)
    {
        var end = path.IndexOfAny(['.', '[']);
        return write.Type.FindField(end >= 0 ? path[..end] : path) is not { } field
            || (!field.Hidden && write.Permissions.CanReadField(write.Type, field.Name, write.Target));
    }

    private ContentDocument Prepare(WriteScope write, ContentDocument composed, Document document, ContentDocument? stored, ContentDocument? comingBack = null)
    {
        var working = Canonicalize(write, composed, () => canonicalizer.Canonicalize(write.Type, composed, (owner, source) => MayDerive(write, owner, source), stored, keepUnchanged: true, comingBack));
        ContentDocument withSystem = [];
        EntryStore.ApplySystem(withSystem, document);
        foreach (var (key, value) in working)
        {
            if (SystemField.Find(key) is null)
            {
                withSystem[key] = value;
            }
        }

        return withSystem;
    }

    // Validation runs on what hooks left, and again if BeforeCreate or BeforeUpdate changed it, so that a hook cannot get
    // a value past it. A hook is held to the principal's field limits as well, except on a hidden or read-only field,
    // which no client can reach and which is what a hook is for. Hooks get a copy of the stored state, so they cannot
    // change what the write compares with. The entry is serialised once before the hooks and once after each kind that
    // ran: a preparation of a prepared entry changes nothing, so it is skipped where no hook ran. What comes back with
    // the entry is EntryJson.Fields of what is written, which no one else holds. baseline is that of working, when the
    // caller has it.
    private async Task<(ContentDocument Working, JsonObject Fields)> RunBeforeHooksAsync(WriteScope write, HookKind before, ContentDocument working, SaveContext save, CancellationToken cancellationToken, JsonObject? baseline = null)
    {
        var sent = baseline ?? EntryJson.Fields(write.Type, working);

        await hooks.RunAsync(HookKind.BeforeValidate, write.Type, write.Operation, working, CopyOf(save.Stored), cancellationToken);
        (working, var validated) = AfterHook(write, working, sent, save);
        await ValidateAsync(write, working, validated, sent, save, cancellationToken);

        var fields = validated;
        if (await hooks.RunAsync(before, write.Type, write.Operation, working, CopyOf(save.Stored), beforeFirst: null, cancellationToken))
        {
            (working, fields) = AfterHook(write, working, validated, save);
            if (!JsonNode.DeepEquals(validated, fields))
            {
                await ValidateAsync(write, working, fields, sent, save, cancellationToken);
            }
        }

        AssignBlockIds(write, working, fields);
        return (working, fields);
    }

    // What is written now is final, so a block that has no id yet gets one here, before a status is decided on it. A save
    // and a publish both end their hooks with it, so a block a hook added is stored with an id (ADR 0002).
    // fields is EntryJson.Fields of working, kept in step with it.
    private void AssignBlockIds(WriteScope write, ContentDocument working, JsonObject fields)
    {
        foreach (var name in composer.AssignBlockIds(write.Type, working))
        {
            fields[name] = EntryJson.ToNode(working.GetValueOrDefault(name));
        }
    }

    private static ContentDocument? CopyOf(ContentDocument? stored) => stored is null ? null : ContentCopy.Of(stored);

    private (ContentDocument Working, JsonObject Fields) AfterHook(WriteScope write, ContentDocument working, JsonObject baseline, SaveContext save)
    {
        var after = Prepare(write, working, save.Document, save.Stored, save.ComingBack);
        var fields = EntryJson.Fields(write.Type, after);
        write.Access.RejectHookChanges(write.Type.Fields.Select(field => field.Name).Where(name => !JsonNode.DeepEquals(baseline[name], fields[name])), write.Type, save.Writable);
        return (after, fields);
    }

    // now is EntryJson.Fields of working; sent is that of the entry before the hooks.
    private async Task ValidateAsync(WriteScope write, ContentDocument working, JsonObject now, JsonObject sent, SaveContext save, CancellationToken cancellationToken)
    {
        var id = save.Document.DocumentId;
        var entry = write.Type.ClrType is { } clrType ? mapper.ToEntry(clrType, working) : null;
        var values = mapper.ValidationValues(write.Type, working);
        var checkedUnique = false;
        var result = await validation.ValidateAsync(
            write.Type,
            values,
            entry,
            write.Operation,
            ValidationMode.Draft,
            cancellationToken,
            async (context, token) =>
            {
                checkedUnique = true;
                await store.CheckUniqueAsync(write.Type, working, id, write.Site, write.Locale, context, token);
                await resolvers.CheckAddedAsync(store, write.Type, working, save.Stored, context, token, ProvidedTargets);
            });

        var errors = await ReportableAsync(write, Changed(write.Type, result.Errors, now, working, save.Stored), now, sent, save, cancellationToken);

        // The pipeline skips uniqueness after an error, and a dropped error is no reason to.
        if (errors.Count == 0 && !checkedUnique)
        {
            var context = new ValidationContext(write.Type, values, write.Operation, ValidationMode.Draft, entry);
            await store.CheckUniqueAsync(write.Type, working, id, write.Site, write.Locale, context, cancellationToken);
            await resolvers.CheckAddedAsync(store, write.Type, working, save.Stored, context, cancellationToken, ProvidedTargets);
            errors = await ReportableAsync(write, context.Errors, now, sent, save, cancellationToken);
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
    }

    // A block list holds its list of blocks to what the save changes, as EntryCanonicalizer does (#3608). The refusal of a
    // block's type is on the block itself; that of a select option, whose value is a string, is checked on every save.
    private static List<ValidationError> Changed(SchemaType type, IReadOnlyList<ValidationError> errors, JsonObject now, ContentDocument working, ContentDocument? stored) =>
        [.. errors.Where(error => error.Code != ValidationErrorCodes.NotAnAllowedOption
            || EntryErrors.ValueAt(now, error.Path) is not JsonObject
            || stored is null
            || type.FindField(error.Path[..(error.Path.IndexOfAny(['.', '[']) is var end and >= 0 ? end : error.Path.Length)]) is not { FieldType: FieldTypeNames.Blocks or FieldTypeNames.Component } field
            || !stored.TryGetValue(field.Name, out var was)
            || !EntryJson.Same(working.GetValueOrDefault(field.Name), was))];

    private async Task<List<ValidationError>> ReportableAsync(WriteScope write, IReadOnlyList<ValidationError> errors, JsonObject now, JsonObject sent, SaveContext save, CancellationToken cancellationToken)
    {
        var (reportable, toCompare, produced) = new EntryErrors(schema, write.Type, write.Permissions, write.Target).Sort(errors, now, sent, save.FromClient);
        if (!produced && toCompare.Count > 0)
        {
            var before = save.Stored is { } stored ? await ValidateStoredAsync(write, stored, save.Document.DocumentId, cancellationToken) : [];
            produced = toCompare.Any(error => !before.Any(old => old.Path == error.Path && old.Code == error.Code));
        }

        if (produced)
        {
            reportable.Add(EntryErrors.ProducedValue);
        }

        return reportable;
    }

    private async Task<List<ValidationError>> ValidateStoredAsync(WriteScope write, ContentDocument stored, Guid id, CancellationToken cancellationToken)
    {
        var entry = write.Type.ClrType is { } clrType ? mapper.ToEntry(clrType, stored) : null;
        var values = mapper.ValidationValues(write.Type, stored);
        var result = await validation.ValidateAsync(write.Type, values, entry, write.Operation, ValidationMode.Draft, cancellationToken);
        var unique = new ValidationContext(write.Type, values, write.Operation, ValidationMode.Draft, entry);
        await store.CheckUniqueAsync(write.Type, stored, id, write.Site, write.Locale, unique, cancellationToken);
        return [.. result.Errors, .. unique.Errors];
    }

    // One entry is one document: it goes to the trash and comes back in every locale, so the principal must hold the
    // operation on all of them. No row that it may reach reads as no entry, which keeps a client from probing.
    private async Task<(List<Document> Documents, Document Row, ContentDocument Stored)> ReachAllLocalesAsync(WriteScope write, ContentOperation operation, Guid id, bool trashed, CancellationToken cancellationToken)
    {
        var documents = await store.DocumentsAsync(write.Type, id, write.Site, trashed, cancellationToken);
        var reached = 0;
        foreach (var document in documents)
        {
            var target = new AccessTarget(write.Site, write.Type.Localized ? document.Locale : write.Locale, Found: !trashed);
            if (await evaluator.CanAccessEntryAsync(write.Operation, write.Type, operation, id, target, QueryStatus.Draft, cancellationToken))
            {
                reached++;
            }
        }

        if (reached == 0)
        {
            throw new EntryNotFoundException(write.Type.Name, id);
        }

        if (reached < documents.Count)
        {
            throw new ContentAccessDeniedException(write.Type.Name, CorePermissions.OperationName(operation));
        }

        var row = documents.Find(document => document.Locale == write.DocumentLocale) ?? documents[0];
        return (documents, row, await store.ReadAsync(write.Type, row, ContentState.Draft, cancellationToken));
    }

    private static List<string> LocalesOf(List<Document> documents) => [.. documents.Select(document => document.Locale).Order(StringComparer.Ordinal)];

    private static string AddedMessage(Document document) => string.Create(CultureInfo.InvariantCulture, $"Added the locale {document.Locale}.");

    // The locale added moved the version of this row since the trash read it, so the stored one is that of the holds.
    // The row is the write's locale, or another when the entry has none in it, and the 412 shows that row (#3608).
    private async Task<Exception> TrashConflictAsync(WriteScope write, Guid id, Document row, List<Document> held) =>
        new VersionConflictException(
            row.DraftVersion,
            held.Find(item => item.Id == row.Id)?.DraftVersion ?? row.DraftVersion,
            await ReadDraftOrNullAsync(write, id, row.Locale, LocaleFallback.None, CancellationToken.None));

    // A row of the entry that appeared between the read of its rows and their holds (HoldEveryRowAsync). Conflict is what a
    // client is answered where the write cannot run again. A job and an import have none: the job's attempt fails, which its
    // runner tries again, and the import reports the item as an error.
    private sealed class EntryRowsAddedException(Exception? conflict) : Exception("A locale was added to the entry while it was written; run it again.")
    {
        public Exception? Conflict { get; } = conflict;
    }

    private async Task<VersionConflictException> ConflictAsync(WriteScope write, Guid id, int expected, int current, CancellationToken cancellationToken) =>
        new(expected, current, await ReadDraftOrNullAsync(write, id, write.Locale, LocaleFallback.None, cancellationToken));

    // A principal may hold a write without the read. It still gets the id and the version, which it needs for its next
    // write. A write in a transaction of its own has committed by now, so neither a cancelled caller nor a deadlock the read
    // loses to another writer turns it into a failure: the read runs again (#2959). In the caller's transaction the deadlock
    // has ended that transaction, which is the caller's to handle.
    // known is the references the write has just written, and the relation targets it has found readable.
    private async Task<ContentDocument> RespondAsync(WriteScope write, Document row, KnownEntry? known = null)
    {
        for (var deadlocks = 0; ; )
        {
            try
            {
                return await ReadDraftOrNullAsync(write, row.DocumentId, write.Locale, LocaleFallback.None, CancellationToken.None, known)
                    ?? new ContentDocument { ["id"] = row.DocumentId, ["version"] = row.DraftVersion };
            }
            catch (Exception exception) when (deadlocks < DeadlockReruns && context.Database.CurrentTransaction is null && provider.IsDeadlock(exception))
            {
                await PauseAfterDeadlockAsync(++deadlocks, CancellationToken.None);
            }
        }
    }

    private async Task<ContentDocument?> ReadDraftOrNullAsync(WriteScope write, Guid id, string locale, LocaleFallback fallbacks, CancellationToken cancellationToken, KnownEntry? known = null)
    {
        var asked = string.IsNullOrEmpty(locale) ? write.Locale : locale;
        try
        {
            return await ReadEntryAsync(write.Type.Name, id, new GetOptions { Status = QueryStatus.Draft, Locale = asked, Fallback = fallbacks }, everySystemField: false, asked == write.Locale ? write.Locale : null, cancellationToken, known);
        }
        catch (ValidationException exception) when (exception.Errors.All(error => error.Path is "type" or "status" or "locale"))
        {
            return null;
        }
    }

    // What the steps of one save share.
    // ComingBack is the published state or the version that a discard or a restore takes values from.
    private sealed record SaveContext(ContentDocument? Stored, JsonObject FromClient, WritableFields Writable, Document Document, ContentDocument? ComingBack = null);

    private sealed record WriteScope(OperationContext Operation, SchemaType Type, SiteId Site, string Locale, AccessTarget Target, EffectivePermissions Permissions, FieldAccess Access)
    {
        public string DocumentLocale => Type.Localized ? Locale : "";

        public Guid? DocumentSite => Type.Scope == ContentScope.Global ? null : Site.Value;
    }
}
