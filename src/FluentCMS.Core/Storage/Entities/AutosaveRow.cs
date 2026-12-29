namespace FluentCMS.Core.Storage.Entities;

// A row of cms_autosave: what one user typed in one entry, in one site and locale, and has not saved. It never changes the
// entry (ADR 0015). Read and write it through the content service, which holds the access rules.
public sealed class AutosaveRow
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // The site of the request, also for a type every site shares.
    public Guid SiteId { get; set; }

    public string Type { get; set; } = "";

    // Empty for an entry not created yet.
    public Guid EntryId { get; set; }

    // Empty for a type that is not localized.
    public string Locale { get; set; } = "";

    // The draft version the changes were made on; 0 for a new entry or a new locale.
    public int BaseVersion { get; set; }

    // New and random at every write, so that no value ever comes back, also after the row was removed. The ETag.
    public Guid Stamp { get; set; }

    // The changed fields as JSON. Plain text and not the provider's JSON type, since it holds what no validation has seen,
    // such as \u0000, which jsonb refuses.
    public string Fields { get; set; } = "{}";

    public DateTimeOffset UpdatedAt { get; set; }
}
