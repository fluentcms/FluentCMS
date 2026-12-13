using FluentCMS.Media;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.AiAssist.Tests;

[Collection("article", Localized = true)]
public sealed class Article : ContentItem
{
    [Text(MaxLength = 120), Required, Localizable]
    public string Title { get; set; } = "";

    [LongText, Localizable]
    public string? Summary { get; set; }

    [RichText, Localizable]
    public RichText Body { get; set; } = RichText.Empty;

    // A text field that no site of the tests opts in.
    [Text]
    public string? Notes { get; set; }

    [Integer]
    public int? Rating { get; set; }

    [Media]
    public MediaRef? Image { get; set; }

    [Media]
    public MediaRefList Gallery { get; set; } = [];
}

// A type whose entries every site shares.
[Collection("notice", Scope = ContentScope.Global)]
public sealed class Notice : ContentItem
{
    [Text(MaxLength = 120), Required]
    public string Title { get; set; } = "";

    [LongText]
    public string? Summary { get; set; }

    [RichText]
    public RichText Body { get; set; } = RichText.Empty;

    [Media]
    public MediaRef? Image { get; set; }
}
