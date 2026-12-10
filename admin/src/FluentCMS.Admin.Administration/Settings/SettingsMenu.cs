using System.Globalization;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Administration.Settings;

// An area of GET /settings that the caller may open, with the address of its page (SettingsCalls.AddressOf).
internal sealed record LinkedArea(SettingsAreaInfo Area, string Address, string Label);

// The areas as the tiles of the menu and the tabs of an area's page show them: core's first, then each plugin's by the
// plugin's name, the areas of each by their label. An area with no page for the caller is left out.
internal static class SettingsMenu
{
    public static IReadOnlyList<LinkedArea> Linked(IEnumerable<SettingsAreaInfo> areas, IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(localizer);
        return
        [
            .. areas.Select(area => (Area: area, Address: SettingsCalls.AddressOf(area)))
                .Where(item => item.Address is not null)
                .Select(item => new LinkedArea(item.Area, item.Address!, SettingsLabels.Area(item.Area.Area, localizer)))
                .OrderBy(item => item.Area.Plugin is not null)
                .ThenBy(item => item.Area.Plugin, StringComparer.Ordinal)
                .ThenBy(item => item.Label, StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: false)),
        ];
    }
}
