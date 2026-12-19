using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// Renders a rich text value as the Delivery API returns it, the stored JSON document, with the app's rich text options
// or those given to this use. A null value, as a generated class has for an empty field, renders nothing. It needs no
// HttpContext, so it renders in any render mode.
public sealed class CmsRichText : ComponentBase
{
    [Inject]
    private IOptions<RenderingOptions> Rendering { get; set; } = default!;

    [Parameter]
    public JsonElement? Value { get; set; }

    // Options for this use instead of the app's FluentCms:Rendering:RichText.
    [Parameter]
    public RichTextOptions? Options { get; set; }

    // The paths of its entry links and the images of its media nodes, from RichTextLoader. Without them an entry link keeps
    // its text and a media node renders nothing.
    [Parameter]
    public ResolvedReferences? References { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (Value is { } value)
        {
            new RichTextWriter(Options ?? Rendering.Value.RichText, References).Write(builder, value);
        }
    }
}
