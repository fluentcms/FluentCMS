using System.ComponentModel.DataAnnotations;
using FluentCMS.Settings;

namespace FluentCMS.Plugins.Workflows;

// Types says which workflow a content type uses, by the name of the type, or none. A type it leaves out uses what the
// instance default says, and else the workflow whose ForTypes names it.
[Settings("workflows")]
public sealed class WorkflowsSettings : IValidatableObject
{
    public Dictionary<string, string> Types { get; init; } = [];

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
