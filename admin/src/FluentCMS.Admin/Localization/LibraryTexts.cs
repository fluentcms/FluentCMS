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
        FlText.SkipToContent => "Shell.Layout.SkipToContent",
        FlText.OpenNavigation => "Shell.Layout.OpenNavigation",
        FlText.Navigation => "Shell.Layout.Navigation",
        FlText.CloseNavigation => "Shell.Layout.CloseNavigation",
        FlText.Notifications => "Shell.Layout.Notifications",
        FlText.Loading => "Shell.Layout.Busy",
        _ => null,
    };
}
