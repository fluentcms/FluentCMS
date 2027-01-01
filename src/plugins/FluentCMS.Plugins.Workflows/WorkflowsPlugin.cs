using System.Globalization;
using FluentCMS.Activity;
using FluentCMS.Events;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Publishing;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsPlugin(typeof(WorkflowsPlugin))]

namespace FluentCMS.Plugins.Workflows;

[FluentCmsPlugin(Name, SdkRange = "[1.5.0,2.0.0)")]
public sealed class WorkflowsPlugin : IPlugin
{
    internal const string Name = "workflows";

    private const string StageChanged = "workflows.stage_changed";
    private const string Assigned = "workflows.assigned";

    private readonly List<Workflow> _workflows = [];

    // Defines a workflow. A definition that breaks a rule throws here, and so stops the host.
    public WorkflowsPlugin Add(string name, string displayName, Action<WorkflowBuilder> configure)
    {
        WorkflowRules.RequireName(name, "workflow");
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(configure);
        if (name == WorkflowRules.None)
        {
            throw WorkflowRules.Broken(WorkflowErrorCodes.ReservedName, $"a workflow cannot be named '{name}', which a setting says of a type that uses none");
        }

        if (_workflows.Exists(workflow => workflow.Name == name))
        {
            throw WorkflowRules.Broken(WorkflowErrorCodes.DuplicateName, $"two workflows are named '{name}'");
        }

        var builder = new WorkflowBuilder(name, displayName);
        configure(builder);
        var built = builder.Build();
        if (_workflows.SelectMany(workflow => workflow.Types.Intersect(built.Types).Select(type => (workflow.Name, Type: type))).FirstOrDefault() is { Name: { } other } both)
        {
            throw WorkflowRules.Broken(WorkflowErrorCodes.TypeInTwoWorkflows, $"the type '{both.Type}' is in the workflows '{other}' and '{name}', and may use one");
        }

        _workflows.Add(built);
        return this;
    }

    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        plugin.Services.AddOptions<WorkflowsOptions>()
            .BindConfiguration(WorkflowsOptions.Section)
            .Validate(options => options.IsValid, $"{WorkflowsOptions.Section}: NotificationRetention must be positive, and AdminUrl, when set, an absolute http or https URL without a query.")
            .ValidateOnStart();
        plugin.Services.AddSingleton(new WorkflowDefinitions([.. _workflows]));
        plugin.Services.AddScoped<WorkflowAttachments>();
        plugin.Services.AddScoped<WorkflowStore>();
        plugin.Services.AddScoped<DetachedWorkflows>();
        plugin.Services.AddScoped<FourEyesRule>();
        plugin.Services.AddScoped<EntryLocales>();
        plugin.Services.AddScoped<EntryUpdateRule>();
        plugin.Services.AddScoped<WorkflowLabels>();
        plugin.Services.AddScoped<WorkflowReader>();
        plugin.Services.AddScoped<WorkflowPeople>();
        plugin.Services.AddScoped<WorkflowQueue>();
        plugin.Services.AddScoped<WorkflowInbox>();
        plugin.Services.AddSingleton<WorkflowLinks>();
        plugin.Services.AddScoped<WorkflowService>();
        plugin.Services.AddScoped<IWorkflowService>(services => services.GetRequiredService<WorkflowService>());
        plugin.Services.AddScoped<IPublishGate, WorkflowGate>();
        plugin.Services.AddHostedService<WorkflowStartup>();
        plugin.Services.AddHostedService<WorkflowRetentionSchedule>();

        plugin
            .AddMcpTools<WorkflowTools>()
            .AddPermissions<WorkflowPermissions>()
            .AddSettings<WorkflowsSettings>()
            .AddModel<WorkflowModel>()
            .AddMigrations(typeof(WorkflowsPlugin).Assembly)
            .AddJob<WorkflowMailJob, WorkflowMailPayload>(WorkflowMailJob.Type, WorkflowMailJob.AttemptTimeout)
            .AddJob<WorkflowRetentionJob, WorkflowRetentionPayload>(WorkflowRetentionJob.Type, WorkflowRetentionJob.AttemptTimeout, resumable: true)
            .AddOutboxHandler<EntryDraftSavedEvent, EditedEntryWorkflow<EntryDraftSavedEvent>>("workflows.edited.content.draft_saved")
            .AddOutboxHandler<EntryDraftDiscardedEvent, EditedEntryWorkflow<EntryDraftDiscardedEvent>>("workflows.edited.content.draft_discarded")
            .AddOutboxHandler<EntryVersionRestoredEvent, EditedEntryWorkflow<EntryVersionRestoredEvent>>("workflows.edited.content.version_restored")
            .AddOutboxHandler<WorkflowMailDue, WorkflowMailer>("workflows.mail")
            .AddOutboxHandler<EntryPurgedEvent, PurgedEntryWorkflow>("workflows.cleanup.content.purged")
            .AddOutboxHandler<SiteDeletedEvent, DeletedSiteWorkflows>("workflows.cleanup.site.deleted")
            .AddOutboxHandler<UserDeactivatedEvent, DeactivatedUserWorkflows>("workflows.cleanup.user.deactivated")
            .AddOutboxHandler<SettingsChangedEvent, ChangedWorkflowSettings>("workflows.cleanup.settings.changed")
            .AddErrorCode(WorkflowErrorCodes.InvalidName, 500, "Invalid workflow name")
            .AddErrorCode(WorkflowErrorCodes.DuplicateName, 500, "Repeated workflow name")
            .AddErrorCode(WorkflowErrorCodes.UnknownStage, 500, "Unknown workflow stage")
            .AddErrorCode(WorkflowErrorCodes.InvalidRequiredStage, 500, "Invalid required stage")
            .AddErrorCode(WorkflowErrorCodes.UnknownType, 500, "Unknown type of a workflow")
            .AddErrorCode(WorkflowErrorCodes.TypeInTwoWorkflows, 500, "Type in two workflows")
            .AddErrorCode(WorkflowErrorCodes.ReservedName, 500, "Reserved workflow name")
            .AddErrorCode(WorkflowErrorCodes.InvalidDefinition, 500, "Invalid workflow")
            .AddErrorCode(WorkflowErrorCodes.ReviewNeeded, 409, "Review needed")
            .AddErrorCode(WorkflowErrorCodes.NoWorkflow, 404, "No workflow")
            .AddErrorCode(WorkflowErrorCodes.TransitionNotFound, 404, "Transition not found")
            .AddErrorCode(WorkflowErrorCodes.TransitionNotFromStage, 409, "Entry at another stage")
            .AddErrorCode(WorkflowErrorCodes.DraftMoved, 409, "Draft changed")
            .AddErrorCode(WorkflowErrorCodes.CommentRequired, 422, "Comment required")
            .AddErrorCode(WorkflowErrorCodes.InvalidComment, 422, "Invalid comment")
            .AddErrorCode(WorkflowErrorCodes.FourEyes, 403, "Somebody else has to approve")
            .AddErrorCode(WorkflowErrorCodes.StateBusy, 409, "Entry moved by others")
            .AddErrorCode(WorkflowErrorCodes.UnknownWorkflow, 409, "Unknown workflow in the settings")
            .AddErrorCode(WorkflowErrorCodes.InvalidRequest, 422, "Invalid workflow request")
            .AddErrorCode(WorkflowErrorCodes.NotForAgents, 403, "Transition not for agents")
            .AddErrorCode(WorkflowErrorCodes.InvalidAssignee, 422, "Invalid assignee")
            .AddErrorCode(WorkflowErrorCodes.ForUsers, 403, "For admin users only")
            .AddActivity<EntryStageChangedEvent>(StageChanged, changed => new ActivityEntry(StageChanged)
            {
                TargetType = changed.Type,
                TargetId = changed.EntryId.ToString("D"),
                Locale = changed.Locale.Length == 0 ? null : changed.Locale,
                Details = new Dictionary<string, string?>
                {
                    ["version"] = changed.Version.ToString(CultureInfo.InvariantCulture),
                    ["workflow"] = changed.Workflow,
                    ["transition"] = changed.Transition,
                    ["from"] = changed.FromStage,
                    ["to"] = changed.ToStage,
                },
            })
            .AddActivity<EntryAssignedEvent>(Assigned, assigned => new ActivityEntry(Assigned)
            {
                TargetType = assigned.Type,
                TargetId = assigned.EntryId.ToString("D"),
                Locale = assigned.Locale.Length == 0 ? null : assigned.Locale,
                Details = new Dictionary<string, string?>
                {
                    ["version"] = assigned.Version.ToString(CultureInfo.InvariantCulture),
                    ["workflow"] = assigned.Workflow,
                    ["count"] = assigned.AssigneeIds.Count.ToString(CultureInfo.InvariantCulture),
                    ["assignees"] = string.Join(' ', assigned.AssigneeIds),
                },
            });
    }

    public void Configure(IPluginAppBuilder app) => app.MapManagement("/workflows").MapWorkflowEndpoints();
}
