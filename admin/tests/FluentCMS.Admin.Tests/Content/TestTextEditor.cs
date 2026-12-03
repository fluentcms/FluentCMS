using System.Text.Json.Nodes;
using FluentCMS.Admin.Fields;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FluentCMS.Admin.Tests.Content;

// A plain input for the text fields of the form's tests, which run before the editors of the core field types are rebuilt.
internal sealed class TestTextEditor : FieldEditorBase
{
    private ElementReference element;

    public ElementReference Element => element;

    public override ValueTask FocusAsync() => element.FocusAsync();

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "input");
        builder.AddAttribute(1, "aria-label", Label);
        builder.AddAttribute(2, "value", Value?.GetValue<string>());
        builder.AddAttribute(3, "readonly", ReadOnly);
        builder.AddAttribute(4, "aria-required", Required ? "true" : null);
        builder.AddAttribute(5, "aria-invalid", ErrorText is null ? null : "true");
        builder.AddAttribute(6, "data-error", ErrorText);
        builder.AddAttribute(7, "oninput", EventCallback.Factory.Create<ChangeEventArgs>(this, change => ChangeAsync(change.Value is string text ? JsonValue.Create(text) : null)));
        builder.AddAttribute(8, "onblur", OnBlur);
        builder.AddElementReferenceCapture(9, reference => element = reference);
        builder.CloseElement();
    }
}
