namespace FluentCMS.Rendering;

// The entry whose draft a preview shows, as the preview link named it and the token proved it.
public sealed class PreviewEntry
{
    internal PreviewEntry(string type, Guid id, string locale)
    {
        Type = type;
        Id = id;
        Locale = locale;
    }

    public string Type { get; }

    public Guid Id { get; }

    public string Locale { get; }
}
