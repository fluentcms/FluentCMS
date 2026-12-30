using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Schema;

public class SchemaAccessorTests
{
    private static readonly SchemaModel First = Model("first");
    private static readonly SchemaModel Second = Model("second");
    private static readonly SchemaModel Third = Model("third");

    [Fact]
    public void ASwapReplacesTheModelAndRaisesTheVersion()
    {
        var accessor = new SchemaAccessor(First);
        var version = accessor.Version;
        accessor.Current.ShouldBeSameAs(First);

        accessor.Swap(Second);

        accessor.Current.ShouldBeSameAs(Second);
        accessor.Version.ShouldBeGreaterThan(version);
    }

    [Fact]
    public void AListenerIsCalledOncePerSwapUntilItsRegistrationEnds()
    {
        var accessor = new SchemaAccessor(First);
        List<(SchemaModel Model, SchemaModel Current, long Version)> heard = [];
        var registration = accessor.OnChange(model => heard.Add((model, accessor.Current, accessor.Version)));
        heard.ShouldBeEmpty();

        accessor.Swap(Second);
        accessor.Swap(Third);
        registration.Dispose();
        accessor.Swap(First);

        heard.Select(item => item.Model).ShouldBe([Second, Third]);
        heard.ShouldAllBe(item => ReferenceEquals(item.Model, item.Current));
        heard[1].Version.ShouldBeGreaterThan(heard[0].Version);
    }

    [Fact]
    public void AListenerThatThrowsKeepsNeitherTheSwapNorTheOthers()
    {
        var accessor = new SchemaAccessor(First);
        var called = 0;
        using var failing = accessor.OnChange(_ => throw new InvalidOperationException("no"));
        using var other = accessor.OnChange(_ => called++);

        accessor.Swap(Second);

        accessor.Current.ShouldBeSameAs(Second);
        called.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheContainerGivesTheModelInForce(bool built)
    {
        using var container = Container(services => _ = built ? services.AddSingleton(_ => First) : services.AddSingleton(First));
        using var before = container.CreateScope();
        container.GetRequiredService<SchemaModel>().ShouldBeSameAs(First);
        before.ServiceProvider.GetRequiredService<SchemaModel>().ShouldBeSameAs(First);
        var held = container.GetRequiredService<Singleton>();
        var made = before.ServiceProvider.GetRequiredService<Scoped>();

        container.GetRequiredService<SchemaAccessor>().Swap(Second);

        using var after = container.CreateScope();
        container.GetRequiredService<ISchemaAccessor>().Current.ShouldBeSameAs(Second);
        container.GetRequiredService<SchemaModel>().ShouldBeSameAs(Second);
        after.ServiceProvider.GetRequiredService<Scoped>().Schema.ShouldBeSameAs(Second);
        made.Schema.ShouldBeSameAs(First);
        container.GetRequiredService<Singleton>().ShouldBeSameAs(held);
        held.Schema.ShouldBeSameAs(First);
    }

    [Fact]
    public void AHostWithoutAModelStartsWithAnEmptyOne()
    {
        using var container = Container(_ => { });

        container.GetRequiredService<SchemaModel>().ContentTypes.ShouldBeEmpty();
    }

    [Fact]
    public void AModelRegisteredAfterCoreIsInForceAndCannotBeReplaced()
    {
        using var container = Container(services => services.AddSingleton(First), services => services.AddSingleton(Second));

        container.GetRequiredService<SchemaModel>().ShouldBeSameAs(Second);
        var accessor = container.GetRequiredService<SchemaAccessor>();
        accessor.Current.ShouldBeSameAs(Second);
        Should.Throw<InvalidOperationException>(() => accessor.Swap(Third));
        accessor.Current.ShouldBeSameAs(Second);
    }

    [Fact]
    public void WhatIsBuiltFromAModelIsBuiltOncePerModel()
    {
        using var container = Container(services => services.AddSingleton(First));
        var first = container.GetRequiredService<Built>();
        container.GetRequiredService<Built>().ShouldBeSameAs(first);

        container.GetRequiredService<SchemaAccessor>().Swap(Second);

        var second = container.GetRequiredService<Built>();
        second.Schema.ShouldBeSameAs(Second);
        container.GetRequiredService<Built>().ShouldBeSameAs(second);
    }

    private static ServiceProvider Container(Action<IServiceCollection> before, Action<IServiceCollection>? after = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFieldTypeRegistry>(new FieldTypeRegistry([]));
        before(services);
        services.AddSchemaModel();
        services.TryAddPerSchema<Built>();
        services.AddScoped<Scoped>();
        services.AddSingleton<Singleton>();
        after?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static SchemaModel Model(string name) => new SchemaBuilder().AddCollection(name, type => type.Field("title", FieldTypeNames.Text)).Build();

    private sealed record Built(SchemaModel Schema);

    private sealed record Scoped(SchemaModel Schema);

    private sealed record Singleton(SchemaModel Schema);
}
