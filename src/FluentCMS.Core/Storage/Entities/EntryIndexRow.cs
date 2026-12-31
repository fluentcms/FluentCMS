namespace FluentCMS.Core.Storage.Entities;

// A row of cms__entry_index: the value of one indexed field of an entry of a document type, in one state and locale.
public sealed class EntryIndexRow
{
    public const int TextLength = 450;

    public Guid DocumentId { get; set; }

    public short State { get; set; }

    // Empty for a non-localized value.
    public string Locale { get; set; } = "";

    // The path of ids of the field, as cms_reference has it.
    public string Field { get; set; } = "";

    public string Type { get; set; } = "";

    // The empty GUID for a global type.
    public Guid SiteId { get; set; }

    // 1 or 0. A number, since EF Core writes a boolean column on SQLite as a bare name, which no index seek matches.
    public short HasValue { get; set; }

    public string? TextValue { get; set; }

    public long? NumberValue { get; set; }
}
