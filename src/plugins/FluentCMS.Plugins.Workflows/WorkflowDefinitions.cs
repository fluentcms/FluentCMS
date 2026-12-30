using FluentCMS.Schema;

namespace FluentCMS.Plugins.Workflows;

internal sealed record Stage(string Name, string DisplayName, bool RequiredForPublish, IReadOnlyList<string> FormerNames)
{
    public bool IsNamed(string name) => Name == name || FormerNames.Contains(name, StringComparer.Ordinal);
}

internal sealed record Transition(string Name, Stage From, Stage To, bool ForAuthors, bool AllowAgents, bool FourEyes, bool CommentRequired);

// Where the draft of an entry is in a workflow. Lost says that the stage it was at is no longer in the workflow, and Stale
// that the draft changed after it entered its stage.
internal readonly record struct Position(Stage Stage, bool Stale, bool Lost);

internal sealed record Workflow(string Name, string DisplayName, IReadOnlyList<Stage> Stages, IReadOnlyList<Transition> Transitions, Stage OnEdit, IReadOnlyList<string> Types)
{
    public Stage First => Stages[0];

    public Stage? Required { get; } = Stages.FirstOrDefault(stage => stage.RequiredForPublish);

    // Where the draft of an agent's save goes. Null where it is treated as anybody's.
    public Stage? AgentDraftStage { get; init; }

    public string BypassPermission => WorkflowPermissions.Of(Name, WorkflowRules.Bypass);

    public string AssignPermission => WorkflowPermissions.Of(Name, WorkflowRules.Assign);

    public string PermissionOf(Transition transition) => WorkflowPermissions.Of(Name, transition.Name);

    public Transition? FindTransition(string name) => Transitions.FirstOrDefault(transition => transition.Name == name);

    public bool HasWayOut(Stage stage) => Transitions.Any(transition => transition.From == stage);

    // Whether the rows kept beside the state, such as its assignees, are of the stage the entry is at.
    public bool IsAt(WorkflowState? state, Position position) => state?.Workflow == Name && !position.Lost && position.Stage.IsNamed(state.Stage);

    // Reads the state against the version asked about, and never against what a handler may have written since. A row of
    // another workflow is of the time before this one was put on the type, so the entry starts at the first stage.
    public Position PositionOf(WorkflowState? state, int version)
    {
        if (state is null || state.Workflow != Name || state.Version == WorkflowState.NeverMoved)
        {
            return new Position(First, Stale: false, Lost: false);
        }

        if (Stages.FirstOrDefault(stage => stage.IsNamed(state.Stage)) is not { } stage)
        {
            return new Position(First, Stale: false, Lost: true);
        }

        return state.Version == version ? new Position(stage, Stale: false, Lost: false) : new Position(OnEdit, Stale: true, Lost: false);
    }

    // The first stage and the one of an edit are never the required one, so this holds for a state of this very version alone.
    public bool Allows(Position position) => Required is null || position.Stage == Required;
}

// The workflows of the host, in the order it added them.
internal sealed class WorkflowDefinitions(IReadOnlyList<Workflow> workflows)
{
    public IReadOnlyList<Workflow> Workflows => workflows;

    public Workflow? Find(string name) => workflows.FirstOrDefault(workflow => workflow.Name == name);

    public Workflow? DefaultOf(string type) => workflows.FirstOrDefault(workflow => workflow.Types.Contains(type, StringComparer.Ordinal));

    public void RequireTypes(SchemaModel schema)
    {
        foreach (var workflow in workflows)
        {
            foreach (var type in workflow.Types)
            {
                if (schema.FindContentType(type) is { } found ? found.Origin == SchemaOrigin.Runtime : schema.RetiredTypes.Any(retired => retired.Name == type))
                {
                    throw WorkflowRules.Broken(WorkflowErrorCodes.UnknownType, $"the workflow '{workflow.Name}' is for the type '{type}', which is defined at run time; attach it in the workflows settings");
                }

                if (schema.FindContentType(type) is null)
                {
                    throw WorkflowRules.Broken(WorkflowErrorCodes.UnknownType, $"the workflow '{workflow.Name}' is for the type '{type}', which the schema does not have");
                }
            }
        }
    }
}

// The rules of ADR 0014, section 4, on what a host may define. A broken one stops the host.
internal static class WorkflowRules
{
    public const string Assign = "assign";
    public const string Bypass = "bypass";

    // What a setting says of a type that uses no workflow.
    public const string None = "none";

    public const int NameMaxLength = 64;

    // What a grant of a role holds.
    public const int PermissionMaxLength = 128;

    public static bool IsName(string? name)
    {
        if (name is not { Length: > 0 and <= NameMaxLength } || name[0] is not (>= 'a' and <= 'z') || name[^1] == '-' || name.Contains("--", StringComparison.Ordinal))
        {
            return false;
        }

        return name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
    }

    public static void RequireName(string name, string of)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (!IsName(name))
        {
            throw Broken(WorkflowErrorCodes.InvalidName, $"'{name}' is not a name of a {of}: use lower-case letters and digits joined by hyphens, beginning with a letter, at most {NameMaxLength}");
        }
    }

    public static void Check(string workflow, List<Stage> stages, List<(string Name, string From, string To, bool AllowAgents)> transitions, string? onEdit)
    {
        if (stages.Count == 0)
        {
            throw Broken(WorkflowErrorCodes.InvalidDefinition, $"the workflow '{workflow}' has no stage");
        }

        if (Repeated(stages.SelectMany(stage => stage.FormerNames.Prepend(stage.Name))) is { } stageName)
        {
            throw Broken(WorkflowErrorCodes.DuplicateName, $"the workflow '{workflow}' has two stages that are or were named '{stageName}'");
        }

        if (Repeated(transitions.Select(transition => transition.Name)) is { } transitionName)
        {
            throw Broken(WorkflowErrorCodes.DuplicateName, $"the workflow '{workflow}' has two transitions named '{transitionName}'");
        }

        foreach (var (name, from, to, _) in transitions)
        {
            if (name is Assign or Bypass)
            {
                throw Broken(WorkflowErrorCodes.ReservedName, $"the workflow '{workflow}' has a transition named '{name}', which is kept for the permission workflows.{workflow}.{name}");
            }

            if (WorkflowPermissions.Of(workflow, name).Length > PermissionMaxLength)
            {
                throw Broken(WorkflowErrorCodes.InvalidName, $"the permission '{WorkflowPermissions.Of(workflow, name)}' is longer than {PermissionMaxLength} characters, so shorten the name of the workflow or of the transition");
            }

            foreach (var end in (string[])[from, to])
            {
                if (!stages.Exists(stage => stage.Name == end))
                {
                    throw Broken(WorkflowErrorCodes.UnknownStage, $"the transition '{name}' of the workflow '{workflow}' names the stage '{end}', which it does not have");
                }
            }

            if (from == to)
            {
                throw Broken(WorkflowErrorCodes.InvalidDefinition, $"the transition '{name}' of the workflow '{workflow}' leads from '{from}' to itself");
            }
        }

        if (onEdit is not null && !stages.Exists(stage => stage.Name == onEdit))
        {
            throw Broken(WorkflowErrorCodes.UnknownStage, $"OnEdit of the workflow '{workflow}' names the stage '{onEdit}', which it does not have");
        }

        CheckRequired(workflow, stages, transitions, onEdit);
    }

    public static void CheckAgentDraftStage(string workflow, List<Stage> stages, string? name)
    {
        if (name is null)
        {
            return;
        }

        var stage = stages.Find(stage => stage.Name == name)
            ?? throw Broken(WorkflowErrorCodes.UnknownStage, $"AgentDraftStage of the workflow '{workflow}' names the stage '{name}', which it does not have");
        if (stage.RequiredForPublish)
        {
            throw Broken(WorkflowErrorCodes.InvalidRequiredStage, $"the stage '{name}' of the workflow '{workflow}' is RequiredForPublish, so it cannot be the AgentDraftStage, which a draft enters without a review");
        }
    }

    public static PluginException Broken(string code, string problem) => new(code, $"{code}: {problem}.");

    // The entry of a new draft or of an edit into the required stage would be an approval that nobody gave.
    private static void CheckRequired(string workflow, List<Stage> stages, List<(string Name, string From, string To, bool AllowAgents)> transitions, string? onEdit)
    {
        var required = stages.FindAll(stage => stage.RequiredForPublish);
        if (required.Count == 0)
        {
            return;
        }

        if (required.Count > 1)
        {
            throw Broken(WorkflowErrorCodes.InvalidRequiredStage, $"the workflow '{workflow}' has {required.Count} stages that are RequiredForPublish, and may have one");
        }

        var name = required[0].Name;
        if (name == stages[0].Name || name == onEdit)
        {
            throw Broken(WorkflowErrorCodes.InvalidRequiredStage, $"the stage '{name}' of the workflow '{workflow}' is RequiredForPublish, so it cannot be the first stage or the one of OnEdit, which a draft enters without a review");
        }

        var into = transitions.FindAll(transition => transition.To == name);
        if (into.Count == 0)
        {
            throw Broken(WorkflowErrorCodes.InvalidRequiredStage, $"no transition of the workflow '{workflow}' leads into '{name}', which is RequiredForPublish, so nothing could be published");
        }

        if (into.Find(transition => transition.AllowAgents) is { Name: { } agents })
        {
            throw Broken(WorkflowErrorCodes.InvalidDefinition, $"the transition '{agents}' of the workflow '{workflow}' leads into '{name}', which is RequiredForPublish, so it cannot be AllowAgents");
        }
    }

    private static string? Repeated(IEnumerable<string> names)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        return names.FirstOrDefault(name => !seen.Add(name));
    }
}
