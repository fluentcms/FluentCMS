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
    public void TheModelOfTheStartIsNoChange()
    {
        var accessor = new SchemaAccessor(First);
        var version = accessor.Version;
        var called = 0;
        using var registration = accessor.OnChange(_ => called++);

        accessor.Begin(Second);

        accessor.Current.ShouldBeSameAs(Second);
        accessor.Version.ShouldBe(version);
        called.ShouldBe(0);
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

    [Fact]
    public void AListenerCannotReplaceTheSchema()
    {
        var accessor = new SchemaAccessor(First);
        List<SchemaModel> heard = [];
        InvalidOperationException? refused = null;
        using var nesting = accessor.OnChange(_ => refused = Should.Throw<InvalidOperationException>(() => accessor.Swap(Third)));
        using var other = accessor.OnChange(heard.Add);
        var version = accessor.Version;

        accessor.Swap(Second);

        refused.ShouldNotBeNull().Message.ShouldContain("cannot replace the schema");
        accessor.Current.ShouldBeSameAs(Second);
        accessor.Version.ShouldBe(version + 1);
        heard.ShouldBe([Second]);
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
    public void AScopeKeepsTheModelInForceWhenItFirstAsked()
    {
        using var container = Container(services => services.AddSingleton(First));
        using var asked = container.CreateScope();
        using var opened = container.CreateScope();
        var built = asked.ServiceProvider.GetRequiredService<Built>();

        container.GetRequiredService<SchemaAccessor>().Swap(Second);

        built.Schema.ShouldBeSameAs(First);
        asked.ServiceProvider.GetRequiredService<SchemaModel>().ShouldBeSameAs(First);
        asked.ServiceProvider.GetRequiredService<Scoped>().Schema.ShouldBeSameAs(First);
        asked.ServiceProvider.GetRequiredService<Built>().ShouldBeSameAs(built);

        // One that a scope is the first to ask for is given the root, and so the model in force.
        asked.ServiceProvider.GetRequiredService<Singleton>().Schema.ShouldBeSameAs(Second);

        opened.ServiceProvider.GetRequiredService<SchemaModel>().ShouldBeSameAs(Second);
        opened.ServiceProvider.GetRequiredService<Built>().Schema.ShouldBeSameAs(Second);
        container.GetRequiredService<Built>().Schema.ShouldBeSameAs(Second);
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
