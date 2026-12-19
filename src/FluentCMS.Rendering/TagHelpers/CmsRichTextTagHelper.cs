using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FluentCMS.Rendering;

// CmsRichText in a Razor page or view.
[HtmlTargetElement("cms-rich-text")]
public sealed class CmsRichTextTagHelper : TagHelper
{
    public JsonElement? Value { get; set; }

    public RichTextOptions? Options { get; set; }

    public ResolvedReferences? References { get; set; }

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = default!;

    public override Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        return output.SetComponentAsync<CmsRichText>(ViewContext, new()
        {
            [nameof(CmsRichText.Value)] = Value,
            [nameof(CmsRichText.Options)] = Options,
            [nameof(CmsRichText.References)] = References,
        });
    }
}
