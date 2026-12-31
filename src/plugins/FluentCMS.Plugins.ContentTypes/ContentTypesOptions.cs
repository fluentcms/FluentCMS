namespace FluentCMS.Plugins.ContentTypes;

// Bound from FluentCms:Types. What is over a limit that was lowered stays, and may change as long as it does not grow.
public sealed class ContentTypesOptions
{
    public const string Section = "FluentCms:Types";

    // Types, components and blocks defined at run time, the retired ones included.
    public int MaxTypes { get; set; } = 100;

    // Fields of one type, the retired ones included.
    public int MaxFieldsPerType { get; set; } = 100;

    // Fields of one type that are indexed or unique, each of which adds rows to every write of an entry.
    public int MaxIndexedFieldsPerType { get; set; } = 20;

    public int MaxPatternLength { get; set; } = 500;

    // The fields of an entry in one locale, as JSON.
    public int MaxEntryBytes { get; set; } = 1024 * 1024;
}
