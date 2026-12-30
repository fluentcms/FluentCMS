using FluentCMS.Core.Schema;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.DependencyInjection;

internal static class SchemaServiceCollectionExtensions
{
    // The SchemaModel a host registers becomes the one it starts with. Resolving SchemaModel gives the one in force, and in a
    // scope the one in force when the scope first asked. That registration is transient: a scoped one would refuse the root
    // container, which commands and singletons resolve from.
    public static void AddSchemaModel(this IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(SchemaAccessor)))
        {
            return;
        }

        var registered = services.LastOrDefault(IsModel);
        services.RemoveAll<SchemaModel>();
        var current = ServiceDescriptor.Transient(container => container.GetRequiredService<RootServices>().Is(container)
            ? container.GetRequiredService<ISchemaAccessor>().Current
            : container.GetRequiredService<ScopeSchema>().Model);
        services.Add(current);
        services.AddSingleton<RootServices>();
        services.AddScoped<ScopeSchema>();

        services.AddSingleton(container =>
        {
            // A model registered after AddFluentCms is the one the container gives, so it is the one in force for good.
            var late = !ReferenceEquals(services.Last(IsModel), current);
            var initial = late
                ? container.GetRequiredService<SchemaModel>()
                : registered is null
                    ? new SchemaBuilder(container.GetRequiredService<IFieldTypeRegistry>()).Build()
                    : (SchemaModel)(registered.ImplementationInstance ?? registered.ImplementationFactory!(container));
            return new SchemaAccessor(initial, container.GetService<ILogger<SchemaAccessor>>(), replaceable: !late);
        });
        services.AddSingleton<ISchemaAccessor>(container => container.GetRequiredService<SchemaAccessor>());
    }

    // For a service that is built from the model and dear to build: resolving it gives the one of the SchemaModel that the same
    // container gives.
    public static void TryAddPerSchema<T>(this IServiceCollection services, Func<IServiceProvider, SchemaModel, T>? create = null)
        where T : class
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(T)))
        {
            return;
        }

        create ??= static (container, model) => ActivatorUtilities.CreateInstance<T>(container, model);
        services.AddSingleton(container => new PerSchema<T>(container.GetRequiredService<ISchemaAccessor>(), model => create(container, model)));
        services.AddTransient(container => container.GetRequiredService<PerSchema<T>>().Of(container.GetRequiredService<SchemaModel>()));
    }

    private static bool IsModel(ServiceDescriptor descriptor) => descriptor.ServiceType == typeof(SchemaModel) && !descriptor.IsKeyedService;
}
