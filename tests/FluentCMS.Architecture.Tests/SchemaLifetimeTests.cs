using System.Reflection;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Data.Sqlite;
using FluentCMS.Plugins;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Architecture.Tests;

// The schema of a running host can be replaced (ADR 0017, section 3), and a singleton keeps the SchemaModel it was made with.
public class SchemaLifetimeTests
{
    // Holds the model in force, the one the host starts with first.
    private const string Holder = "FluentCMS.Core.Schema.SchemaAccessor";

    [Fact]
    public void NoSingletonTakesTheSchemaModelOrWhatIsBuiltFromIt()
    {
        var services = Services();

        Keeping(services).ShouldBe(
            [Holder],
            "A singleton keeps the schema it was made with, so it takes ISchemaAccessor and reads Current in each operation. These do not");
    }

    [Fact]
    public void TheRuleFindsEverySingletonThatKeepsAModel()
    {
        var services = Services();
        services.AddSingleton<Keeps>();
        services.AddSingleton<IKept>(new KeepsBehindAnInterface(null!));
        services.AddSingleton(_ => new KeepsFromAFactory(null!));
        services.AddTransient<Transient>();
        services.AddSingleton<KeepsATransient>();
        services.AddScoped<Allowed>();
        services.AddSingleton<Follows>();

        Keeping(services).ShouldBe(
            [Holder, .. new[] { typeof(Keeps), typeof(KeepsBehindAnInterface), typeof(KeepsFromAFactory), typeof(KeepsATransient) }.Select(type => type.FullName)],
            ignoreOrder: true);
    }

    // Core with every plugin that this project references.
    private static ServiceCollection Services()
    {
        var plugins = ContentTableReaches.SourceAssemblies().Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IPlugin)))
            .ToList();
        plugins.Count.ShouldBeGreaterThanOrEqualTo(8);

        var add = typeof(FluentCmsBuilder).GetMethod(nameof(FluentCmsBuilder.AddPlugin))!;
        var services = new ServiceCollection();
        services.AddFluentCms(cms =>
        {
            cms.UseSqlite("Data Source=:memory:");
            foreach (var plugin in plugins)
            {
                add.MakeGenericMethod(plugin).Invoke(cms, [null]);
            }
        });
        return services;
    }

    private static List<string> Keeping(ServiceCollection services) =>
        [.. services
            .Where(descriptor => descriptor is { Lifetime: ServiceLifetime.Singleton, IsKeyedService: false })
            .Select(Made)
            .Where(type => type.FullName is not null && Takes(services, type, []))
            .Select(type => type.FullName!)
            .Distinct(StringComparer.Ordinal)];

    // A factory is known by the type it says it returns.
    private static Type Made(ServiceDescriptor descriptor) =>
        descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType() ?? descriptor.ImplementationFactory!.Method.ReturnType;

    // A transient service is made for the singleton that takes it, and lives as long.
    private static bool Takes(ServiceCollection services, Type type, HashSet<Type> seen) =>
        seen.Add(type) && type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Any(taken => taken == typeof(SchemaModel)
                || services.Any(descriptor => descriptor is { Lifetime: ServiceLifetime.Transient, IsKeyedService: false }
                    && descriptor.ServiceType == taken
                    && Takes(services, Made(descriptor), seen)));

    private interface IKept;

    private sealed class Keeps(SchemaModel schema)
    {
        public SchemaModel Schema => schema;
    }

    private sealed class KeepsBehindAnInterface(SchemaModel schema) : IKept
    {
        public SchemaModel Schema => schema;
    }

    private sealed class KeepsFromAFactory(SchemaModel schema)
    {
        public SchemaModel Schema => schema;
    }

    private sealed class Transient(SchemaModel schema)
    {
        public SchemaModel Schema => schema;
    }

    private sealed class KeepsATransient(Transient transient)
    {
        public Transient Transient => transient;
    }

    private sealed class Allowed(SchemaModel schema)
    {
        public SchemaModel Schema => schema;
    }

    private sealed class Follows(ISchemaAccessor schemas)
    {
        public ISchemaAccessor Schemas => schemas;
    }
}
