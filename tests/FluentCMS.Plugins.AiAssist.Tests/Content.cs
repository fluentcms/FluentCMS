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

// A type whose images are all below its own fields: in a component, a repeated one, blocks and inline blocks, as deep as a
// schema nests.
[Collection("brochure")]
public sealed class Brochure : ContentItem
{
    [Text, Required]
    public string Title { get; set; } = "";

    [LongText]
    public string? Summary { get; set; }

    [Component]
    public Card Cover { get; set; } = new();

    [Component]
    public List<Card> Cards { get; set; } = [];

    [Blocks(typeof(Panel))]
    public BlockList Sections { get; set; } = [];

    [RichText(Blocks = [typeof(Panel)])]
    public RichText Body { get; set; } = RichText.Empty;
}

[Component]
public sealed class Card
{
    [Media]
    public MediaRef? Image { get; set; }

    [Media]
    public MediaRefList Images { get; set; } = [];

    [RichText]
    public RichText Text { get; set; } = RichText.Empty;

    [Json]
    public System.Text.Json.Nodes.JsonNode? Data { get; set; }

    [Component]
    public Caption Caption { get; set; } = new();

    [Component]
    public List<Caption> Captions { get; set; } = [];
}

[Component]
public sealed class Caption
{
    [Media]
    public MediaRef? Logo { get; set; }

    [RichText]
    public RichText Note { get; set; } = RichText.Empty;
}

[Block("panel")]
public sealed class Panel
{
    [Media]
    public MediaRef? Image { get; set; }

    [RichText]
    public RichText Note { get; set; } = RichText.Empty;

    [Component]
    public Card Card { get; set; } = new();
}
