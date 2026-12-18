using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Rendering;

// A node of rich text, the parameter Node of the component that replaces its type.
public sealed class RichTextNode
{
    internal RichTextNode(string type, JsonElement attributes, bool isInline, RenderFragment children, ImageAsset? image = null)
    {
        Type = type;
        Attributes = attributes;
        IsInline = isInline;
        Children = children;
        Image = image;
    }

    public string Type { get; }

    // The node's attributes as stored, an object; empty when the node has none. A URL in them has not been checked.
    public JsonElement Attributes { get; }

    public bool IsInline { get; }

    // The node's content, rendered as the component would have rendered it; for a media node, its <img>.
    public RenderFragment Children { get; }

    // The image of a media node, from the references the app loaded; null for another node and for media not loaded.
    public ImageAsset? Image { get; }
}
