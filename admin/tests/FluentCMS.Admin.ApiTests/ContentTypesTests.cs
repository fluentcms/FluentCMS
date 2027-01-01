using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Core.Authorization;
using FluentCMS.Plugins.ContentTypes.Admin;
using FluentCMS.Plugins.ContentTypes.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.ApiTests;

// The content types half's calls (ADR 0017) against the server half: its records held to the OpenAPI document, a type made,
// changed, retired and deleted with the plan and the counts its screens show, an export taken back, and the refusal of a
// caller without the permissions.
public sealed class ContentTypesTests
{
    private const string Prefix = "/api/management/v1/";

    private static CancellationToken Token => AdminHost.Token;

    [Fact]
    public async Task TheRecordsOfTheHalfMatchTheOpenApiDocument()
    {
        var document = await OpenApiDocument.ReadAsync();
        var paths = document["paths"]!;
        var records = TypesJsonContext.Default;
        List<string> gaps = [];

        void Check(System.Text.Json.Serialization.Metadata.JsonTypeInfo record, string path, string method, string status = "200") =>
            OpenApiContractTests.Check(record, OpenApiContractTests.Answer(paths, Prefix + path, method, status), $"{path} {method}", document, gaps);

        Check(records.TypeList, "types", "get");
        Check(records.TypeChanged, "types", "post", "201");
        Check(records.TypePlan, "types/plan", "post");
        Check(records.DeletionList, "types/deletions", "get");
        Check(records.TypesImported, "types/import", "post");
        Check(records.TypeDetail, "types/{name}", "get");
        Check(records.TypeChanged, "types/{name}", "patch");
        Check(records.DeletionQueued, "types/{name}", "delete", "202");
        Check(records.TypeChanged, "types/{name}/retire", "post");
        Check(records.TypeChanged, "types/{name}/restore", "post");
        Check(records.TypeChanged, "types/{name}/fields/{id}/retire", "post");
        Check(records.TypeChanged, "types/{name}/fields/{id}/restore", "post");
        Check(records.DeletionQueued, "types/{name}/fields/{id}", "delete", "202");
        Check(records.EntryCount, "types/{name}/entries", "get");
        Check(records.EntryCount, "types/{name}/fields/{id}/entries", "get");
        Check(records.ItemListFieldTypeItem, "schema/field-types", "get");

        gaps.ShouldBeEmpty();
        paths[Prefix + "types/export"]?["get"]?["responses"]?["200"].ShouldNotBeNull();
    }

    [Fact]
    public async Task ATypeIsMadeChangedRetiredAndDeletedAsTheScreensDoIt()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        var api = client.Api;
        var version = (await api.GetTypesAsync(retired: true, Token)).Version;
        static JsonObject Definitions() => Event(Field("title"), Field("city"));

        (await api.PlanAsync(Definitions(), null, null, [], Token)).ShouldSatisfyAllConditions(
            plan => plan.Version.ShouldBe(version),
            plan => plan.Problems.ShouldBeEmpty(),
            plan => plan.Changes.ShouldContain(change => change.Kind == "typeAdded" && change.Type == "event"));
        var created = await api.CreateTypeAsync(version, Definitions(), [], Token);
        (created.Type.Name, created.Type.Kind, created.Type.Origin).ShouldBe(("event", "collection", "runtime"));
        await client.Api.SendAsync(new ApiRequest(HttpMethod.Post, "content/event") { Body = new JsonObject { ["title"] = "Launch", ["city"] = "Oslo" } }, Token);

        // The answer is what the next change is made from: its fields have the ids the server gave.
        var sent = created.Type.Definitions.DeepClone().AsObject();
        var fields = sent["collections"]![0]!["fields"]!.AsArray();
        var city = (string)fields[1]!["id"]!;
        fields[1]!["name"] = "town";
        var renaming = await api.PlanAsync(sent.DeepClone().AsObject(), "event", "collection", [], Token);
        var renamed = renaming.Changes.Single(change => change.Kind == "fieldRenamed");
        (renamed.Field, renamed.FormerName, renamed.FieldId).ShouldBe(("town", "city", city));
        var changed = await api.ChangeTypeAsync("event", "collection", created.Version, sent, [], Token);
        var stale = await Should.ThrowAsync<ApiProblemException>(() => api.ChangeTypeAsync("event", "collection", created.Version, sent.DeepClone().AsObject(), [], Token));
        (stale.Problem.Status, stale.Problem.Code).ShouldBe((409, "FCMS1225"));

        (await api.PlanRetiredAsync("event", "collection", city, retired: true, Token)).Changes.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            change => change.Kind.ShouldBe("fieldRetired"),
            change => change.Entries.ShouldBe(1));
        var retired = await api.SetRetiredAsync("event", "collection", city, retired: true, changed.Version, Token);
        (await api.CountEntriesAsync("event", "collection", city, Token)).ShouldBe(1);
        var queued = await api.DeleteFieldAsync("event", "collection", city, retired.Version, Token);
        queued.JobId.ShouldNotBeNull();
        (await api.GetDeletionsAsync(Token)).Items.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            deletion => (deletion.Type, deletion.FieldId, deletion.JobId).ShouldBe(("event", city, queued.JobId)),
            deletion => deletion.State.ShouldNotBe(Deletion.Failed));

        var hidden = await api.SetRetiredAsync("event", "collection", null, retired: true, queued.Version, Token);
        (await api.GetTypesAsync(retired: true, Token)).Items.Single(type => type.Name == "event").Retired.ShouldBeTrue();
        var unnamed = await Should.ThrowAsync<ApiProblemException>(() => api.DeleteTypeAsync("event", "collection", hidden.Version, null, Token));
        unnamed.Problem.Code.ShouldBe("FCMS1913");
        (await api.DeleteTypeAsync("event", "collection", hidden.Version, "event", Token)).Entries.ShouldBe(1);
        (await api.GetTypeAsync("event", "collection", Token)).Purging.ShouldBeTrue();
    }

    [Fact]
    public async Task AnExportIsImportedAgainAndTheFieldTypesAreRead()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        var api = client.Api;
        var version = (await api.GetTypesAsync(retired: true, Token)).Version;

        var imported = await api.ImportAsync(version, Event(Field("title")), [], Token);
        var file = await api.ExportAsync(Token);
        JsonNode.DeepEquals(imported.Definitions, file).ShouldBeTrue();
        var again = await api.PlanImportAsync(file, [], Token);
        (again.Changes.Count, again.Problems.Count).ShouldBe((0, 0));

        (await api.GetFieldTypesAsync(Token)).Select(type => type.Name).ShouldContain("richText");
        (await api.CountEntriesAsync("event", "collection", null, Token)).ShouldBe(0);
    }

    // The names the builder refuses beside the input are those the server refuses. Every route beside that of a type has one,
    // which the tests of the plugin see to, and "new" is a page of the admin.
    [Fact]
    public async Task TheNamesTheHalfRefusesAreThoseTheServerRefuses()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        List<string> refused = [];
        foreach (var name in (string[])["new", .. await RoutesBesideTypesAsync()])
        {
            var type = Event(Field("title"));
            type["collections"]![0]!["name"] = name;
            var plan = await client.Api.PlanAsync(type, null, null, [], Token);
            plan.Problems.ShouldHaveSingleItem().Code.ShouldBeOneOf("FCMS1206", "FCMS1908");
            refused.Add(name);
        }

        NameRules.OfTypes.ShouldBe(refused, ignoreOrder: true);

        static async Task<IEnumerable<string>> RoutesBesideTypesAsync() => (await OpenApiDocument.ReadAsync())["paths"]!.AsObject()
            .Select(path => path.Key.Split('/'))
            .Where(segments => segments is ["", "api", "management", "v1", "types", var name] && !name.StartsWith('{'))
            .Select(segments => segments[^1]);
    }

    [Fact]
    public async Task ACallerWithoutThePermissionsIsRefusedTheCallsOfTheHalf()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.EditorName);

        foreach (var call in (Func<Task>[])[
            () => client.Api.GetTypesAsync(retired: false, Token),
            () => client.Api.GetDeletionsAsync(Token),
            () => client.Api.ExportAsync(Token),
            () => client.Api.CreateTypeAsync(0, Event(Field("title")), [], Token)])
        {
            (await Should.ThrowAsync<ApiProblemException>(call)).Problem.Status.ShouldBe(403);
        }
    }

    private static JsonObject Event(params JsonObject[] fields) =>
        new() { ["collections"] = new JsonArray(new JsonObject { ["name"] = "event", ["displayName"] = "Events", ["fields"] = new JsonArray([.. fields]) }) };

    private static JsonObject Field(string name) => new() { ["name"] = name, ["type"] = "text" };
}
