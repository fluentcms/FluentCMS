using FluentCMS.Authorization;

namespace FluentCMS.Plugins.Workflows;

// A permission per transition of each workflow, and the two that are kept of each: assign and bypass.
internal sealed class WorkflowPermissions(WorkflowDefinitions definitions) : IPermissionProvider
{
    // Core declares it, of the settings area.
    public const string ManageSettings = "settings.workflows.manage";

    public static string Of(string workflow, string transition) => $"workflows.{workflow}.{transition}";

    public IEnumerable<Permission> GetPermissions() => definitions.Workflows.SelectMany(workflow => workflow.Transitions
        .Select(transition => new Permission(Of(workflow.Name, transition.Name), $"{workflow.DisplayName}: move an entry from {transition.From.DisplayName} to {transition.To.DisplayName}.")
        {
            DefaultRoles = transition.ForAuthors ? [BuiltInRole.Editor, BuiltInRole.Author] : [BuiltInRole.Editor],
        })
        .Append(new Permission(Of(workflow.Name, WorkflowRules.Assign), $"{workflow.DisplayName}: assign an entry to a user.") { DefaultRoles = [BuiltInRole.Editor] })
        .Append(new Permission(Of(workflow.Name, WorkflowRules.Bypass), $"{workflow.DisplayName}: publish an entry without its review.")));
}
