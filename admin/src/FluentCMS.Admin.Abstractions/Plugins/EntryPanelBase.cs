using System.Diagnostics.CodeAnalysis;
using FluentCMS.Admin.Api;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Plugins;

/// <summary>
/// The base class of an entry panel: a component that the editor draws at the top of the column beside the form of the entry
/// it shows, declared with <see cref="EntryPanelAttribute"/>. The panel draws its own card and title. It is about the draft
/// as it is saved, so the editor draws none for a new entry, or for a locale the entry does not have yet.
/// </summary>
/// <remarks>
/// The editor makes a new instance for another entry or another locale, and otherwise sets the parameters again as they
/// change, such as <see cref="Version"/> after a save. A panel that throws is replaced by an error in its place, and the
/// editor goes on.
/// </remarks>
public abstract class EntryPanelBase : ComponentBase
{
    /// <summary>Initializes a new instance of the <see cref="EntryPanelBase"/> class.</summary>
    // The renderer sets the parameters by reflection. A half is kept whole by the trimmer, this assembly is not.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(EntryPanelBase))]
    protected EntryPanelBase()
    {
    }

    /// <summary>Gets or sets the content type of the entry, as the schema describes it.</summary>
    [Parameter, EditorRequired]
    public SchemaTypeDescription Type { get; set; } = null!;

    /// <summary>Gets or sets the id of the entry.</summary>
    [Parameter, EditorRequired]
    public Guid EntryId { get; set; }

    /// <summary>Gets or sets the content locale the editor shows, or <see langword="null"/> for a type that is not localized.</summary>
    [Parameter]
    public string? ContentLocale { get; set; }

    /// <summary>Gets or sets the version of the saved draft the editor shows, which a panel sends with a call that must not act on a later one.</summary>
    [Parameter, EditorRequired]
    public int Version { get; set; }

    /// <summary>Gets or sets the status of the entry in this locale: <c>draft</c>, <c>published</c>, <c>modified</c> or <c>unpublished</c>.</summary>
    [Parameter, EditorRequired]
    public string Status { get; set; } = "";

    /// <summary>
    /// Gets or sets whether the editor holds changes that are not saved, which <see cref="Version"/> does not have. A panel
    /// that acts on the draft tells the user so, or waits for a save.
    /// </summary>
    [Parameter]
    public bool HasUnsavedChanges { get; set; }

    /// <summary>
    /// Gets or sets the callback the panel raises when it changed something the editor shows, such as the draft, its status, or
    /// whether it may be published. The editor reads the entry again and keeps the changes that are not saved.
    /// </summary>
    [Parameter]
    public EventCallback Changed { get; set; }

    /// <summary>
    /// Gets or sets the callback the panel raises with what it says in one line, and again when that changes, or with
    /// <see langword="null"/> to say nothing any more. On a narrow screen the panels stand under the form, and the editor
    /// then shows each line under its header, as a button that leads to the panel. A panel that raises it never has no line.
    /// </summary>
    [Parameter]
    public EventCallback<EntryPanelSummary?> SummaryChanged { get; set; }
}
