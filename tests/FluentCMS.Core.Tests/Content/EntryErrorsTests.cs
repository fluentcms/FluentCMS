using System.Text.Json.Nodes;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Tests.Content.Validation;
using FluentCMS.Schema;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Content;

public class EntryErrorsTests
{
    private static readonly SchemaModel Model = ValidationFixtures.Model(type => type.Field("title", "text").Field("note", "text"));

    private static List<ValidationError> ForPublish(IReadOnlyList<ValidationError> errors, string note)
    {
        var type = Model.FindContentType("thing")!;
        var operation = ValidationFixtures.Operation;
        List<EffectiveGrant> grants = [new("content.thing.read", new PermissionConstraints { Fields = ["title"] }, null)];
        var permissions = new EffectivePermissions(operation, grants, new RowRuleRegistry(Model, new ContentQueryOptions(), []));
        return new EntryErrors(Model, type, permissions, new AccessTarget(operation.Site, operation.Locale)).ForPublish(errors, new JsonObject { ["note"] = note });
    }

    // The mark of the rule tells it, so neither another message of the rule nor the same message of another one changes that.
    [Fact]
    public async Task ATextWithTheCharacterU0000IsToldApartByTheRuleAndNotByItsMessage()
    {
        var found = await ValidationFixtures.ValidateAsync(Model, "thing", new() { ["note"] = "a\0b" }, ValidationMode.Publish);

        var error = found.Errors.ShouldHaveSingleItem();

        error.Path.ShouldBe("note");
        ForPublish([error with { Message = "In other words." }], "a\0b").ShouldBe([EntryErrors.UnreadableNul]);
        ForPublish([new ValidationError("note", error.Code, error.Message)], "ab").ShouldBe([EntryErrors.UnreadableValue]);
    }

    [Fact]
    public async Task TheErrorOfSuchATextEqualsAPlainOneWithTheSamePathCodeAndMessage()
    {
        var found = await ValidationFixtures.ValidateAsync(Model, "thing", new() { ["note"] = "a\0b" }, ValidationMode.Publish);
        var error = found.Errors.ShouldHaveSingleItem();

        var plain = new ValidationError(error.Path, error.Code, error.Message);

        error.ShouldBe(plain);
        plain.ShouldBe(error);
        error.GetHashCode().ShouldBe(plain.GetHashCode());
        error.ToString().ShouldBe(plain.ToString());
        error.ShouldNotBe(plain with { Path = "title" });
        error.ShouldNotBe(plain with { Code = "FCMS0000" });
        error.ShouldNotBe(plain with { Message = "In other words." });
    }
}
