using FluentCMS.Schema;
using FluentCMS.Settings;
using FluentCMS.Sites;

namespace FluentCMS.Plugins.Workflows;

// The workflow of a type: Name is null when it uses none, and Workflow is null too when the host has none of that name.
internal readonly record struct Attachment(string? Name, Workflow? Workflow)
{
    public bool IsBroken => Name is not null && Workflow is null;
}

internal sealed class WorkflowAttachments(WorkflowDefinitions definitions, SchemaModel schema, ISettings<WorkflowsSettings> settings)
{
    // The site of the rows of a type: none for a global type, whose entries every site shares.
    public SiteId? SiteOf(string type, SiteId site) => schema.FindContentType(type) is { Scope: ContentScope.Global } ? null : site;

    // The locale of the rows of an entry: core keeps one row, of the locale "", for a type that is not localized.
    public string LocaleOf(string type, string? locale) => schema.FindContentType(type) is { Localized: true } ? locale ?? "" : "";

    // A setting that names a workflow the host does not have is not read as none, which would open the gate of the type.
    public async ValueTask<Attachment> FindAsync(string type, SiteId site, CancellationToken cancellationToken)
    {
        if (schema.FindContentType(type) is not { } known)
        {
            return default;
        }

        string? name = null;
        if (known.Scope != ContentScope.Global)
        {
            name = (await settings.GetAsync(site, cancellationToken)).Types.GetValueOrDefault(type);
        }

        name ??= (await settings.GetDefaultAsync(cancellationToken)).Types.GetValueOrDefault(type);
        return name switch
        {
            null => definitions.DefaultOf(type) is { } workflow ? new Attachment(workflow.Name, workflow) : default,
            WorkflowRules.None => default,
            _ => new Attachment(name, definitions.Find(name)),
        };
    }

    // For a caller, which is told what is wrong. The gate says the same as a closed one.
    public async ValueTask<Workflow> RequireAsync(string type, SiteId site, CancellationToken cancellationToken)
    {
        var attachment = await FindAsync(type, site, cancellationToken);
        return attachment.IsBroken
            ? throw new PluginException(WorkflowErrorCodes.UnknownWorkflow, BrokenMessage(type, attachment.Name!))
            : attachment.Workflow ?? throw new PluginException(WorkflowErrorCodes.NoWorkflow, $"The type '{type}' uses no workflow in this site.");
    }

    public static string BrokenMessage(string type, string workflow) =>
        $"The workflows settings give the type '{type}' the workflow '{workflow}', which this host does not have.";
}
