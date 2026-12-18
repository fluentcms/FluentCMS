using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// The page's side of the admin's fluentcms-preview protocol, version 2: a custom element and its script, written while a
// preview is active. Put it in the page that shows the draft. It names the entry and the admin's origin, never the token.
public sealed class PreviewBridge : ComponentBase
{
    internal const string Script = "_content/FluentCMS.Rendering/preview-bridge.js";

    [Inject]
    private IPreviewContext Preview { get; set; } = default!;

    [Inject]
    private IOptions<RenderingOptions> Options { get; set; } = default!;

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (Preview.Entry is not { } entry || Options.Value.Preview.AdminOrigin is not { } adminOrigin)
        {
            return;
        }

        builder.OpenElement(0, "fluentcms-preview");
        builder.AddAttribute(1, "data-admin-origin", adminOrigin);
        builder.AddAttribute(2, "data-type", entry.Type);
        builder.AddAttribute(3, "data-id", entry.Id.ToString("D"));
        builder.AddAttribute(4, "data-locale", entry.Locale);
        builder.CloseElement();

        builder.OpenElement(5, "script");
        builder.AddAttribute(6, "type", "module");
        builder.AddAttribute(7, "src", Assets[Script]);
        builder.CloseElement();
    }
}
