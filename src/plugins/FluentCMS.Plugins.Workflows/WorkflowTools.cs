using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentCMS.Agents;
using FluentCMS.Authorization;
using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// The tools an agent has through the MCP server: where an entry is, and the transitions that allow agents. Both go to
// IWorkflowService as the caller, which decides every one of them; a list shows what a grant of the caller gives. A host
// without the MCP plugin registers this provider and never asks it.
internal sealed class WorkflowTools(IWorkflowService workflows, WorkflowDefinitions definitions, IEffectiveAccess access, EntryLocales locales, WorkflowAttachments attachments, IOperationContextAccessor operations) : IMcpToolProvider
{
    public const string State = "workflow_state";
    public const string Transition = "workflow_transition";

    // An agent reads what happened last; the Management API has the longer history.
    public const int HistoryLimit = 20;

    // How core refuses a type that the caller may not read in the locale of the read.
    private const string UnreadableType = "FCMS2202";

    private static readonly string[] StateArguments = ["type", "id", "locale"];
    private static readonly string[] TransitionArguments = ["type", "id", "transition", "expectedVersion", "comment", "locale"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public async ValueTask<IReadOnlyList<McpToolDescriptor>> ListToolsAsync(McpListRequest request, CancellationToken cancellationToken = default)
    {
        var known = await workflows.ListAsync(cancellationToken);
        if (known.Count == 0)
        {
            return [];
        }

        List<McpToolDescriptor> tools =
        [
            new(
                State,
                $"Reads where the draft of an entry is in its review workflow: the stage, the version of the draft, the transitions you may take now, who it is assigned to, whether it may be published, and the newest {HistoryLimit} moves with their comments. Each locale has a stage of its own, and a change of the draft sends it back.",
                Schema(Entry(known.SelectMany(workflow => workflow.Types)), "type", "id"))
            {
                Title = "Workflow state",
                Annotations = new McpToolAnnotations { ReadOnly = true, Idempotent = true },
            },
        ];

        var forAgents = known.SelectMany(workflow => workflow.Transitions
            .Where(transition => transition.AllowAgents)
            .Select(transition => (Workflow: workflow, Transition: transition, Permission: WorkflowPermissions.Of(workflow.Name, transition.Name)))).ToList();
        var held = await access.HeldAsync(forAgents.Select(item => item.Permission), cancellationToken);
        var open = forAgents.FindAll(item => held.Contains(item.Permission));
        if (open.Count > 0)
        {
            var properties = Entry(open.SelectMany(item => item.Workflow.Types));
            properties["transition"] = Choice(open.Select(item => item.Transition.Name), "The transition to take.");
            properties["expectedVersion"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["description"] = $"The version of the draft you read, as {State} answers it. A draft changed since is refused." };
            properties["comment"] = new JsonObject { ["type"] = "string", ["maxLength"] = WorkflowModel.CommentMaxLength, ["description"] = "Plain text for the people who review the draft. Some transitions need one." };
            tools.Add(new McpToolDescriptor(
                Transition,
                $"Moves the draft of an entry to another stage of its review workflow: {string.Join("; ", open.Select(item => $"{item.Transition.Name} from {item.Transition.From} to {item.Transition.To} ({string.Join(", ", item.Workflow.Types)})"))}. Any other transition is for a person. Nothing is published. The stage follows a save of the draft a moment later, so after a refusal with FCMS1822, FCMS1823 or FCMS1824 read {State} again and go by what it answers.",
                Schema(properties, "type", "id", "transition", "expectedVersion"))
            {
                Title = "Workflow transition",
                Annotations = new McpToolAnnotations { Destructive = false },
            });
        }

        return tools;
    }

    // A refusal is left to the server, which answers it with the code of the Management API.
    public async ValueTask<McpToolResult?> CallToolAsync(McpToolCall request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var arguments = request.Arguments;
        switch (request.Name)
        {
            case State:
                Only(arguments, StateArguments);
                return await AnswerAsync(arguments, (type, locale) => workflows.GetAsync(type, Id(arguments), locale, cancellationToken), transition: null, cancellationToken);

            case Transition:
                Only(arguments, TransitionArguments);
                return await AnswerAsync(
                    arguments,
                    (type, locale) => workflows.TransitionAsync(type, Id(arguments), Required(arguments, "transition"), new WorkflowTransitionRequest(Version(arguments), Text(arguments, "comment")), locale, cancellationToken),
                    Text(arguments, "transition"),
                    cancellationToken);

            default:
                return null;
        }
    }

    // The tools are listed for a type the caller may read in any locale of the site, so a refusal of the type in the one of
    // the call names those to call with: where the caller may read it, or update it for a transition that needs that.
    private async Task<McpToolResult> AnswerAsync(JsonElement arguments, Func<string, string?, Task<EntryWorkflow>> call, string? transition, CancellationToken cancellationToken)
    {
        var type = Required(arguments, "type");
        try
        {
            return Result(await call(type, Text(arguments, "locale")));
        }
        catch (ValidationException exception) when (exception.Errors is [{ Path: "type", Code: UnreadableType }])
        {
            var updates = transition is not null && await LeavesFirstAsync(type, transition, cancellationToken);
            var readable = await locales.ReadableInAsync(type, cancellationToken);
            var usable = updates ? await locales.UpdatableInAsync(type, cancellationToken) : readable;
            if (readable.Count == 0)
            {
                throw;
            }

            if (usable.Count == 0)
            {
                throw Invalid("type", UnreadableType, $"You may not read '{type}' in this locale, and '{transition}' works in no other: it needs the permission to update '{type}', which you have in no locale. You may read it in: {string.Join(", ", readable)}.");
            }

            var may = updates ? $"update it in, which '{transition}' needs" : "read it in";
            throw Invalid("locale", UnreadableType, $"You may not read '{type}' in this locale. Call again with 'locale' set to one you may {may}: {string.Join(", ", usable)}.");
        }
    }

    // A transition out of the first stage needs the update of the entry, and any other its read.
    private async Task<bool> LeavesFirstAsync(string type, string transition, CancellationToken cancellationToken) =>
        (await attachments.FindAsync(type, operations.Current!.Site, cancellationToken)).Workflow is { } workflow
        && workflow.Transitions.Any(item => item.Name == transition && item.From == workflow.First);

    // As the Management API answers it, less the ids of the people. The user name of a person is an email address
    // until the user is given another, and is then not told.
    private McpToolResult Result(EntryWorkflow entry) => McpToolResult.FromJson(JsonSerializer.SerializeToElement(
        new
        {
            entry.Type,
            Id = entry.EntryId,
            entry.Locale,
            entry.Version,
            entry.Workflow,
            entry.Stage,
            entry.EnteredVersion,
            entry.Stale,
            Transitions = entry.Transitions.Select(transition => new { transition.Name, transition.To, transition.CommentRequired }),
            AssignedTo = AssignedTo(entry),
            entry.Gate,
            Next = NextOf(entry),
            History = entry.History.Take(HistoryLimit).Select(move => new { move.Workflow, move.Transition, move.From, move.To, move.Version, By = NameOf(move.Actor.Name), move.Origin, move.ClientId, move.Comment, move.OccurredAt }),
        },
        Json));

    // What the caller can do with the answer, in words, so that a model does not try what waits for somebody else.
    private string NextOf(EntryWorkflow entry)
    {
        var publish = entry.Gate.Open ? "The draft may be published at this version. " : "";
        if (entry.Transitions.Count > 0)
        {
            return $"{publish}Call {Transition} with expectedVersion {entry.Version} and one of: {string.Join(", ", entry.Transitions.Select(transition => transition.Name))}.";
        }

        var others = definitions.Find(entry.Workflow)?.Transitions.Where(transition => transition.From.Name == entry.Stage.Name).Select(transition => transition.Name).ToList() ?? [];
        var waits = others.Count > 0 ? $"You may not take a transition from here now; somebody else may take: {string.Join(", ", others)}." : "No transition leads on from this stage.";
        return entry.Assignees.Count > 0 ? $"{publish}{waits} It is assigned to {string.Join(", ", AssignedTo(entry))}." : $"{publish}{waits}";
    }

    private static List<string> AssignedTo(EntryWorkflow entry) =>
        [.. entry.Assignees.Select(assignee => NameOf(assignee.Name))];

    private static string NameOf(string name) => name.Contains('@', StringComparison.Ordinal) ? "a user without a name" : name;

    private static JsonObject Entry(IEnumerable<string> types) => new()
    {
        ["type"] = Choice(types, "The content type of the entry."),
        ["id"] = new JsonObject { ["type"] = "string", ["format"] = "uuid", ["description"] = "The id of the entry." },
        ["locale"] = new JsonObject { ["type"] = "string", ["description"] = "The locale of the draft; that of the connection when left out." },
    };

    private static JsonObject Choice(IEnumerable<string> values, string description) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray([.. values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(value => (JsonNode)value)]),
        ["description"] = description,
    };

    private static JsonElement Schema(JsonObject properties, params ReadOnlySpan<string> required) => JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = new JsonArray([.. required.ToArray().Select(name => (JsonNode)name)]),
        ["additionalProperties"] = false,
    });

    // The server does not check the arguments against the schema, so a wrong one is refused here as a body of the
    // Management API is.
    private static void Only(JsonElement arguments, string[] names)
    {
        var errors = arguments.EnumerateObject()
            .Where(property => !names.Contains(property.Name, StringComparer.Ordinal))
            .Select(property => new ValidationError(property.Name, ValidationErrorCodes.InvalidValue, $"'{property.Name}' is not an argument of this tool."))
            .ToList();
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
    }

    private static JsonElement? Value(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string? Text(JsonElement arguments, string name) => Value(arguments, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } value => value.GetString(),
        _ => throw Invalid(name, ValidationErrorCodes.InvalidValue, $"'{name}' is a string."),
    };

    private static string Required(JsonElement arguments, string name) =>
        Text(arguments, name) is { Length: > 0 } text ? text : throw Invalid(name, ValidationErrorCodes.Required, $"'{name}' is required.");

    private static Guid Id(JsonElement arguments) =>
        Guid.TryParseExact(Required(arguments, "id"), "D", out var id) ? id : throw Invalid("id", ValidationErrorCodes.InvalidValue, "'id' is an id, such as 0192f2a4-7b1c-7d2e-9f10-2a3b4c5d6e7f.");

    private static int? Version(JsonElement arguments) => Value(arguments, "expectedVersion") switch
    {
        null => null,
        { ValueKind: JsonValueKind.Number } value when value.TryGetInt32(out var version) => version,
        _ => throw Invalid("expectedVersion", ValidationErrorCodes.InvalidValue, "'expectedVersion' is a whole number."),
    };

    private static ValidationException Invalid(string name, string code, string message) => new([new ValidationError(name, code, message)]);
}
