using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FluentCMS.Rendering;

// Walks stored rich text into the render tree, element for element as core's HtmlRenderer writes it, so that both stay in
// step (the shared documents of the tests). Text and attributes go through the render tree, which encodes them; nothing
// the document holds is written as markup. An entry link gets its href and a media node its image from the references
// the app loaded; without them a link keeps its text and a media node renders nothing.
internal sealed partial class RichTextWriter(RichTextOptions options, ResolvedReferences? references)
{
    public const string Doc = "doc";
    public const string Text = "text";
    public const string InlineBlock = "inlineBlock";
    public const string Media = "media";
    public const string EntryLink = "entryLink";

    // Core's JsonDepth.Max: a stored value is no deeper, so a node deeper than that is not content and renders nothing,
    // which also keeps a document parsed with a raised MaxDepth from overflowing the stack.
    public const int MaxDepth = 128;

    private const string Paragraph = "paragraph";
    private const string Heading = "heading";
    private const string BulletList = "bulletList";
    private const string OrderedList = "orderedList";
    private const string ListItem = "listItem";
    private const string Blockquote = "blockquote";
    private const string CodeBlock = "codeBlock";
    private const string HorizontalRule = "horizontalRule";
    private const string HardBreak = "hardBreak";

    private static readonly HashSet<string> knownNodes =
    [
        Doc, Paragraph, Heading, BulletList, OrderedList, ListItem, Blockquote, CodeBlock, HorizontalRule, HardBreak, Text, Media, InlineBlock,
    ];

    private static readonly JsonElement emptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    // Built for each writer, so a change to LinkSchemes after a render is honoured.
    private readonly SafeUrl links = options.Links;
    private int depth;

    public void Write(RenderTreeBuilder builder, JsonElement document)
    {
        if (document.ValueKind == JsonValueKind.Object)
        {
            Blocks(builder, Content(document));
        }
    }

    private void Blocks(RenderTreeBuilder builder, List<JsonElement> nodes)
    {
        for (var index = 0; index < nodes.Count; index++)
        {
            if (index > 0)
            {
                builder.AddMarkupContent(0, "\n");
            }

            Block(builder, nodes[index]);
        }
    }

    private void Block(RenderTreeBuilder builder, JsonElement node) => Nested(() => WriteBlock(builder, node));

    private void WriteBlock(RenderTreeBuilder builder, JsonElement node)
    {
        var type = TypeOf(node);
        if (Custom(builder, node, type, inline: false))
        {
            return;
        }

        switch (type)
        {
            case Paragraph:
                Open(builder, "p");
                Inlines(builder, Content(node));
                builder.CloseElement();
                break;
            case Heading when HeadingLevel(node) is { } level:
                Open(builder, $"h{level}");
                Inlines(builder, Content(node));
                builder.CloseElement();
                break;
            case BulletList:
                Open(builder, "ul");
                Wrapped(builder, Content(node));
                builder.CloseElement();
                break;
            case OrderedList:
                builder.OpenElement(1, "ol");
                if (ListStart(node) is var start && start != 1)
                {
                    builder.AddAttribute(2, "start", start.ToString(CultureInfo.InvariantCulture));
                }

                Class(builder, "ol");
                Wrapped(builder, Content(node));
                builder.CloseElement();
                break;
            case ListItem:
                Open(builder, "li");
                Blocks(builder, Content(node));
                builder.CloseElement();
                break;
            case Blockquote:
                Open(builder, "blockquote");
                Wrapped(builder, Content(node));
                builder.CloseElement();
                break;
            case CodeBlock:
                WriteCodeBlock(builder, node);
                break;
            case HorizontalRule:
                Open(builder, "hr");
                builder.CloseElement();
                break;
            case Media when ImageOf(node) is { } image:
                Open(builder, "figure");
                WriteImage(builder, node, image);
                builder.CloseElement();
                break;
            case var _ when !knownNodes.Contains(type) || type == Heading:
                UnknownChildren(builder, node, inline: false);
                break;
        }
    }

    // core's Wrap: a container's blocks on lines of their own.
    private void Wrapped(RenderTreeBuilder builder, List<JsonElement> nodes)
    {
        if (nodes.Count > 0)
        {
            builder.AddMarkupContent(3, "\n");
            Blocks(builder, nodes);
            builder.AddMarkupContent(4, "\n");
        }
    }

    private void WriteCodeBlock(RenderTreeBuilder builder, JsonElement node)
    {
        var code = new StringBuilder();
        foreach (var child in Content(node))
        {
            if (TypeOf(child) == Text && String(child, "text") is { } text)
            {
                code.Append(text);
            }
        }

        Open(builder, "pre");
        builder.OpenElement(5, "code");
        if (String(Attributes(node), "language") is { } language && LanguagePattern().IsMatch(language))
        {
            builder.AddAttribute(6, "class", $"language-{language}");
        }

        builder.AddContent(7, code.ToString());
        builder.CloseElement();
        builder.CloseElement();
    }

    // The marks of a run stay open over the nodes that share them, in core's order, so that the elements nest as core's do.
    private void Inlines(RenderTreeBuilder builder, List<JsonElement> nodes)
    {
        List<(JsonElement Mark, bool Opened)> open = [];
        foreach (var node in nodes)
        {
            var marks = Marks(node);
            var keep = 0;
            while (keep < open.Count && keep < marks.Count && SameMark(open[keep].Mark, marks[keep]))
            {
                keep++;
            }

            for (var index = open.Count - 1; index >= keep; index--)
            {
                if (open[index].Opened)
                {
                    builder.CloseElement();
                }
            }

            open.RemoveRange(keep, open.Count - keep);
            for (var index = keep; index < marks.Count; index++)
            {
                open.Add((marks[index], OpenMark(builder, marks[index])));
            }

            Inline(builder, node);
        }

        for (var index = open.Count - 1; index >= 0; index--)
        {
            if (open[index].Opened)
            {
                builder.CloseElement();
            }
        }
    }

    private void Inline(RenderTreeBuilder builder, JsonElement node) => Nested(() => WriteInline(builder, node));

    private void WriteInline(RenderTreeBuilder builder, JsonElement node)
    {
        var type = TypeOf(node);
        if (type == Text)
        {
            if (String(node, "text") is { } text)
            {
                builder.AddContent(8, text);
            }

            return;
        }

        if (Custom(builder, node, type, inline: true))
        {
            return;
        }

        if (type == HardBreak)
        {
            Open(builder, "br");
            builder.CloseElement();
        }
        else if (type == Media && ImageOf(node) is { } image)
        {
            WriteImage(builder, node, image);
        }
        else if (!knownNodes.Contains(type))
        {
            UnknownChildren(builder, node, inline: true);
        }
    }

    private void Nested(Action write)
    {
        if (depth >= MaxDepth)
        {
            return;
        }

        depth++;
        try
        {
            write();
        }
        finally
        {
            depth--;
        }
    }

    // core's <img> of a media node, drawn by CmsImage from the loaded asset with its srcset: the node's alt, else the asset's.
    private void WriteImage(RenderTreeBuilder builder, JsonElement node, ImageAsset image)
    {
        var attributes = Attributes(node);
        builder.OpenComponent<CmsImage>(24);
        builder.AddComponentParameter(25, nameof(CmsImage.Image), image);
        if (String(attributes, "alt") is { Length: > 0 } alt)
        {
            builder.AddComponentParameter(26, nameof(CmsImage.Alt), alt);
        }

        if (String(attributes, "title") is { Length: > 0 } title)
        {
            builder.AddComponentParameter(27, "title", title);
        }

        builder.AddComponentParameter(28, "data-media-id", IdOf(attributes, "mediaId")!.Value.ToString());
        if (options.ClassOf("img") is { } value)
        {
            builder.AddComponentParameter(29, "class", value);
        }

        builder.CloseComponent();
    }

    private ImageAsset? ImageOf(JsonElement node) =>
        references is not null && IdOf(Attributes(node), "mediaId") is { } id ? references.ImageOf(id) : null;

    // A node of a type this version does not know, from a newer host, renders its children.
    private void UnknownChildren(RenderTreeBuilder builder, JsonElement node, bool inline)
    {
        var content = Content(node);
        if (inline || content.Any(child => TypeOf(child) is Text or HardBreak))
        {
            Inlines(builder, content);
        }
        else
        {
            Blocks(builder, content);
        }
    }

    private bool OpenMark(RenderTreeBuilder builder, JsonElement mark)
    {
        var element = TypeOf(mark) switch
        {
            "bold" => "strong",
            "italic" => "em",
            "underline" => "u",
            "strike" => "s",
            "code" => "code",
            "link" => "a",
            EntryLink => "entry",
            _ => null,
        };

        var attributes = Attributes(mark);
        switch (element)
        {
            case null:
                return false;
            case "a":
                if (String(attributes, "href") is not { } href || !links.IsSafe(href))
                {
                    return false;
                }

                builder.OpenElement(9, "a");
                builder.AddAttribute(10, "href", href.Trim());
                if (String(attributes, "title") is { Length: > 0 } title)
                {
                    builder.AddAttribute(11, "title", title);
                }

                if (String(attributes, "target") == "_blank")
                {
                    builder.AddAttribute(12, "target", "_blank");
                    builder.AddAttribute(13, "rel", "noopener noreferrer");
                }

                Class(builder, "a");
                return true;
            case "entry":
                builder.OpenElement(14, "a");
                var entryType = String(attributes, "entryType");
                var entryId = IdOf(attributes, "entryId");
                if (entryType is not null && entryId is { } id && references?.PathOf(entryType, id) is { } path && links.IsSafe(path))
                {
                    builder.AddAttribute(30, "href", path);
                }

                if (entryType is not null)
                {
                    builder.AddAttribute(15, "data-entry-type", entryType);
                }

                if (entryId is { } normalised)
                {
                    builder.AddAttribute(16, "data-entry-id", normalised.ToString());
                }

                Class(builder, "a");
                return true;
            default:
                Open(builder, element);
                return true;
        }
    }

    private bool Custom(RenderTreeBuilder builder, JsonElement node, string type, bool inline)
    {
        if (type == InlineBlock)
        {
            var attributes = Attributes(node);
            if (String(attributes, "blockType") is { } blockType && options.BlockComponent(blockType) is { } block)
            {
                var data = attributes.TryGetProperty("data", out var value) && value.ValueKind == JsonValueKind.Object ? value : emptyObject;
                builder.OpenComponent(17, block);
                builder.AddComponentParameter(18, "Block", new RichTextBlock(blockType, String(attributes, "id"), data, inline));
                builder.CloseComponent();
            }

            return true;
        }

        if (options.NodeComponent(type) is not { } component)
        {
            return false;
        }

        // The children render when the component does, after this walk, so they continue at this node's depth.
        var at = depth;
        void Rendered(RenderTreeBuilder children)
        {
            var outer = depth;
            depth = at;
            try
            {
                Children(children, node, type, inline);
            }
            finally
            {
                depth = outer;
            }
        }

        builder.OpenComponent(19, component);
        builder.AddComponentParameter(20, "Node", new RichTextNode(type, Attributes(node), inline, Rendered, type == Media ? ImageOf(node) : null));
        builder.CloseComponent();
        return true;
    }

    // What the built-in rendering of a node writes inside its element, for a component that replaces it.
    private void Children(RenderTreeBuilder builder, JsonElement node, string type, bool inline)
    {
        switch (type)
        {
            case Paragraph or Heading:
                Inlines(builder, Content(node));
                break;
            case BulletList or OrderedList or ListItem or Blockquote:
                Blocks(builder, Content(node));
                break;
            case CodeBlock:
                builder.AddContent(21, string.Concat(Content(node).Select(child => String(child, "text"))));
                break;
            case Media when ImageOf(node) is { } image:
                WriteImage(builder, node, image);
                break;
            case var _ when !knownNodes.Contains(type):
                UnknownChildren(builder, node, inline);
                break;
        }
    }

    private void Open(RenderTreeBuilder builder, string element)
    {
        builder.OpenElement(22, element);
        Class(builder, element);
    }

    private void Class(RenderTreeBuilder builder, string element)
    {
        if (options.ClassOf(element) is { } value)
        {
            builder.AddAttribute(23, "class", value);
        }
    }

    internal static List<JsonElement> Content(JsonElement node) =>
        node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? [.. content.EnumerateArray().Where(child => child.ValueKind == JsonValueKind.Object)]
            : [];

    internal static List<JsonElement> Marks(JsonElement node) =>
        node.TryGetProperty("marks", out var marks) && marks.ValueKind == JsonValueKind.Array
            ? [.. marks.EnumerateArray().Where(mark => mark.ValueKind == JsonValueKind.Object).OrderBy(Rank)]
            : [];

    private static int Rank(JsonElement mark) =>
        TypeOf(mark) switch
        {
            "link" => 0,
            "entryLink" => 1,
            "bold" => 2,
            "italic" => 3,
            "underline" => 4,
            "strike" => 5,
            _ => 6,
        };

    private static bool SameMark(JsonElement left, JsonElement right)
    {
        if (TypeOf(left) != TypeOf(right))
        {
            return false;
        }

        var leftAttributes = Attributes(left).EnumerateObject().ToList();
        var rightAttributes = Attributes(right);
        return leftAttributes.Count == rightAttributes.EnumerateObject().Count()
            && leftAttributes.All(attribute => rightAttributes.TryGetProperty(attribute.Name, out var other) && other.GetRawText() == attribute.Value.GetRawText());
    }

    internal static string TypeOf(JsonElement node) => String(node, "type") ?? "";

    internal static JsonElement Attributes(JsonElement node) =>
        node.TryGetProperty("attrs", out var attributes) && attributes.ValueKind == JsonValueKind.Object ? attributes : emptyObject;

    internal static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // An id as core stores it, a GUID in its 36-character form; the value written back is in core's lower case.
    internal static Guid? IdOf(JsonElement attributes, string name) =>
        String(attributes, name) is { } text && Guid.TryParseExact(text, "D", out var id) ? id : null;

    private static int? HeadingLevel(JsonElement node) =>
        Attributes(node).TryGetProperty("level", out var level) && level.ValueKind == JsonValueKind.Number
            && level.TryGetInt32(out var value) && value is >= 1 and <= 6
            ? value
            : null;

    private static int ListStart(JsonElement node) =>
        Attributes(node).TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Number && start.TryGetInt32(out var value)
            ? value
            : 1;

    [GeneratedRegex("^[A-Za-z0-9_+#.-]+$")]
    private static partial Regex LanguagePattern();
}
