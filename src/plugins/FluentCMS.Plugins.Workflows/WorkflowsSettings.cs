using System.ComponentModel.DataAnnotations;
using FluentCMS.Settings;

namespace FluentCMS.Plugins.Workflows;

// Types says which workflow a content type uses, by the name of the type, or none. A type it leaves out uses what the
// instance default says, and else the workflow whose ForTypes names it. Email false sends no email of the plugin for the
// entries of the site; left out, a site does as the instance default says, which sends it unless it says otherwise.
[Settings("workflows")]
public sealed class WorkflowsSettings : IValidatableObject
{
    public Dictionary<string, string> Types { get; init; } = [];

    public bool? Email { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (type, workflow) in Types)
        {
            if (!WorkflowRules.IsName(workflow))
            {
                yield return new ValidationResult($"The type '{type}' needs the name of a workflow, or '{WorkflowRules.None}'.", [nameof(Types)]);
            }
        }
    }
}
