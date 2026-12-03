using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Lists;
using FluentCMS.Admin.Pickers;
using FluentCMS.Admin.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FluentCMS.Admin.Fields;

internal static class FieldServiceCollectionExtensions
{
    // The editors and list cells of the app's admin halves, which load on first use. Scoped, as they are gated by the shell's
    // site. The list cells of the core field types are here; their editors (spec 4.6) register here again as they are rebuilt
    // (#3743). Rich text's loads with its assembly, the first time a form has a rich text field.
    public static IServiceCollection AddFieldEditors(this IServiceCollection services)
    {
        services.TryAddScoped(provider =>
        {
            var editors = new FieldEditorRegistry();
            if (provider.GetService<IAdminAssemblyLoader>() is { } loader)
            {
                editors.AddLazy(RichTextEditorLoader.FieldType, () => true, cancellationToken => RichTextEditorLoader.LoadAsync(loader, cancellationToken));
            }

            provider.GetService<AdminPlugins>()?.Declare(editors);
            return editors;
        });
        services.TryAddScoped<PreviewInterop>();
        services.TryAddScoped<BulkProgressService>();
        services.TryAddScoped<IBulkProgressService>(provider => provider.GetRequiredService<BulkProgressService>());
        services.TryAddScoped<BulkRunner>();
        services.TryAddScoped<FieldActionOffers>();
        services.TryAddScoped(provider =>
        {
            var cells = new ListCellRegistry();
            cells.Add<TextValueListCell>("text");
            cells.Add<TextValueListCell>("longText");
            cells.Add<TextValueListCell>("slug");
            cells.Add<TextValueListCell>("email");
            cells.Add<TextValueListCell>("url");
            cells.Add<NumberListCell>("integer");
            cells.Add<NumberListCell>("decimal");
            cells.Add<BooleanListCell>("boolean");
            cells.Add<DateListCell>("date");
            cells.Add<DateTimeListCell>("dateTime");
            cells.Add<SelectListCell>("select");
            cells.Add<JsonListCell>("json");
            cells.Add<RelationListCell>("relation");
            provider.GetService<AdminPlugins>()?.Declare(cells);
            return cells;
        });
        services.TryAddScoped(provider =>
        {
            var filters = new ListFilterRegistry();
            provider.GetService<AdminPlugins>()?.Declare(filters);
            return filters;
        });
        return services;
    }
}
