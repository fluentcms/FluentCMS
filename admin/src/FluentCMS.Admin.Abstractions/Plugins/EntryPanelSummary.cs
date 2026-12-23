namespace FluentCMS.Admin.Plugins;

/// <summary>What an entry panel says in one line while it stands under the form, given with <see cref="EntryPanelBase.SummaryChanged"/>.</summary>
/// <param name="Title">The name of the panel, such as the title of its card.</param>
/// <param name="Text">What the panel has to say now, in a few words, such as <c>Waiting for your decision</c>.</param>
public sealed record EntryPanelSummary(string Title, string Text)
{
    /// <summary>
    /// The name of the icon before the title, a member of the component library's <c>FlIcons</c> in PascalCase or in kebab
    /// case, such as <c>CircleCheck</c> or <c>circle-check</c>; without one, or with a name the library does not have, the
    /// line has no icon.
    /// </summary>
    public string? Icon { get; init; }
}
