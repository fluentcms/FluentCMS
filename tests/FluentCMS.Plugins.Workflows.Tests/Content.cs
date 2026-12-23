using FluentCMS.Schema;

namespace FluentCMS.Plugins.Workflows.Tests;

[Collection("article", Localized = true)]
public sealed class Article : ContentItem
{
    [Text(MaxLength = 200), Required, Localizable]
    public string Title { get; set; } = "";

    // Shared by the locales.
    [Text]
    public string? Tagline { get; set; }

    [Integer]
    public int? Views { get; set; }
}

[Collection("page")]
public sealed class Page : ContentItem
{
    [Text]
    public string Title { get; set; } = "";
}

[Collection("term", Scope = ContentScope.Global)]
public sealed class Term : ContentItem
{
    [Text]
    public string Name { get; set; } = "";
}

// A type of no workflow.
[Collection("note")]
public sealed class Note : ContentItem
{
    [Text]
    public string Title { get; set; } = "";
}
