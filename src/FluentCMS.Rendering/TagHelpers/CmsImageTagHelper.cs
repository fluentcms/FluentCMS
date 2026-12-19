using System.Net;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace FluentCMS.Rendering;

// CmsImage in a Razor page or view. Any attribute it does not list is written on the <img>.
[HtmlTargetElement("cms-img")]
public sealed class CmsImageTagHelper : TagHelper
{
    public ImageAsset? Image { get; set; }

    public string? Sizes { get; set; }

    public string? Alt { get; set; }

    public string? Preset { get; set; }

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = default!;

    public override Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var attributes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in output.Attributes)
        {
            attributes[attribute.Name] = ValueOf(attribute);
        }

        return output.SetComponentAsync<CmsImage>(ViewContext, new()
        {
            [nameof(CmsImage.Image)] = Image,
            [nameof(CmsImage.Sizes)] = Sizes.NullIfEmpty(),
            [nameof(CmsImage.Alt)] = Alt,
            [nameof(CmsImage.Preset)] = Preset,
            [nameof(CmsImage.Attributes)] = attributes,
        });
    }

    // Razor hands over an attribute that is not bound as encoded content, and the component encodes what it is given.
    private static object ValueOf(TagHelperAttribute attribute)
    {
        if (attribute.ValueStyle == HtmlAttributeValueStyle.Minimized)
        {
            return true;
        }

        if (attribute.Value is not IHtmlContent content)
        {
            return attribute.Value;
        }

        using var writer = new StringWriter();
        content.WriteTo(writer, HtmlEncoder.Default);
        return WebUtility.HtmlDecode(writer.ToString());
    }
}
