using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// The page's side of the admin's fluentcms-preview protocol, version 2: a custom element and its script, written on the
// page at the draft's own path while a preview is active, so that the admin hears "ready" only from a page that shows the
// draft. It names the entry and the admin's origin, never the token.
public sealed class PreviewBridge : ComponentBase
{
    internal const string Script = "_content/FluentCMS.Rendering/preview-bridge.js";

    private PreviewEntry? shown;

    [Inject]
    private IPreviewContext Preview { get; set; } = default!;

    [Inject]
    private IOptions<RenderingOptions> Options { get; set; } = default!;

    [Inject]
    private IHttpContextAccessor Accessor { get; set; } = default!;

    // The draft's path is read once a request and shared with the page's ReadDraftAsync, wherever the bridge stands. A host
    // that fails the read leaves the bridge out rather than failing the page.
    protected override async Task OnInitializedAsync()
    {
        if (Preview.Entry is not { } entry || Options.Value.Preview.AdminOrigin is null)
        {
            return;
        }

        if (Preview is not PreviewContext context)
        {
            shown = entry;
            return;
        }

        var cancellationToken = Accessor.HttpContext?.RequestAborted ?? CancellationToken.None;
        try
        {
            shown = await context.IsDraftPageAsync(cancellationToken) ? entry : null;
        }
        catch (Exception exception) when (exception is FluentCmsProblemException or HttpRequestException or JsonException or NotSupportedException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            shown = null;
        }
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (shown is not { } entry || Options.Value.Preview.AdminOrigin is not { } adminOrigin)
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
