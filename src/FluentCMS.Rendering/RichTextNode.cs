using System.Text.Json;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Rendering;

// A node of rich text, the parameter Node of the component that replaces its type.
public sealed class RichTextNode
{
    internal RichTextNode(string type, JsonElement attributes, bool isInline, RenderFragment children)
    {
        Type = type;
        Attributes = attributes;
        IsInline = isInline;
        Children = children;
    }

    public string Type { get; }

    // The node's attributes as stored, an object; empty when the node has none. A URL in them has not been checked.
    public JsonElement Attributes { get; }

    public bool IsInline { get; }

    // The node's content, rendered as the component would have rendered it.
    public RenderFragment Children { get; }
}
