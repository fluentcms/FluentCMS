using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Agents;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Mcp;

internal static class McpTools
{
    public static void Add(IPluginServiceBuilder plugin)
    {
        plugin.Services.AddSingleton<McpNamedTypes>();
        plugin.Services.AddSingleton<McpDownloads>();
        plugin.AddMcpTools<McpContentTools>().AddMcpTools<McpMediaTools>();
    }
}

// The types that the log has named, those over the cap and those that ExposedTypes names in vain, so that each is named once
// and not on every tool list.
internal sealed class McpNamedTypes
{
    private readonly ConcurrentDictionary<string, bool> _overCap = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _unknown = new(StringComparer.Ordinal);

    public bool OverCap(string type) => _overCap.TryAdd(type, true);

    public bool Unknown(string type) => _unknown.TryAdd(type, true);

    // One that is gone again is news.
    public void Known(string type) => _unknown.TryRemove(type, out _);
}

// The content tools of spec 5.4. Each exposed type the caller may read gets {type}_list, _get, _search, _create_draft,
// _update_draft, _discard_draft and _delete, a singleton _get, _update_draft and _discard_draft, and the shared tools
// publish, unpublish, schedule, query and bulk take a type. The list holds a tool only when core says a grant of the caller
// gives its permission, and a write tool only the fields the caller may write. A call goes to the content service as the
// caller, whatever the list held, so a tool called by name without its permission is refused there; the plugin asks no
// permission and reads no table itself.
internal sealed class McpContentTools(
    IContentService content,
    IEffectiveAccess access,
    IContentSurface surface,
    IFieldTypeRegistry fieldTypes,
    IOptions<McpOptions> options,
    McpDryRuns dryRuns,
    McpNamedTypes named,
    SchemaModel schema,
    ILogger<McpContentTools> logger) : IMcpToolProvider
{
    public const string Publish = "publish";
    public const string Unpublish = "unpublish";
    public const string Schedule = "schedule";
    public const string Query = "query";
    public const string Bulk = "bulk";

    public const string List = "list";
    public const string Get = "get";
    public const string Search = "search";
    public const string CreateDraft = "create_draft";
    public const string UpdateDraft = "update_draft";
    public const string DiscardDraft = "discard_draft";
    public const string Delete = "delete";

    private const string CutSearch =
        "An answer whose search q reached the most matches the search index gives has searchTruncated true: entries may be missing from it and from its total, and a narrower search may bring the matches under the limit.";

    private static readonly string[] Verbs = [List, Get, Search, CreateDraft, UpdateDraft, DiscardDraft, Delete];

    private static readonly McpToolAnnotations Reads = new() { ReadOnly = true, Idempotent = true };
    private static readonly McpToolAnnotations Adds = new() { Destructive = false };
    private static readonly McpToolAnnotations Changes = new();

    public static string Name(string type, string verb) => $"{type}_{verb}";

    public async ValueTask<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(McpListRequest request, CancellationToken cancellationToken = default)
    {
        var described = await access.ContentAsync(cancellationToken);
        var exposed = Exposed(described).ToList();
        var max = options.Value.MaxExposedTypes;
        foreach (var type in exposed.Skip(max).Where(type => named.OverCap(type.Name)))
        {
            McpLog.TypeOverCap(logger, type.Name, max);
        }

        // Read from the schema itself, since what is described leaves out the types the caller may not read.
        foreach (var type in options.Value.ExposedTypes)
        {
            if (schema.FindContentType(type) is not null)
            {
                named.Known(type);
            }
            else if (named.Unknown(type))
            {
                McpLog.ExposedTypeUnknown(logger, type);
            }
        }

        List<McpToolDescriptor> tools = [];
        var schemas = new McpToolSchemas(described.Schema, fieldTypes, surface.DefaultPageSize, surface.MaxPageSize);
        foreach (var type in exposed.Take(max))
        {
            AddTypeTools(tools, schemas, type, described.Types[type.Name], described.Search);
        }

        AddSharedTools(tools, schemas, exposed, described, options.Value.MaxBulkItems);
        return tools;
    }

    public async ValueTask<McpToolResult?> CallToolAsync(McpToolCall request, CancellationToken cancellationToken = default)
    {
        var arguments = request.Arguments;
        switch (request.Name)
        {
            case Publish:
                return await PublishAsync(arguments, cancellationToken);
            case Unpublish:
                return await UnpublishAsync(request, cancellationToken);
            case Schedule:
                return await ScheduleAsync(request, cancellationToken);
            case Query:
                return await QueryAsync(arguments, cancellationToken);
            case Bulk:
                return await BulkAsync(request, cancellationToken);
        }

        if (Split(request.Name) is not var (typeName, verb))
        {
            return null;
        }

        // A type the caller may not read has no tools, as a type that does not exist has none, and neither has a type over
        // the cap, which is reached through query.
        var described = await access.ContentAsync(cancellationToken);
        if (Own(described).FirstOrDefault(own => own.Name == typeName) is not { } type)
        {
            return null;
        }

        var drafts = described.Types[type.Name].Drafts;
        if (type.Kind == SchemaTypeKind.Singleton)
        {
            return verb switch
            {
                Get => await GetSingletonAsync(type, arguments, drafts, cancellationToken),
                UpdateDraft => await UpdateSingletonAsync(type, arguments, cancellationToken),
                DiscardDraft => await DiscardSingletonAsync(type, arguments, cancellationToken),
                _ => null,
            };
        }

        return verb switch
        {
            List => await ListAsync(type, arguments, McpQueryArguments.List, drafts, cancellationToken),
            Get => await GetAsync(type.Name, arguments, drafts, cancellationToken),
            Search => await SearchAsync(type, arguments, drafts, cancellationToken),
            CreateDraft => await CreateAsync(type.Name, arguments, cancellationToken),
            UpdateDraft => await UpdateAsync(type.Name, arguments, cancellationToken),
            DiscardDraft => await DiscardAsync(type.Name, McpArguments.Id(arguments), arguments, ["id", "expectedVersion", "locale"], cancellationToken),
            Delete => await dryRuns.DeleteAsync(request, type, Reach(described), cancellationToken),
            _ => null,
        };
    }

    private static void AddTypeTools(List<McpToolDescriptor> tools, McpToolSchemas schemas, SchemaType type, ContentTypeAccess may, bool search)
    {
        var name = type.Name;
        var named = Named(type);
        var fields = McpToolSchemas.FieldList(type);
        if (type.Kind == SchemaTypeKind.Singleton)
        {
            tools.Add(Tool(name, Get, $"Reads the {named} singleton, which has one entry. Fields: {fields}.", McpToolSchemas.Get(type, may.Drafts), Reads, $"Get {name}"));
            if (may.Update)
            {
                tools.Add(Tool(
                    name,
                    UpdateDraft,
                    $"Changes fields of the draft of the {name} singleton, or creates its entry when it has none. The fields sent replace their values and the others stay. Nothing is published.",
                    schemas.Update(type, may.UpdatableFields),
                    Changes,
                    $"Update {name} draft"));
                tools.Add(Tool(name, DiscardDraft, $"Discards the draft changes of the {name} singleton and goes back to what is published.", McpToolSchemas.Discard(type), Changes, $"Discard {name} draft"));
            }

            return;
        }

        tools.Add(Tool(
            name,
            List,
            $"Lists the entries of the content type {named}{(may.Drafts ? " as drafts, or as published" : " that are published")}, with filters, sorting and paging. {LongAnswers(name)} Fields: {fields}.{TitleOf(type)}",
            schemas.List(type, may.Drafts, search: false),
            Reads,
            $"List {name}"));
        tools.Add(Tool(name, Get, $"Reads one {named} entry by its id.", McpToolSchemas.Get(type, may.Drafts), Reads, $"Get {name}"));
        if (search)
        {
            tools.Add(Tool(name, Search, $"Searches the {name} entries by text, with the filters, sorting and paging of {Name(name, List)}. {CutSearch}", schemas.List(type, may.Drafts, search: true), Reads, $"Search {name}"));
        }

        if (may.Create)
        {
            tools.Add(Tool(
                name,
                CreateDraft,
                $"Creates a {name} entry as a draft, in the locale of the connection. Nothing is published.",
                schemas.Create(type, may.CreatableFields),
                Adds,
                $"Create {name} draft"));
        }

        if (may.Update)
        {
            tools.Add(Tool(
                name,
                UpdateDraft,
                $"Changes fields of the draft of a {name} entry, in the locale of the connection. The fields sent replace their values and the others stay. Nothing is published.",
                schemas.Update(type, may.UpdatableFields),
                Changes,
                $"Update {name} draft"));
            tools.Add(Tool(name, DiscardDraft, $"Discards the draft changes of a {name} entry and goes back to what is published.", McpToolSchemas.Discard(type), Changes, $"Discard {name} draft"));
        }

        if (may.Delete)
        {
            tools.Add(Tool(
                name,
                Delete,
                $"Moves a {name} entry to the trash, in every locale. A confirmation is needed: a call answers the plan first, which is the entry and the references that would break, with a confirmationToken, and deletes nothing. The same call with dryRun false and that token, within five minutes, deletes the entry.",
                McpToolSchemas.Delete(type),
                Changes,
                $"Delete {name}"));
        }
    }

    // A shared tool is listed when the caller holds its permission for some exposed type, and names those types.
    private static void AddSharedTools(List<McpToolDescriptor> tools, McpToolSchemas schemas, List<SchemaType> exposed, ContentAccess described, int maxBulkItems)
    {
        List<string> Types(Func<ContentTypeAccess, bool> may) => [.. exposed.Where(type => may(described.Types[type.Name])).Select(type => type.Name)];

        var publishable = Types(may => may.Publish);
        if (publishable.Count > 0)
        {
            tools.Add(new McpToolDescriptor(Publish, "Publishes the draft of an entry. The answer holds the entry and the warnings, such as a reference to an entry that is not published.", McpToolSchemas.Publish(publishable))
            {
                Title = "Publish",
                Annotations = Changes,
            });
        }

        var unpublishable = Types(may => may.Unpublish);
        if (unpublishable.Count > 0)
        {
            tools.Add(new McpToolDescriptor(
                Unpublish,
                "Takes an entry out of what is published. Its draft stays. A confirmation is needed: a call answers the plan first, which is the entry and the published references that would break, with a confirmationToken, and changes nothing. The same call with dryRun false and that token, within five minutes, unpublishes the entry.",
                McpToolSchemas.Unpublish(unpublishable))
            {
                Title = "Unpublish",
                Annotations = Changes,
            });
        }

        if (publishable.Count > 0 || unpublishable.Count > 0)
        {
            List<string> actions = [.. new[] { Publish, Unpublish }.Where(action => (action == Publish ? publishable : unpublishable).Count > 0)];
            tools.Add(new McpToolDescriptor(
                Schedule,
                unpublishable.Count > 0
                    ? "Schedules a publish or an unpublish of an entry for a later time. A publish publishes the draft as it is when scheduled, and is scheduled at once. An unpublish needs a confirmation, as the unpublish tool does: a call answers the plan first, which is the entry and the published references that would break, with a confirmationToken, and schedules nothing. The same call with dryRun false and that token, within five minutes, schedules it."
                    : "Schedules a publish of an entry for a later time. It publishes the draft as it is when scheduled.",
                McpToolSchemas.Schedule([.. publishable.Union(unpublishable, StringComparer.Ordinal)], actions))
            {
                Title = "Schedule",
                Annotations = Changes,
            });
        }

        if (exposed.Count > 0)
        {
            tools.Add(new McpToolDescriptor(
                Query,
                $"Lists the entries of any content type the caller may read, with the filters, sorting and paging of the REST APIs. It reaches the types that have no tools of their own. An answer that would be too long ends early with truncated true and the nextCursor to go on from.{(described.Search ? " " + CutSearch : "")}",
                schemas.Query([.. exposed.Select(type => type.Name)], described.Search))
            {
                Title = "Query",
                Annotations = Reads,
            });
        }

        // Listed for a caller that holds the permission of one of its actions at least, with those actions.
        List<string> bulkActions = [];
        HashSet<string> bulkTypes = new(StringComparer.Ordinal);
        foreach (var (action, types) in (ReadOnlySpan<(string, List<string>)>)[(Publish, publishable), (Unpublish, unpublishable), (McpDryRuns.Delete, Types(may => may.Delete))])
        {
            if (types.Count > 0)
            {
                bulkActions.Add(action);
                bulkTypes.UnionWith(types);
            }
        }

        if (bulkActions.Count > 0)
        {
            tools.Add(new McpToolDescriptor(
                Bulk,
                $"Publishes, unpublishes or deletes several entries of a content type at once, named by ids or by a filter, up to a limit of {maxBulkItems} at most. A confirmation is needed: a call answers the plan first, which is the entries it would touch and the references that would break, with a confirmationToken, and changes nothing. The same call with dryRun false and that token, within five minutes, runs it and answers what became of each entry.",
                McpToolSchemas.Bulk([.. exposed.Select(type => type.Name).Where(bulkTypes.Contains)], bulkActions, maxBulkItems))
            {
                Title = "Bulk",
                Annotations = Changes,
            });
        }
    }

    // The type by its name, and by its display name when the schema gives one: article ("Blog post").
    private static string Named(SchemaType type) => type.DisplayName is { } displayName ? $"{type.Name} (\"{displayName}\")" : type.Name;

    private static string TitleOf(SchemaType type) => type.TitleField is { } field ? $" An entry is named by its {field} field." : "";

    private static string LongAnswers(string type) =>
        $"An answer that would be too long ends early with truncated true and the nextCursor to go on from, and a long text is shortened, which {Name(type, Get)} reads whole.";

    private static McpToolDescriptor Tool(string type, string verb, string description, JsonElement inputSchema, McpToolAnnotations annotations, string title) =>
        new(Name(type, verb), description, inputSchema) { Title = title, ContentType = type, Annotations = annotations };

    private Task<McpToolResult> ListAsync(SchemaType type, JsonElement arguments, string[] names, bool drafts, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, names);
        var query = surface.ParseQuery(McpQueryArguments.Parameters(arguments, names));
        return PageAsync(type.Name, WithStatus(query, drafts), Name(type.Name, Get), cancellationToken);
    }

    // A list an agent can take in (spec 5.4, "Safety"). A long text is shortened where a tool reads it whole. A list over
    // the size limit ends at an entry: the cursor of that entry is the engine's to make, so the page is read again at the
    // size that fits, by its offset or its cursor, and answered with the cursor of the rest.
    private async Task<McpToolResult> PageAsync(string type, ContentQuery query, string? whole, CancellationToken cancellationToken)
    {
        var limits = options.Value;
        var page = await content.QueryAsync(type, query, cancellationToken);
        int? offset = query.Cursor is null ? ((query.Page?.Number ?? 1) - 1) * page.PageSize : null;
        var total = page.Total;
        var cut = false;
        while (true)
        {
            var list = surface.ToJson(page);
            if (whole is not null)
            {
                McpListResults.Shorten(list, limits.MaxListTextLength, whole);
            }

            var fit = McpListResults.Fit(list, limits.MaxResultBytes);
            if (fit >= page.Items.Count)
            {
                if (cut && total is { } counted)
                {
                    list["total"] = counted;
                }

                if (cut && page.NextCursor is not null)
                {
                    list[McpListResults.Truncated] = true;
                }

                return McpArguments.Result(list);
            }

            cut = true;
            page = await content.QueryAsync(type, query with { Page = new PageRequest { Offset = offset, Size = fit, WithTotal = false } }, cancellationToken);
        }
    }

    private Task<McpToolResult> SearchAsync(SchemaType type, JsonElement arguments, bool drafts, CancellationToken cancellationToken)
    {
        McpArguments.RequiredText(arguments, McpQueryArguments.Search);
        return ListAsync(type, arguments, [McpQueryArguments.Search, .. McpQueryArguments.List], drafts, cancellationToken);
    }

    private async Task<McpToolResult> GetAsync(string type, JsonElement arguments, bool drafts, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, ["id", .. McpQueryArguments.Single]);
        var id = McpArguments.Id(arguments);
        var query = WithStatus(surface.ParseQuery(McpQueryArguments.Parameters(arguments, McpQueryArguments.Single)), drafts);
        var entry = await content.GetAsync(type, id, OptionsOf(query), cancellationToken) ?? throw new EntryNotFoundException(type, id);
        return McpArguments.Result(surface.ToJson(entry));
    }

    private async Task<McpToolResult> CreateAsync(string type, JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, "fields");
        var fields = McpArguments.Object(arguments, "fields") ?? throw McpArguments.Required("fields");
        return McpArguments.Result(surface.ToJson(await content.CreateAsync(type, McpArguments.Document(fields), cancellationToken)));
    }

    // A merge patch: a tool that replaced the draft would clear every field the caller left out.
    private async Task<McpToolResult> UpdateAsync(string type, JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, "id", "expectedVersion", "fields");
        var id = McpArguments.Id(arguments);
        var expected = McpArguments.Integer(arguments, "expectedVersion") ?? throw McpArguments.Required("expectedVersion");
        var fields = McpArguments.Object(arguments, "fields") ?? throw McpArguments.Required("fields");
        return McpArguments.Result(surface.ToJson(await content.PatchAsync(type, id, McpArguments.Document(fields), expected, cancellationToken)));
    }

    private async Task<McpToolResult> DiscardAsync(string type, Guid id, JsonElement arguments, string[] names, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, names);
        var options = new LocaleWriteOptions { Locale = McpArguments.Text(arguments, "locale"), ExpectedVersion = McpArguments.Integer(arguments, "expectedVersion") };
        return McpArguments.Result(surface.ToJson(await content.DiscardDraftAsync(type, id, options, cancellationToken)));
    }

    private async Task<McpToolResult> GetSingletonAsync(SchemaType type, JsonElement arguments, bool drafts, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, McpQueryArguments.Single);
        var query = WithStatus(surface.ParseQuery(McpQueryArguments.Parameters(arguments, McpQueryArguments.Single)), drafts);
        var entries = await content.QueryAsync(type.Name, query with { Page = new PageRequest { Size = 1, WithTotal = false } }, cancellationToken);
        return entries.Items.Count > 0
            ? McpArguments.Result(surface.ToJson(entries.Items[0]))
            : McpToolResult.Error(McpErrorCodes.SingletonEmpty, $"The {type.Name} singleton has no entry{(query.Status == QueryStatus.Published ? " that is published" : "")}.");
    }

    private async Task<McpToolResult> UpdateSingletonAsync(SchemaType type, JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, "expectedVersion", "fields");
        var expected = McpArguments.Integer(arguments, "expectedVersion") ?? throw McpArguments.Required("expectedVersion");
        var fields = McpArguments.Document(McpArguments.Object(arguments, "fields") ?? throw McpArguments.Required("fields"));
        if (await SingletonIdAsync(type, cancellationToken) is { } id)
        {
            return McpArguments.Result(surface.ToJson(await content.PatchAsync(type.Name, id, fields, expected, cancellationToken)));
        }

        return expected == 0
            ? McpArguments.Result(surface.ToJson(await content.CreateAsync(type.Name, fields, cancellationToken)))
            : McpToolResult.Error(McpErrorCodes.SingletonEmpty, $"The {type.Name} singleton has no entry; send expectedVersion 0 to create it.");
    }

    private async Task<McpToolResult> DiscardSingletonAsync(SchemaType type, JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, "expectedVersion", "locale");
        return await SingletonIdAsync(type, cancellationToken) is { } id
            ? await DiscardAsync(type.Name, id, arguments, ["expectedVersion", "locale"], cancellationToken)
            : McpToolResult.Error(McpErrorCodes.SingletonEmpty, $"The {type.Name} singleton has no entry.");
    }

    // The id of the singleton's entry as the caller reads its draft, which a write needs.
    private async Task<Guid?> SingletonIdAsync(SchemaType type, CancellationToken cancellationToken)
    {
        var query = new ContentQuery { Status = QueryStatus.Draft, Select = ["id"], Page = new PageRequest { Size = 1, WithTotal = false } };
        var entries = await content.QueryAsync(type.Name, query, cancellationToken);
        return entries.Items.Count > 0 ? entries.Items[0].Get<Guid>("id") : null;
    }

    private async Task<McpToolResult> PublishAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, "type", "id", "expectedVersion", "locale");
        if (await AvailableAsync(arguments, cancellationToken) is not { } type)
        {
            return NotAvailable(arguments);
        }

        var options = new LocaleWriteOptions { Locale = McpArguments.Text(arguments, "locale"), ExpectedVersion = McpArguments.Integer(arguments, "expectedVersion") };
        return McpArguments.Result(surface.ToJson(await content.PublishAsync(type.Name, McpArguments.Id(arguments), options, cancellationToken)));
    }

    private async Task<McpToolResult> UnpublishAsync(McpToolCall request, CancellationToken cancellationToken)
    {
        McpArguments.Only(request.Arguments, "type", "id", "locale", McpConfirmations.DryRun, McpConfirmations.Token);
        var described = await access.ContentAsync(cancellationToken);
        return Available(described, request.Arguments) is { } type
            ? await dryRuns.UnpublishAsync(request, type, Reach(described), schedule: null, cancellationToken)
            : NotAvailable(request.Arguments);
    }

    private async Task<McpToolResult> ScheduleAsync(McpToolCall request, CancellationToken cancellationToken)
    {
        var arguments = request.Arguments;
        McpArguments.Only(arguments, "type", "id", "action", "at", "timeZone", "locale", McpConfirmations.DryRun, McpConfirmations.Token);
        var described = await access.ContentAsync(cancellationToken);
        if (Available(described, arguments) is not { } type)
        {
            return NotAvailable(arguments);
        }

        // The body of the Management API's schedule route is the three keys, read by the code that reads it there.
        JsonObject body = [];
        foreach (var name in (ReadOnlySpan<string>)["action", "at", "timeZone"])
        {
            if (arguments.TryGetProperty(name, out var value))
            {
                body[name] = JsonNode.Parse(value.GetRawText());
            }
        }

        var id = McpArguments.Id(arguments);
        var schedule = surface.ParseSchedule(McpArguments.Element(body));

        // An unpublish set a moment ahead takes live content down as unpublish does, so it is planned and confirmed as one.
        if (schedule.Action == ScheduleAction.Unpublish)
        {
            return await dryRuns.UnpublishAsync(request, type, Reach(described), schedule, cancellationToken);
        }

        foreach (var name in (ReadOnlySpan<string>)[McpConfirmations.DryRun, McpConfirmations.Token])
        {
            if (arguments.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                throw McpArguments.Invalid(name, $"'{name}' goes with an unpublish; a publish is scheduled at once.");
            }
        }

        var options = new LocaleOptions { Locale = McpArguments.Text(arguments, "locale") };
        return McpArguments.Result(surface.ToJson(await content.ScheduleAsync(type.Name, id, schedule, options, cancellationToken)));
    }

    private async Task<McpToolResult> QueryAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        McpArguments.Only(arguments, ["type", McpQueryArguments.Search, .. McpQueryArguments.List]);
        var described = await access.ContentAsync(cancellationToken);
        if (Available(described, arguments) is not { } type)
        {
            return NotAvailable(arguments);
        }

        string[] names = [McpQueryArguments.Search, .. McpQueryArguments.List];
        var query = surface.ParseQuery(McpQueryArguments.Parameters(arguments, names));

        // A type over the cap has no {type}_get to read a text whole, so its texts stay as they are.
        var own = Own(described).Any(exposed => exposed.Name == type.Name);
        return await PageAsync(type.Name, WithStatus(query, described.Types[type.Name].Drafts), own ? Name(type.Name, Get) : null, cancellationToken);
    }

    private async Task<McpToolResult> BulkAsync(McpToolCall request, CancellationToken cancellationToken)
    {
        McpArguments.Only(request.Arguments, McpDryRuns.BulkArguments);
        var described = await access.ContentAsync(cancellationToken);
        return Available(described, request.Arguments) is { } type
            ? await dryRuns.BulkAsync(request, type, Reach(described), cancellationToken)
            : NotAvailable(request.Arguments);
    }

    private McpReach Reach(ContentAccess described) => new(described, [.. Exposed(described)], Own(described).Select(type => type.Name).ToHashSet(StringComparer.Ordinal));

    private IEnumerable<SchemaType> Exposed(ContentAccess described) => described.Schema.ContentTypes.Where(type => IsExposed(type.Name));

    // The exposed types that get tools of their own, the first MaxExposedTypes in the order of the schema.
    private IEnumerable<SchemaType> Own(ContentAccess described) => Exposed(described).Take(options.Value.MaxExposedTypes);

    // The type a shared tool names, when it is exposed and the caller may read it. One that is not is answered alike
    // whether it exists or not.
    private async Task<SchemaType?> AvailableAsync(JsonElement arguments, CancellationToken cancellationToken) =>
        Available(await access.ContentAsync(cancellationToken), arguments);

    private SchemaType? Available(ContentAccess described, JsonElement arguments)
    {
        var name = McpArguments.RequiredText(arguments, "type");
        return IsExposed(name) ? described.Schema.FindContentType(name) : null;
    }

    private static McpToolResult NotAvailable(JsonElement arguments) =>
        McpToolResult.Error(McpErrorCodes.TypeNotAvailable, $"No content type '{McpArguments.Text(arguments, "type")}' is available to the caller.");

    private bool IsExposed(string type) =>
        options.Value.ExposedTypes is not { Count: > 0 } named || named.Contains(type, StringComparer.Ordinal);

    // The draft is read by default, as the Management API reads it, by a caller that may read drafts.
    private static ContentQuery WithStatus(ContentQuery query, bool drafts) =>
        query with { Status = query.Status ?? (drafts ? QueryStatus.Draft : QueryStatus.Published) };

    private static GetOptions OptionsOf(ContentQuery query) => new()
    {
        Status = query.Status ?? QueryStatus.Published,
        Locale = query.Locale,
        Fallback = query.Fallback,
        Select = query.Select,
        Populate = query.Populate,
        PopulateDepth = query.PopulateDepth,
        RichTextFormat = query.RichTextFormat,
    };

    // "article_create_draft" as ("article", "create_draft"). No verb ends with another, so at most one fits.
    private static (string Type, string Verb)? Split(string name)
    {
        foreach (var verb in Verbs)
        {
            if (name.Length > verb.Length + 1 && name.EndsWith(verb, StringComparison.Ordinal) && name[^(verb.Length + 1)] == '_')
            {
                return (name[..^(verb.Length + 1)], verb);
            }
        }

        return null;
    }
}
