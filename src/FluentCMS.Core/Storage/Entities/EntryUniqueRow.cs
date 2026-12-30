namespace FluentCMS.Core.Storage.Entities;

// A row of cms__entry_unique: a value that one entry of a document type holds alone in its site and locale. A singleton has
// one with no field and no value, from its creation to its purge.
public sealed class EntryUniqueRow
{
    public const int ValueLength = 450;

    public Guid DocumentId { get; set; }

    // Empty for a non-localized value.
    public string Locale { get; set; } = "";

    // The path of ids of the field, as cms_reference has it.
    public string Field { get; set; } = "";

    public string Type { get; set; } = "";

    // The empty GUID for a global type, never null, because a null defeats the unique key.
    public Guid SiteId { get; set; }

    public string Value { get; set; } = "";
}
