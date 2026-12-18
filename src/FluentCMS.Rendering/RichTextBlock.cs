using System.Text.Json;

namespace FluentCMS.Rendering;

// An inline block of rich text, the parameter Block of the component registered for its type.
public sealed class RichTextBlock
{
    internal RichTextBlock(string type, string? id, JsonElement data, bool isInline)
    {
        Type = type;
        Id = id;
        Data = data;
        IsInline = isInline;
    }

    public string Type { get; }

    public string? Id { get; }

    // The block's data, an object; empty when the block has none.
    public JsonElement Data { get; }

    // Whether the block sits in a line of text rather than between blocks.
    public bool IsInline { get; }
}
