using System.Diagnostics.CodeAnalysis;

namespace FluentCMS.Schema;

/// <summary>Marks a property as a rich text field.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class RichTextAttribute() : FieldAttribute("richText")
{
    /// <summary>
    /// The classes marked with <see cref="BlockAttribute"/> that an author may insert into the document as inline blocks;
    /// none for a document that takes no block. Stored as the setting <see cref="FieldSettings.Blocks"/>.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "A named argument of an attribute is an array.")]
    public Type[]? Blocks { get; set; }
}
