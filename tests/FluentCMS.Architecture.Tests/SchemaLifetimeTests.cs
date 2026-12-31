using System.Reflection;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Data.Sqlite;
using FluentCMS.Plugins;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace FluentCMS.Architecture.Tests;

// The schema of a running host can be replaced (ADR 0017, section 3), and a singleton keeps the SchemaModel it was made with.
public class SchemaLifetimeTests
{
    // Holds the model in force, the one the host starts with first.
    private const string Holder = "FluentCMS.Core.Schema.SchemaAccessor";

    // Transient services that IOptions<T>, a singleton, keeps the outcome of.
    private static readonly Type[] OptionsServices = [typeof(IConfigureOptions<>), typeof(IPostConfigureOptions<>), typeof(IValidateOptions<>)];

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
        services.AddSingleton<KeepsEveryTransient>();
        services.AddKeyedSingleton<KeepsByKey>("key");
        services.AddScoped<Allowed>();
        services.AddSingleton<Follows>();

        Keeping(services).ShouldBe(
            [Holder, .. new[] { typeof(Keeps), typeof(KeepsBehindAnInterface), typeof(KeepsFromAFactory), typeof(KeepsATransient), typeof(KeepsEveryTransient), typeof(KeepsByKey) }.Select(type => type.FullName)],
            ignoreOrder: true);
    }

    // What the constructors do not show: a factory that says it returns an interface, what a factory resolves for itself, a
    // keyed service, and a validator of options, which lives as long as the options. Each singleton is made, and the one that
    // is being made when a SchemaModel is resolved has taken it.
    [Fact]
    public async Task NoSingletonResolvesTheSchemaModelWhileItIsMade()
    {
        var (made, failed) = await MadeWithAModelAsync(_ => { });

        failed.ShouldBeEmpty();
        made.ShouldBe([Holder]);
    }

    [Fact]
    public async Task MakingTheSingletonsFindsWhatTheConstructorsDoNotShow()
    {
        var (made, failed) = await MadeWithAModelAsync(services =>
        {
            services.AddSingleton<IKept>(provider => new KeepsBehindAnInterface(provider.GetRequiredService<SchemaModel>()));
            services.AddTransient<IHeld>(provider => new Held(provider.GetRequiredService<SchemaModel>()));
            services.AddSingleton<KeepsWhatAFactoryHides>();
            services.AddTransient<Transient>();
            services.AddSingleton<KeepsEveryTransient>();
            services.AddKeyedSingleton<Keeps>("key");
            services.AddOptions<Checked>().Validate<SchemaModel>((_, _) => true);
            services.AddSingleton<Follows>();
            services.AddScoped<Allowed>();
        });

        failed.ShouldBeEmpty();
        made.ShouldBe(
            [Holder, typeof(IKept).ToString(), typeof(KeepsWhatAFactoryHides).FullName, typeof(KeepsEveryTransient).FullName, typeof(Keeps).FullName, typeof(IValidateOptions<Checked>).ToString()],
            ignoreOrder: true);
    }

    // The singletons that a SchemaModel was resolved for, and those that could not be made.
    private static async Task<(List<string> Made, List<string> Failed)> MadeWithAModelAsync(Action<IServiceCollection> add)
    {
        var builder = WebApplication.CreateBuilder();
        HashSet<ServiceDescriptor> own = [.. builder.Services];
        AddEverything(builder.Services);
        add(builder.Services);

        HashSet<string> keeping = new(StringComparer.Ordinal);
        Stack<string> making = new();
        var held = builder.Services.Where(descriptor => !own.Contains(descriptor) && LivesOn(descriptor)).ToList();
        foreach (var descriptor in held)
        {
            builder.Services[builder.Services.IndexOf(descriptor)] = Watched(descriptor, making);
        }

        SchemaModel? model = null;
        builder.Services.AddTransient(provider =>
        {
            if (making.TryPeek(out var name))
            {
                keeping.Add(name);
            }

            return model ??= new SchemaBuilder(provider.GetRequiredService<IFieldTypeRegistry>()).Build();
        });

        List<string> failed = [];
        await using var services = builder.Services.BuildServiceProvider();
        foreach (var (type, key) in held.Select(descriptor => (descriptor.ServiceType, descriptor.ServiceKey)).Distinct())
        {
            try
            {
                _ = key is null ? services.GetServices(type).Count() : services.GetKeyedServices(type, key).Count();
            }
            catch (Exception exception)
            {
                making.Clear();
                failed.Add($"{type}: {exception.Message}");
            }
        }

        return ([.. keeping], failed);
    }

    // An open generic has no one type to make, and an instance is there already, which the constructors tell of.
    private static bool LivesOn(ServiceDescriptor descriptor)
    {
        if (descriptor.ServiceType.IsGenericTypeDefinition || (descriptor.IsKeyedService ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance) is not null)
        {
            return false;
        }

        return descriptor.Lifetime == ServiceLifetime.Singleton
            || (descriptor.ServiceType.IsGenericType && OptionsServices.Contains(descriptor.ServiceType.GetGenericTypeDefinition()));
    }

    private static ServiceDescriptor Watched(ServiceDescriptor descriptor, Stack<string> making)
    {
        var type = descriptor.IsKeyedService ? descriptor.KeyedImplementationType : descriptor.ImplementationType;
        var name = type?.FullName ?? (Made(descriptor) is { IsInterface: false } returned && returned != typeof(object) ? returned.FullName! : descriptor.ServiceType.ToString());
        return new ServiceDescriptor(descriptor.ServiceType, descriptor.ServiceKey, (provider, key) =>
        {
            making.Push(name);
            try
            {
                return type is not null
                    ? ActivatorUtilities.CreateInstance(provider, type, TakesItsKey(type) ? [key!] : [])
                    : descriptor.IsKeyedService
                        ? descriptor.KeyedImplementationFactory!(provider, key)
                        : descriptor.ImplementationFactory!(provider);
            }
            finally
            {
                making.TryPop(out _);
            }
        }, descriptor.Lifetime);
    }

    private static bool TakesItsKey(Type type) => type.GetConstructors()
        .SelectMany(constructor => constructor.GetParameters())
        .Any(parameter => parameter.IsDefined(typeof(ServiceKeyAttribute)));

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        AddEverything(services);
        return services;
    }

    // Core with every plugin that this project references.
    private static void AddEverything(IServiceCollection services)
    {
        var plugins = ContentTableReaches.SourceAssemblies().Select(Assembly.LoadFrom)
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IPlugin)))
            .ToList();
        plugins.Count.ShouldBeGreaterThanOrEqualTo(8);

        var add = typeof(FluentCmsBuilder).GetMethod(nameof(FluentCmsBuilder.AddPlugin))!;
        services.AddFluentCms(cms =>
        {
            cms.UseSqlite("Data Source=:memory:");
            foreach (var plugin in plugins)
            {
                add.MakeGenericMethod(plugin).Invoke(cms, [null]);
            }
        });
    }

    private static List<string> Keeping(ServiceCollection services) =>
        [.. services
            .Where(descriptor => descriptor.Lifetime == ServiceLifetime.Singleton)
            .Select(Made)
            .Where(type => type.FullName is not null && Takes(services, type, []))
            .Select(type => type.FullName!)
            .Distinct(StringComparer.Ordinal)];

    // A factory is known by the type it says it returns.
    private static Type Made(ServiceDescriptor descriptor) =>
        descriptor.IsKeyedService
            ? descriptor.KeyedImplementationType ?? descriptor.KeyedImplementationInstance?.GetType() ?? descriptor.KeyedImplementationFactory!.Method.ReturnType
            : descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType() ?? descriptor.ImplementationFactory!.Method.ReturnType;

    // A transient service is made for the singleton that takes it, and lives as long.
    private static bool Takes(ServiceCollection services, Type type, HashSet<Type> seen) =>
        seen.Add(type) && type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Select(taken => taken.IsGenericType && taken.GetGenericTypeDefinition() == typeof(IEnumerable<>) ? taken.GetGenericArguments()[0] : taken)
            .Any(taken => taken == typeof(SchemaModel)
                || services.Any(descriptor => descriptor is { Lifetime: ServiceLifetime.Transient, IsKeyedService: false }
                    && descriptor.ServiceType == taken
                    && Takes(services, Made(descriptor), seen)));

    private interface IKept;

    private interface IHeld;

    private sealed class Checked;

    private sealed class Held(SchemaModel schema) : IHeld
    {
        public SchemaModel Schema => schema;
    }

    private sealed class KeepsWhatAFactoryHides(IHeld held)
    {
        public IHeld Held => held;
    }

    private sealed class KeepsEveryTransient(IEnumerable<Transient> transients)
    {
        public IReadOnlyList<Transient> Transients { get; } = [.. transients];
    }

    private sealed class KeepsByKey(SchemaModel schema)
    {
        public SchemaModel Schema => schema;
    }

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
