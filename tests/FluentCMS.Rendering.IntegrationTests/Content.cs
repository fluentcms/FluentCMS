using FluentCMS.Schema;

namespace FluentCMS.Rendering.IntegrationTests;

// The content types of the host. An article is localized, with French falling back to English, and its slug may be left
// out of a translation; the page's route reads a
// field of a component; the singleton has a route of its own; a note is previewed and listed in no sitemap.
[Collection("article", Localized = true)]
public sealed class Article : ContentItem
{
    [Text(MaxLength = 200), Required, Localizable]
    public string Title { get; set; } = "";

    [Text(MaxLength = 100), Localizable, Unique]
    public string? Slug { get; set; }

    [RichText, Localizable]
    public RichText Body { get; set; } = RichText.Empty;
}

[Singleton("about")]
public sealed class About : ContentItem
{
    [Text(MaxLength = 100), Required]
    public string Slug { get; set; } = "";
}

[Collection("page")]
public sealed class Page : ContentItem
{
    [Text(MaxLength = 100), Required]
    public string Title { get; set; } = "";

    [Component]
    public PageSeo Seo { get; set; } = new();
}

[Component]
public sealed class PageSeo
{
    [Text(MaxLength = 100)]
    public string? Slug { get; set; }
}

// Its route in a test reads a whole moment.
[Collection("meeting")]
public sealed class Meeting : ContentItem
{
    [DateTime, Required]
    public DateTimeOffset StartsAt { get; set; }
}

[Collection("note")]
public sealed class Note : ContentItem
{
    [Text(MaxLength = 100), Required]
    public string Title { get; set; } = "";

    [Text(MaxLength = 100), Required]
    public string Slug { get; set; } = "";
}
