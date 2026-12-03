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
    // site. Those of the core field types (spec 4.6), rich text among them, register here again as they are rebuilt (#3743).
    public static IServiceCollection AddFieldEditors(this IServiceCollection services)
    {
        services.TryAddScoped(provider =>
        {
            var editors = new FieldEditorRegistry();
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
