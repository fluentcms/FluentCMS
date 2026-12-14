using FluentCMS.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Localization;

// The component library's own texts, answered from the admin's resources where the admin has the text, so that it reads
// the same in the library's parts as in the admin's and a translation of the admin carries it. The library answers the
// others itself, in English.
internal sealed class LibraryTexts(IStringLocalizer<AdminResources> texts) : IFlTextProvider
{
    public string? GetText(FlText text) => ResourceName(text) is { } name && texts[name] is { ResourceNotFound: false } found ? found.Value : null;

    internal static string? ResourceName(FlText text) => text switch
    {
        FlText.AppShellSkipToContent => "Shell.Layout.SkipToContent",
        FlText.AppShellOpenNavigation => "Shell.Layout.OpenNavigation",
        FlText.AppShellNavigation => "Shell.Layout.Navigation",
        FlText.AppShellCloseNavigation => "Shell.Layout.CloseNavigation",
        FlText.ToastRegionNotifications => "Shell.Layout.Notifications",
        FlText.Loading => "Shell.Layout.Busy",
        FlText.Close => "Shell.Layout.Close",
        FlText.CommandPaletteResults => "Shell.Palette.Results",
        FlText.CommandPaletteEmpty => "Shell.Palette.Empty",
        FlText.CommandPaletteMove => "Shell.Palette.Move",
        FlText.CommandPaletteRun => "Shell.Palette.Run",
        FlText.CommandPaletteClose => "Shell.Palette.Close",
        FlText.Copy => "Shell.Library.Copy",
        FlText.Copied => "Shell.Library.Copied",
        FlText.CopyRefused => "Shell.Library.CopyRefused",
        FlText.ShowValue => "Shell.Library.ShowValue",
        FlText.ValueHidden => "Shell.Library.ValueHidden",
        FlText.TabStatus => "Shell.Library.TabStatus",
        FlText.CheckboxGridAll => "Shell.Library.CheckboxGridAll",
        FlText.SortableMoved => "Shell.Library.SortableMoved",
        FlText.SortableLifted => "Shell.Library.SortableLifted",
        FlText.SortableDropped => "Shell.Library.SortableDropped",
        FlText.SortableCancelled => "Shell.Library.SortableCancelled",
        FlText.SortableMoveUp => "Shell.Library.SortableMoveUp",
        FlText.SortableMoveDown => "Shell.Library.SortableMoveDown",
        FlText.SortableHelp => "Shell.Library.SortableHelp",
        FlText.ComboboxSearchFailed => "Shell.Library.ComboboxSearchFailed",
        FlText.CommandPaletteSearchFailed => "Shell.Library.CommandPaletteSearchFailed",
        FlText.FileOneMoreNotAdded => "Shell.Library.FileOneMoreNotAdded",
        FlText.FileMoreNotAdded => "Shell.Library.FileMoreNotAdded",
        _ => null,
    };
}
