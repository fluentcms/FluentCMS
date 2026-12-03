using FluentCMS.Admin.Api;
using FluentCMS.Admin.Shell;

namespace FluentCMS.Admin.Dashboard;

// The parts of the home page the user's access allows, decided before any request: a part it does not allow is absent, and
// nothing is read for it. The content parts count the types the user may read; the drafts only those whose drafts it may
// read, which are the user's own. The system card needs system.read or jobs.manage for the instance. The widgets of the
// admin halves are AdminPlugins.Widgets.
internal sealed record DashboardParts(
    IReadOnlyList<SchemaTypeDescription> Readable,
    IReadOnlyList<SchemaTypeDescription> WithDrafts,
    IReadOnlyList<SchemaTypeDescription> Creatable,
    bool Activity,
    bool Health,
    bool Jobs)
{
    public const string ActivityRead = "activity.read";
    public const string SystemRead = "system.read";
    public const string JobsManage = "jobs.manage";

    public bool Content => Readable.Count > 0;

    public bool Drafts => WithDrafts.Count > 0;

    public bool System => Health || Jobs;

    public bool Any => Content || Activity || System;

    public static DashboardParts For(AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var readable = ShellNavigation.ReadableTypes(context);
        return new(
            readable,
            context.User is null ? [] : [.. readable.Where(type => context.ForType(type.Name)?.Drafts == true)],
            [.. readable.Where(type => type.Kind == "collection" && context.ForType(type.Name)?.Create == true)],
            context.Allows(ActivityRead),
            context.AllowsForInstance(SystemRead),
            context.AllowsForInstance(JobsManage));
    }
}
