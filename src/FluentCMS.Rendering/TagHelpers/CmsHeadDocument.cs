using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace FluentCMS.Rendering;

// CmsHead writes through HeadContent and PageTitle, which show nothing without a HeadOutlet.
internal sealed class CmsHeadDocument : ComponentBase
{
    [Parameter]
    public Dictionary<string, object?> Head { get; set; } = [];

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<HeadOutlet>(0);
        builder.CloseComponent();
        builder.OpenComponent<CmsHead>(1);
        builder.AddMultipleAttributes(2, Head!);
        builder.CloseComponent();
    }
}
