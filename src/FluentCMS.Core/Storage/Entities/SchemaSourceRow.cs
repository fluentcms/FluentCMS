namespace FluentCMS.Core.Storage.Entities;

// A row of cms__schema_source: every type that one source defined at run time, as applied last (decision record 0017).
public sealed class SchemaSourceRow
{
    public string Name { get; set; } = "";

    // The canonical JSON of the definitions, what is retired included.
    public string Definitions { get; set; } = "";

    // Rises by one with each change, which is how another instance knows to load them again.
    public long Version { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }
}
