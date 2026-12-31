using System.Globalization;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Components;
using FluentCMS.Plugins.Workflows.Admin.Api;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.Workflows.Admin;

// How the screens of the half name a workflow and what is in it (admin/design/README.md, the screens of the workflows half).
internal static class WorkflowTexts
{
    public const string Route = "workflows";

    public const string SettingsRoute = "settings/workflows";

    public const string Manage = "settings.workflows.manage";

    // Core's, for the types that the settings page lists.
    public const string ReadSchema = "schema.read";

    public static string Permission(string workflow, string of) => $"workflows.{workflow}.{of}";

    // A transition has no display name, so its name is read as words: pass-on as "Pass on".
    public static string Step(string transition)
    {
        var words = transition.Replace('-', ' ').Trim();
        return words.Length == 0 ? transition : char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static string Stage(IReadOnlyList<WorkflowStageInfo> stages, string? name) =>
        stages.FirstOrDefault(stage => stage.Name == name)?.DisplayName ?? name ?? "";

    // From the read alone, so that it holds for a workflow of any host (W33).
    public static FlTone Tone(IReadOnlyList<WorkflowStageInfo> stages, WorkflowStageInfo stage) =>
        stage.RequiredForPublish ? FlTone.Success
            : stages.Count > 0 && stages[0].Name == stage.Name ? FlTone.Neutral
            : FlTone.Info;

    // Whether to stands after from in the order of the stages, as the server tells a step on from a step back.
    public static bool IsForward(IReadOnlyList<WorkflowStageInfo> stages, string from, string to) => Place(stages, to) > Place(stages, from);

    public static string Type(IReadOnlyList<SchemaTypeDescription> types, IAdminSchema schema, string name) =>
        types.FirstOrDefault(type => type.Name == name) is { } type ? schema.TypeLabel(type) : Step(name);

    public static string LocaleCode(string locale) => locale.ToUpperInvariant();

    // The language in itself, as the locale switcher of the shell names it.
    public static string LocaleName(string locale)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(locale, predefinedOnly: true);
            var native = culture.NativeName;
            return native.Length == 0 ? locale : culture.TextInfo.ToUpper(native[0]) + native[1..];
        }
        catch (CultureNotFoundException)
        {
            return locale;
        }
    }

    public static string Entry(string type, Guid id, string readLocale) =>
        $"content/{Uri.EscapeDataString(type)}/{id:D}{(readLocale.Length == 0 ? "" : "?locale=" + Uri.EscapeDataString(readLocale))}";

    // "A", "A and B", "A, B and C"; key is List.And or List.Or.
    public static string List(IReadOnlyList<string> names, IStringLocalizer localizer, string key = "Workflows.List.And") => names switch
    {
        [] => "",
        [var one] => one,
        _ => localizer[key, string.Join(localizer["Workflows.List.Separator"], names.Take(names.Count - 1)), names[^1]],
    };

    private static int Place(IReadOnlyList<WorkflowStageInfo> stages, string name)
    {
        for (var at = 0; at < stages.Count; at++)
        {
            if (stages[at].Name == name)
            {
                return at;
            }
        }

        return -1;
    }
}
