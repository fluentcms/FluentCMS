using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FluentCMS.Admin.Authentication;

// The layout of the callback of the sign-in: the page alone, outside the shell, as the gate's pages are.
internal sealed class SignInLayout : LayoutComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, Body);
}
