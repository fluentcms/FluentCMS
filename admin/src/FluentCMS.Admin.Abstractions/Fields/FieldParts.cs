using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Fields;

/// <summary>
/// What the form knows of a field and gives its editor to draw, cascaded to every <see cref="FieldEditorBase"/> as
/// <see cref="FieldEditorBase.Parts"/>: the field's place in the form's grid, whether it is the title of its type, the mark
/// that follows its label and its actions. The mark and the actions are drawn as they are, so an editor needs no text or icon
/// of the admin's. They belong to one field: an editor that renders the editors of other fields, as the form of a block does,
/// cascades each of them the parts of its own field, or <see langword="null"/>, and never passes its own on.
/// </summary>
public sealed class FieldParts
{
    /// <summary>
    /// Gets the classes that place the field in the form's grid, for the root element of the editor's field, or
    /// <see langword="null"/> when the field takes the whole row.
    /// </summary>
    public string? Class { get; init; }

    /// <summary>
    /// Gets the id the editor gives its control, or the root of its field when it has no single control, so that the form's
    /// summary of problems links to it; <see langword="null"/> when the editor makes its own.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>Gets whether the field is the title of its type, which an editor of one line of text draws large.</summary>
    public bool Title { get; init; }

    /// <summary>
    /// Gets the mark that follows the text of the field's label and its required mark, such as the sign of a value per
    /// locale with its hidden text, or <see langword="null"/> when the field has none.
    /// </summary>
    public RenderFragment? Mark { get; init; }

    /// <summary>
    /// Gets the field's actions, a button and its menu, or <see langword="null"/> when the field has none. An editor puts them
    /// in a cluster (<c>fl-cluster</c>): one of their own after its help and before its counter, or the cluster of its own
    /// buttons.
    /// </summary>
    public RenderFragment? Actions { get; init; }
}
