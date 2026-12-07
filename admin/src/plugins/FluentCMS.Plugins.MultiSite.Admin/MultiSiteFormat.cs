using System.Globalization;
using FluentCMS.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.MultiSite.Admin;

// What both pages show alike: a locale by its name and tag, and the warning that the site the shell shows is gone (P26).
internal static class MultiSiteFormat
{
    // "English (en)"; a tag the runtime does not know stays as it is.
    public static string LocaleName(string code, IStringLocalizer localizer)
    {
        try
        {
            var name = CultureInfo.GetCultureInfo(code, predefinedOnly: true).DisplayName;
            return string.IsNullOrEmpty(name) || name == code ? code : localizer["MultiSite.Locale.Named", name, code];
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    // The shell leaves the page, so a line on it would not be seen.
    public static FlToastMessage ShellSiteGone(IStringLocalizer localizer) => new()
    {
        Title = localizer["MultiSite.ShellSiteGone"],
        Text = localizer["MultiSite.ShellSiteGone.Text"],
        Tone = FlBadgeTone.Warning,
    };
}
