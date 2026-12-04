namespace FluentCMS.Content;

/// <summary>How a full update of <see cref="IContentService"/> takes the values it is sent.</summary>
public sealed record UpdateOptions
{
    /// <summary>
    /// How the values were read. With <see cref="LocaleFallback.Chain"/>, a value of a localizable field that is empty in
    /// the locale and equals what the fallback chain serves is an echo of that read, and counts as not sent. With
    /// <see cref="LocaleFallback.None"/> every value counts as sent, so a copy of another locale, or a translation that
    /// happens to be the same text, is stored.
    /// </summary>
    public LocaleFallback ReadFallback { get; init; }
}
