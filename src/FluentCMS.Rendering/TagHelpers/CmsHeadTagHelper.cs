using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// CmsHead in a Razor page or view, written where the element is, so it belongs inside <head>.
[HtmlTargetElement("cms-head")]
public sealed class CmsHeadTagHelper : TagHelper
{
    public string? Title { get; set; }

    public string? Description { get; set; }

    public ImageAsset? Image { get; set; }

    public Entry? Entry { get; set; }

    public IEnumerable<Entry>? Translations { get; set; }

    public string? Path { get; set; }

    public string? Locale { get; set; }

    public bool NoIndex { get; set; }

    public string? OpenGraphType { get; set; }

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = default!;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        var head = new Dictionary<string, object?>
        {
            [nameof(CmsHead.Title)] = Title,
            [nameof(CmsHead.Description)] = Description,
            [nameof(CmsHead.Image)] = Image,
            [nameof(CmsHead.Entry)] = Entry,
            [nameof(CmsHead.Translations)] = Translations,
            [nameof(CmsHead.Path)] = Path.NullIfEmpty(),
            [nameof(CmsHead.Locale)] = Locale,
            [nameof(CmsHead.NoIndex)] = NoIndex,
            [nameof(CmsHead.OpenGraphType)] = OpenGraphType.NullIfEmpty(),
        }.Given();

        // A renderer of its own: the view's takes one HeadOutlet for a request, which the app may already have.
        var services = ViewContext.HttpContext.RequestServices;
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<CmsHeadDocument>(ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(CmsHeadDocument.Head)] = head })))
                .ToHtmlString());

        output.TagName = null;
        output.Content.SetHtmlContent(html);
    }
}
