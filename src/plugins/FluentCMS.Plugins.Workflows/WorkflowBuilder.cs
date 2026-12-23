namespace FluentCMS.Plugins.Workflows;

// What WorkflowsPlugin.Add gives the host to describe one workflow with. The first stage is where an entry starts.
public sealed class WorkflowBuilder
{
    private readonly string _name;
    private readonly string _displayName;
    private readonly List<Stage> _stages = [];
    private readonly List<(string Name, string From, string To, TransitionBuilder Options)> _transitions = [];
    private readonly List<string> _types = [];
    private string? _onEdit;
    private string? _agentDrafts;

    internal WorkflowBuilder(string name, string displayName)
    {
        _name = name;
        _displayName = displayName;
    }

    public WorkflowBuilder Stage(string name, string displayName, Action<StageBuilder>? configure = null)
    {
        WorkflowRules.RequireName(name, "stage");
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        var stage = new StageBuilder();
        configure?.Invoke(stage);
        _stages.Add(new Stage(name, displayName, stage.IsRequired, [.. stage.Former]));
        return this;
    }

    public WorkflowBuilder Transition(string name, string from, string to, Action<TransitionBuilder>? configure = null)
    {
        WorkflowRules.RequireName(name, "transition");
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        var transition = new TransitionBuilder();
        configure?.Invoke(transition);
        _transitions.Add((name, from, to, transition));
        return this;
    }

    // The stage an entry is at once its draft changed after it entered its stage. The first one when it is not named.
    public WorkflowBuilder OnEdit(string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        _onEdit = stage;
        return this;
    }

    // The stage a draft that an agent saved through the MCP server is moved into, so that it waits there for a person. Never
    // the stage that a publish needs.
    public WorkflowBuilder AgentDraftStage(string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        _agentDrafts = stage;
        return this;
    }

    // The content types that use the workflow where no setting says otherwise.
    public WorkflowBuilder ForTypes(params string[] types)
    {
        ArgumentNullException.ThrowIfNull(types);

        _types.AddRange(types.Except(_types));
        return this;
    }

    internal Workflow Build()
    {
        WorkflowRules.Check(_name, _stages, [.. _transitions.Select(item => (item.Name, item.From, item.To, item.Options.IsForAgents))], _onEdit);
        WorkflowRules.CheckAgentDraftStage(_name, _stages, _agentDrafts);

        var required = _stages.Find(stage => stage.RequiredForPublish);
        var transitions = _transitions.Select(item => new Transition(
            item.Name,
            _stages.Single(stage => stage.Name == item.From),
            _stages.Single(stage => stage.Name == item.To),
            item.Options.IsForAuthors,
            item.Options.IsForAgents,
            item.Options.NeedsFourEyes ?? item.To == required?.Name,
            item.Options.NeedsComment));
        return new Workflow(_name, _displayName, _stages, [.. transitions], _onEdit is null ? _stages[0] : _stages.Single(stage => stage.Name == _onEdit), [.. _types])
        {
            AgentDraftStage = _stages.Find(stage => stage.Name == _agentDrafts),
        };
    }
}

public sealed class StageBuilder
{
    internal StageBuilder()
    {
    }

    internal bool IsRequired { get; private set; }

    internal List<string> Former { get; } = [];

    // A draft is published only from this stage, at the version it entered it with.
    public StageBuilder RequiredForPublish()
    {
        IsRequired = true;
        return this;
    }

    // The names the stage had before, so that an entry that entered it under one of them is still there.
    public StageBuilder FormerNames(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);

        foreach (var name in names)
        {
            WorkflowRules.RequireName(name, "stage");
        }

        Former.AddRange(names.Except(Former));
        return this;
    }
}

public sealed class TransitionBuilder
{
    internal TransitionBuilder()
    {
    }

    internal bool IsForAuthors { get; private set; }

    internal bool IsForAgents { get; private set; }

    internal bool? NeedsFourEyes { get; private set; }

    internal bool NeedsComment { get; private set; }

    // The Author role is given the permission of the transition by default, beside Editor, which is given all of them.
    public TransitionBuilder ForAuthors()
    {
        IsForAuthors = true;
        return this;
    }

    // An agent may take it through the MCP server. No transition into the stage that a publish needs may be one.
    public TransitionBuilder AllowAgents()
    {
        IsForAgents = true;
        return this;
    }

    // Refuses whoever moved the entry into its stage and whoever wrote the draft. On by default into the stage that a publish
    // needs, where false turns it off.
    public TransitionBuilder FourEyes(bool required = true)
    {
        NeedsFourEyes = required;
        return this;
    }

    public TransitionBuilder CommentRequired()
    {
        NeedsComment = true;
        return this;
    }
}
