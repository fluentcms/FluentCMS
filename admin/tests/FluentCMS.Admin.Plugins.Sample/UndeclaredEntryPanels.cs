using FluentCMS.Admin.Plugins;
using Microsoft.AspNetCore.Components.Rendering;

namespace FluentCMS.Admin.Plugins.Sample;

// Entry panels that the tests of the form name in a manifest of their own; they declare none, so the sample's manifest does
// not list them.

// Throws once its entry is published, so that a test sees it work first.
public sealed class ThrowingPanel : EntryPanelBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder) =>
        builder.AddMarkupContent(0, Status == "published" ? throw new InvalidOperationException("The panel broke.") : "<p>It holds for now.</p>");

    protected override Task OnInitializedAsync() => SummaryChanged.InvokeAsync(new EntryPanelSummary("Fragile", "It holds for now.") { Icon = "no-such-icon" });
}

// Shows every parameter it is given, with a button that raises Changed.
public sealed class ParametersPanel : EntryPanelBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "parameters");
        builder.AddContent(2, $"{Type.Name} {EntryId:D} {ContentLocale ?? "-"} v{Version} {Status}{(HasUnsavedChanges ? " unsaved" : "")}");
        builder.CloseElement();
        builder.OpenElement(3, "button");
        builder.AddAttribute(4, "class", "changed");
        builder.AddAttribute(5, "onclick", Changed);
        builder.CloseElement();
    }
}
