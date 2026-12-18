using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Rendering;

// FluentCms:Rendering:RichText, how CmsRichText writes rich text. A CmsRichText given its own options uses them instead.
public sealed partial class RichTextOptions
{
    private readonly Dictionary<string, Type> blocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Type> nodes = new(StringComparer.Ordinal);

    // The URL schemes a link may have, in place of http, https, mailto and tel; a URL with no scheme is always allowed.
    // The same rule as the host's FluentCms:RichText:LinkSchemes, and a link that fails it keeps its text. A scheme that
    // runs script or reaches local content, such as javascript, is never allowed, here or in options given to one use.
    public IList<string> LinkSchemes { get; } = [];

    // A class for each HTML element the component writes, by element name: p, h1 to h6, ul, ol, li, blockquote, pre, hr,
    // br, a, strong, em, u, s, code (inline code; a code block takes the class of pre), figure and img (of a media node).
    public IDictionary<string, string> Classes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The component of an inline block of a type. It takes the block as its parameter Block, a RichTextBlock; an inline
    // block of a type with no component renders nothing.
    public RichTextOptions Block<TComponent>(string blockType)
        where TComponent : IComponent
    {
        if (blockType is null || !BlockTypePattern().IsMatch(blockType))
        {
            throw new ArgumentException($"'{blockType}' is not a block type; it starts with a letter and has only letters, digits, '-' and '_'.", nameof(blockType));
        }

        Add<TComponent, RichTextBlock>(blocks, blockType, "Block", nameof(blockType));
        return this;
    }

    // A component in place of the built-in rendering of a node type, such as a heading with an anchor. It takes the node
    // as its parameter Node, a RichTextNode, with its rendered children.
    public RichTextOptions Node<TComponent>(string nodeType)
        where TComponent : IComponent
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeType);
        if (nodeType is RichTextWriter.Doc or RichTextWriter.Text or RichTextWriter.InlineBlock)
        {
            throw new ArgumentException($"A component cannot replace '{nodeType}'; give the component of an inline block with Block.", nameof(nodeType));
        }

        Add<TComponent, RichTextNode>(nodes, nodeType, "Node", nameof(nodeType));
        return this;
    }

    internal SafeUrl Links => LinkSchemes.Count == 0 ? SafeUrl.Default : new SafeUrl(LinkSchemes);

    internal Type? BlockComponent(string blockType) => blocks.GetValueOrDefault(blockType);

    internal Type? NodeComponent(string nodeType) => nodes.GetValueOrDefault(nodeType);

    internal string? ClassOf(string element) => Classes.TryGetValue(element, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    // A component without the parameter would fail at its first render, on a page that may be rarely seen.
    private static void Add<TComponent, TParameter>(Dictionary<string, Type> components, string key, string parameter, string argument)
    {
        var property = typeof(TComponent).GetProperty(parameter, BindingFlags.Public | BindingFlags.Instance);
        if (property?.GetCustomAttribute<ParameterAttribute>() is null || !property.PropertyType.IsAssignableFrom(typeof(TParameter)))
        {
            throw new ArgumentException($"{typeof(TComponent).Name} has no [Parameter] {parameter} of type {typeof(TParameter).Name}.", argument);
        }

        if (!components.TryAdd(key, typeof(TComponent)))
        {
            throw new ArgumentException($"'{key}' has a component already.", argument);
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex BlockTypePattern();
}
