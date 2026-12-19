using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Rendering;

internal static class ComponentContent
{
    // Writes the component in place of the element, as the <component> tag helper renders it, so that a component of the
    // app within it gets the services it gets there.
    public static async Task SetComponentAsync<TComponent>(this TagHelperOutput output, ViewContext view, Dictionary<string, object?> parameters)
        where TComponent : IComponent
    {
        var html = view.HttpContext.RequestServices.GetRequiredService<IHtmlHelper>();
        ((IViewContextAware)html).Contextualize(view);

        output.TagName = null;
        output.Content.SetHtmlContent(await html.RenderComponentAsync<TComponent>(RenderMode.Static, parameters.Given()));
    }

    // Razor gives a string attribute an empty string where its expression is null.
    public static string? NullIfEmpty(this string? value) => string.IsNullOrEmpty(value) ? null : value;

    // An attribute the element does not have leaves the component's own default.
    public static Dictionary<string, object?> Given(this Dictionary<string, object?> parameters) =>
        parameters.Where(parameter => parameter.Value is not null).ToDictionary();
}
