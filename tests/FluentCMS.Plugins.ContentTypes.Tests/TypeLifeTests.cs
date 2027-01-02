using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.ContentTypes.Tests.TypesHost;

namespace FluentCMS.Plugins.ContentTypes.Tests;

// The endpoints over the life of a type: made, used, changed, retired, restored and deleted for good.
public sealed class TypeLifeTests : IAsyncDisposable
{
    private const string Event = """{ "name": "event", "displayName": "Events", "fields": [{ "name": "title", "type": "text", "required": true }, { "name": "place", "type": "text", "indexed": true }] }""";

    private readonly TypesHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task ATypeIsCreatedAndItsEntriesArePublishedAndReadWithoutARestart()
    {
        using var admin = await _host.AdminAsync();
        var before = (await GetAsync(admin, "types")).Schema;

        var created = await PostAsync(admin, "types", Save(0, Event));

        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        created.Body!["version"]!.GetValue<long>().ShouldBe(1);
        created.Body["changes"]!.AsArray().ShouldHaveSingleItem()!["kind"]!.GetValue<string>().ShouldBe("typeAdded");
        var type = created.Body["type"]!;
        Definitions.IsId(type["id"]!.GetValue<string>()).ShouldBeTrue();
        Fields(type).ShouldAllBe(field => Definitions.IsId(field["id"]!.GetValue<string>()));

        // The answer of the change names the schema it made, so a client sees that its own copy is old.
        created.Schema.ShouldNotBeNull().ShouldNotBe(before);
        (await GetAsync(admin, "types")).Schema.ShouldBe(created.Schema);

        var id = await EntryAsync(admin, "event", """{ "title": "Launch", "place": "Lisbon" }""", publish: true);
        (await GetAsync(admin, $"content/event/{id}")).Ok()["title"]!.GetValue<string>().ShouldBe("Launch");

        await _host.Host.CreateRoleAsync("event-reader", ["content.event.read"], Token);
        using var delivery = _host.Host.AsKey(await _host.Host.CreateApiKeyAsync(ApiKeyClass.Delivery, "event-reader", cancellationToken: Token));
        var read = await ReadAsync(await delivery.GetAsync(new Uri($"/api/delivery/v1/event/{id}", UriKind.Relative), Token));
        read.Ok()["title"]!.GetValue<string>().ShouldBe("Launch");
    }

    // The endpoints of the plugin stand before such a type at /types/{name} alone, where the export and the deletions stay.
    [Theory]
    [InlineData("export", "collections")]
    [InlineData("deletions", "items")]
    public async Task ATypeInCodeWithTheNameOfAnEndpointWorksAndIsReadAtItsDetail(string name, string answer)
    {
        await using var host = new TypesHost(host: new FluentCmsTestHost().WithContentTypes<Shipment>().WithContentTypes<Removal>());
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }""");

        var id = await EntryAsync(admin, name, """{ "title": "First" }""", publish: true);
        (await GetAsync(admin, $"content/{name}/{id}")).Ok()["title"]!.GetValue<string>().ShouldBe("First");
        (await GetAsync(admin, $"content/{name}")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!["id"]!.GetValue<Guid>().ShouldBe(id);
        (await GetAsync(admin, $"schema/types/{name}")).Ok()["name"]!.GetValue<string>().ShouldBe(name);
        await host.Host.CreateRoleAsync("reader", [$"content.{name}.read"], Token);
        using var delivery = host.Host.AsKey(await host.Host.CreateApiKeyAsync(ApiKeyClass.Delivery, "reader", cancellationToken: Token));
        (await ReadAsync(await delivery.GetAsync(new Uri($"/api/delivery/v1/{name}/{id}", UriKind.Relative), Token))).Ok()["title"]!.GetValue<string>().ShouldBe("First");

        var detail = (await GetAsync(admin, $"types/{name}/detail")).Ok();
        (detail["name"]!.GetValue<string>(), detail["kind"]!.GetValue<string>(), detail["origin"]!.GetValue<string>()).ShouldBe((name, "collection", "host"));
        Fields(detail).ShouldHaveSingleItem()["name"]!.GetValue<string>().ShouldBe("title");
        (await GetAsync(admin, "types")).Ok()["items"]!.AsArray().Select(type => type!["name"]!.GetValue<string>()).ShouldContain(name);

        var fixedRoute = (await GetAsync(admin, $"types/{name}")).Ok();
        fixedRoute["name"].ShouldBeNull();
        fixedRoute[answer].ShouldNotBeNull();
    }

    // Both addresses answer the same for any other type, with its kind and its retired state.
    [Fact]
    public async Task TheDetailOfATypeIsWhatItsOwnAddressAnswers()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""", "blocks");
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""", "components");

        (await GetAsync(admin, "types/quote/detail")).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.AmbiguousName);
        (await PostAsync(admin, "types/quote/retire?kind=block", Version(await VersionAsync(admin)))).Ok();
        (await GetAsync(admin, "types/quote/detail?kind=block")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.TypeNotFound);
        foreach (var query in (string[])["?kind=component", "?kind=block&retired=true"])
        {
            var detail = (await GetAsync(admin, $"types/quote/detail{query}")).Ok();
            JsonNode.DeepEquals(detail, (await GetAsync(admin, $"types/quote{query}")).Ok()).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task ATypeSaysWhatHoldsItHowManyEntriesItHasAndWhatIsLeftOfTheLimits()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""", "blocks");
        await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "body", "type": "blocks", "blocks": ["quote"] }, { "name": "after", "type": "relation", "target": "event" }] }""");
        await EntryAsync(admin, "event", """{ "title": "One", "body": [{ "type": "quote", "text": "a" }] }""", publish: true);
        await EntryAsync(admin, "event", """{ "title": "Two" }""");
        var gone = await EntryAsync(admin, "event", """{ "title": "Three" }""");
        ((int)(await DeleteAsync(admin, $"content/event/{gone}")).Status).ShouldBeLessThan(300);

        var type = (await GetAsync(admin, "types/event")).Ok();
        type["entries"]!["total"]!.GetValue<long>().ShouldBe(3);
        type["entries"]!["site"]!.ToJsonString().ShouldBe("""{"published":1,"drafts":1,"trash":1}""");
        type["usedBy"]!.AsArray().ShouldHaveSingleItem()!["field"]!.GetValue<string>().ShouldBe("after");
        type["limits"]!["types"]!.ToJsonString().ShouldBe("""{"used":2,"max":100}""");
        type["limits"]!["fields"]!["used"]!.GetValue<int>().ShouldBe(3);
        type["updatedBy"].ShouldNotBeNull();

        var items = (await GetAsync(admin, "types")).Ok()["items"]!.AsArray();
        var quote = items.Single(item => item!["name"]!.GetValue<string>() == "quote")!;
        (quote["heldBy"]!.GetValue<int>(), quote["entries"]).ShouldBe((1, null));
        items.Single(item => item!["name"]!.GetValue<string>() == "event")!["entries"]!.GetValue<long>().ShouldBe(3);
        (await GetAsync(admin, "types/quote")).Ok()["entries"]!["total"]!.GetValue<long>().ShouldBe(1);
        (await PatchAsync(admin, "types/quote", Save(2, """{ "name": "quote", "fields": [{ "name": "by", "type": "text" }] }""", "blocks"))).Ok()["type"]!["entries"].ShouldBeNull();
        items.Single(item => item!["name"]!.GetValue<string>() == "article")!["origin"]!.GetValue<string>().ShouldBe("host");

        (await GetAsync(admin, "types/event/entries")).Ok()["entries"]!.GetValue<long>().ShouldBe(3);
        (await GetAsync(admin, $"types/event/fields/{FieldId(type, "body")}/entries")).Ok()["entries"]!.GetValue<long>().ShouldBe(1);
    }

    [Fact]
    public async Task ATypeOfTheHostIsReadInTheFormOfTheSchemaFileAndNotChanged()
    {
        using var admin = await _host.AdminAsync();
        var snapshot = (await GetAsync(admin, "schema/snapshot")).Ok();

        foreach (var (name, group) in new[] { ("article", "collections"), ("seo", "components") })
        {
            var expected = snapshot[group]!.AsArray().Single(type => type!["name"]!.GetValue<string>() == name)!;
            var type = (await GetAsync(admin, $"types/{name}")).Ok();
            JsonNode.DeepEquals(type["definitions"]![group]![0], expected).ShouldBeTrue(type["definitions"]!.ToJsonString() + Environment.NewLine + expected.ToJsonString());
        }

        (await PatchAsync(admin, "types/article", Save(0, """{ "name": "article", "fields": [] }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.DefinedInCode);
        (await PostAsync(admin, "types/article/retire", Version(0))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.DefinedInCode);
        (await DeleteAsync(admin, "types/article?version=0")).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.DefinedInCode);
        (await PostAsync(admin, "types", Save(0, """{ "name": "article", "fields": [{ "name": "a", "type": "text" }] }"""))).Refused(HttpStatusCode.BadRequest, SchemaErrorCodes.NameOfHostType);
    }

    [Fact]
    public async Task ATypeSaysWhichOfItsFieldsHaveAnIndexThatIsBeingBuilt()
    {
        using var admin = await _host.AdminAsync();
        var type = (await CreateAsync(admin, Event))["type"]!;
        type["building"]!.AsArray().ShouldBeEmpty();
        await EntryAsync(admin, "event", """{ "title": "Launch" }""");
        var title = FieldId(type, "title");

        var changed = (await PatchAsync(admin, "types/event", Save(1, $$"""{ "name": "event", "fields": [{ "id": "{{title}}", "name": "title", "type": "text", "required": true, "unique": true }] }"""))).Ok();
        changed["type"]!["building"]!.AsArray().ShouldHaveSingleItem()!.GetValue<string>().ShouldBe(title);
        (await GetAsync(admin, "types/event")).Ok()["building"]!.AsArray().ShouldHaveSingleItem()!.GetValue<string>().ShouldBe(title);

        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        (await GetAsync(admin, "types/event")).Ok()["building"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task OneSaveChangesTheTypeAndItsFieldsAsThePlanSaid()
    {
        using var admin = await _host.AdminAsync();
        var type = (await CreateAsync(admin, Event))["type"]!;
        await EntryAsync(admin, "event", """{ "title": "Launch" }""");
        var place = FieldId(type, "place");
        var body = Save(1, $$"""{ "name": "event", "displayName": "Occasions", "fields": [{ "id": "{{place}}", "name": "venue", "type": "text", "required": true }, { "name": "seats", "type": "integer" }] }""");

        var planned = body.DeepClone();
        planned["name"] = "event";
        planned["kind"] = "collection";
        var plan = (await PostAsync(admin, "types/plan", planned)).Ok();
        plan["version"]!.GetValue<long>().ShouldBe(1);
        plan["problems"]!.AsArray().ShouldBeEmpty();
        plan["changes"]!.AsArray().Single(change => change!["property"]?.GetValue<string>() == "required")!["entries"]!.GetValue<long>().ShouldBe(1);
        (await VersionAsync(admin)).ShouldBe(1);

        var changed = (await PatchAsync(admin, "types/event", body)).Ok();

        changed["version"]!.GetValue<long>().ShouldBe(2);
        Kinds(changed).ShouldBe(Kinds(plan));
        Fields(changed["type"]!).Select(field => field["name"]!.GetValue<string>()).ShouldBe(["title", "venue", "seats"], ignoreOrder: true);
        FieldId(changed["type"]!, "venue").ShouldBe(place);

        // The same again changes nothing.
        body["version"] = 2;
        (await PatchAsync(admin, "types/event", body)).Ok()["version"]!.GetValue<long>().ShouldBe(2);
        (await _host.ActivityAsync(admin)).Count(item => item["action"]!.GetValue<string>() == "type.changed").ShouldBe(1);
    }

    [Fact]
    public async Task OneFieldIsAddedAndChangedByItsId()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);

        var added = (await PostAsync(admin, "types/event/fields", Field(1, """{ "name": "seats", "type": "integer" }"""))).Ok();
        Fields(added["type"]!).Select(field => field["name"]!.GetValue<string>()).ShouldBe(["title", "place", "seats"]);
        var seats = FieldId(added["type"]!, "seats");

        var changed = (await PatchAsync(admin, $"types/event/fields/{seats}", Field(2, """{ "name": "places", "type": "integer", "minimum": 1 }"""))).Ok();
        Fields(changed["type"]!).Select(field => field["name"]!.GetValue<string>()).ShouldBe(["title", "place", "places"]);
        FieldId(changed["type"]!, "places").ShouldBe(seats);

        (await PostAsync(admin, "types/event/fields", Field(3, """{ "name": "Title", "type": "text" }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameTaken);
        (await PostAsync(admin, "types/event/fields", Field(3, """{ "name": "name", "type": "text", "formerNames": ["title"] }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameTaken);
        (await PostAsync(admin, "types/event/fields", Field(3, $$"""{ "id": "{{seats}}", "name": "x", "type": "integer" }"""))).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.IdNotAccepted);
        (await PatchAsync(admin, "types/event/fields/abcdefgh", Field(3, """{ "name": "x", "type": "text" }"""))).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);
        (await PatchAsync(admin, $"types/event/fields/{seats}", Field(3, """{ "id": "abcdefgh", "name": "x", "type": "text" }"""))).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.IdNotAccepted);
        (await PostAsync(admin, "types/event/fields", new JsonObject { ["version"] = 3 })).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.InvalidDefinitions);
    }

    [Fact]
    public async Task AFieldIsRetiredRestoredAndDeletedForGood()
    {
        using var admin = await _host.AdminAsync();
        var place = FieldId((await CreateAsync(admin, Event))["type"]!, "place");
        var entry = await EntryAsync(admin, "event", """{ "title": "Launch", "place": "Lisbon" }""");

        (await DeleteAsync(admin, $"types/event/fields/{place}?version=1")).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.NotRetired);
        var plan = (await PostAsync(admin, "types/plan", new JsonObject { ["name"] = "event", ["fieldId"] = place, ["retired"] = true })).Ok();
        plan["changes"]!.AsArray().ShouldHaveSingleItem()!["entries"]!.GetValue<long>().ShouldBe(1);
        var retired = (await PostAsync(admin, $"types/event/fields/{place}/retire", Version(1))).Ok();
        retired["changes"]!.AsArray().ShouldHaveSingleItem()!["kind"]!.GetValue<string>().ShouldBe("fieldRetired");
        (await GetAsync(admin, $"content/event/{entry}")).Ok().AsObject().ContainsKey("place").ShouldBeFalse();
        Fields((await GetAsync(admin, "types/event")).Ok()).Count.ShouldBe(1);
        Fields((await GetAsync(admin, "types/event?retired=true")).Ok()).Count.ShouldBe(2);

        (await PostAsync(admin, $"types/event/fields/{place}/restore", Version(2))).Ok();
        (await GetAsync(admin, $"content/event/{entry}")).Ok()["place"]!.GetValue<string>().ShouldBe("Lisbon");

        (await PostAsync(admin, $"types/event/fields/{place}/retire", Version(3))).Ok();
        var deleted = await DeleteAsync(admin, $"types/event/fields/{place}?version=4");
        deleted.Status.ShouldBe(HttpStatusCode.Accepted);
        (deleted.Body!["entries"]!.GetValue<long>(), deleted.Body["name"]!.GetValue<string>()).ShouldBe((1, "place"));
        var again = await DeleteAsync(admin, $"types/event/fields/{place}?version=5");
        again.Status.ShouldBe(HttpStatusCode.Accepted);
        JsonNode.DeepEquals(again.Body, deleted.Body).ShouldBeTrue(again.Body!.ToJsonString());
        var waiting = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(waiting).ShouldBe(("event", "place", "waiting"));
        waiting["jobId"]!.GetValue<Guid>().ShouldBe(deleted.Body["jobId"]!.GetValue<Guid>());
        waiting["by"].ShouldNotBeNull();
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));

        // One that has ended is not queued again, and stays in the list as done for a day.
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=5")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
        await ShouldLeaveTheListAsync(admin);
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=5")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);

        Fields((await GetAsync(admin, "types/event?retired=true")).Ok()).Count.ShouldBe(1);
        (await _host.ActivityAsync(admin)).Select(item => item["action"]!.GetValue<string>()).Order(StringComparer.Ordinal)
            .ShouldBe(["type.created", "type.field_deleted", "type.field_restored", "type.field_retired", "type.field_retired"]);
    }

    [Fact]
    public async Task ATypeIsRetiredRestoredAndDeletedForGoodWithItsEntries()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);
        await EntryAsync(admin, "event", """{ "title": "Launch" }""");

        (await PostAsync(admin, "types/event/retire", Version(1))).Ok()["type"]!["retired"]!.GetValue<bool>().ShouldBeTrue();
        (await GetAsync(admin, "content/event")).Status.ShouldBe(HttpStatusCode.NotFound);
        (await GetAsync(admin, "types/event")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.TypeNotFound);
        (await GetAsync(admin, "types/event?retired=true")).Ok()["entries"]!["total"]!.GetValue<long>().ShouldBe(1);
        (await PatchAsync(admin, "types/event", Save(2, """{ "name": "event", "displayName": "x", "fields": [] }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.TypeRetired);

        var plan = (await PostAsync(admin, "types/plan", new JsonObject { ["name"] = "event", ["retired"] = false })).Ok()["changes"]!.AsArray().ShouldHaveSingleItem()!;
        (plan["kind"]!.GetValue<string>(), plan["entries"]!.GetValue<long>()).ShouldBe(("typeRestored", 1));
        (await PostAsync(admin, "types/event/restore", Version(2))).Ok();
        (await GetAsync(admin, "content/event")).Ok()["items"]!.AsArray().Count.ShouldBe(1);
        (await DeleteAsync(admin, "types/event?version=3&confirm=event")).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.NotRetired);

        (await PostAsync(admin, "types/event/retire", Version(3))).Ok();
        (await DeleteAsync(admin, "types/event?version=4")).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.ConfirmationMissing);
        (await DeleteAsync(admin, "types/event?version=4&confirm=Event")).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.ConfirmationMissing);
        var deleted = await DeleteAsync(admin, "types/event?version=4&confirm=event");
        deleted.Status.ShouldBe(HttpStatusCode.Accepted, deleted.Body?.ToJsonString());

        // Until the job has ended nothing else is done to it, and it is not exported.
        (await DeleteAsync(admin, "types/event?version=5&confirm=event")).Ok()["jobId"]!.GetValue<Guid>().ShouldBe(deleted.Body!["jobId"]!.GetValue<Guid>());
        (await PostAsync(admin, "types/event/restore", Version(5))).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.BeingDeleted);
        (await PostAsync(admin, "types", Save(5, Event))).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.BeingDeleted);
        (await GetAsync(admin, "types/export")).Ok().ToJsonString().ShouldBe("{}");
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", null, "waiting"));
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));

        (await GetAsync(admin, "types/event?retired=true")).Status.ShouldBe(HttpStatusCode.NotFound);
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", null, "done"));
        await ShouldLeaveTheListAsync(admin);
        var row = (await _host.ActivityAsync(admin)).Single(item => item["action"]!.GetValue<string>() == "type.deleted");
        row["details"]!["entries"]!.GetValue<string>().ShouldBe("1");
        row["details"]!["version"]!.GetValue<string>().ShouldBe("5");
    }

    [Fact]
    public async Task ADeletionThatAHookStopsIsToldApartFromAnotherAndIsStartedAgain()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }""");
        await EntryAsync(admin, "event", """{ "title": "Launch" }""");
        (await PostAsync(admin, "types/event/retire", Version(2))).Ok();
        (await PostAsync(admin, "types/talk/retire", Version(3))).Ok();
        (await DeleteAsync(admin, "types/event?version=4&confirm=event")).Ok();
        _host.Refusal.On = true;
        await RunUntilStoppedAsync();
        (await DeleteAsync(admin, "types/talk?version=5")).Ok();

        var stopped = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray();
        stopped.Select(item => Shown(item!)).ShouldBe([("event", null, "failed"), ("talk", null, "waiting")]);
        stopped[0]!["error"]!.GetValue<string>().ShouldContain("1 entries");

        // Retried from the list of jobs, it does not stay failed.
        _host.Refusal.On = false;
        ((int)(await PostAsync(admin, $"jobs/{stopped[0]!["jobId"]}/retry")).Status).ShouldBeLessThan(300);
        (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().Select(item => Shown(item!)).ShouldBe([("event", null, "waiting"), ("talk", null, "waiting")]);
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));

        (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().Select(item => Shown(item!)).ShouldBe([("event", null, "done"), ("talk", null, "done")]);
        await ShouldLeaveTheListAsync(admin);
    }

    [Fact]
    public async Task AStoppedDeletionIsAskedForAgain()
    {
        using var admin = await _host.AdminAsync();
        var place = FieldId((await CreateAsync(admin, Event))["type"]!, "place");
        await EntryAsync(admin, "event", """{ "title": "Launch", "place": "Lisbon" }""");
        (await PostAsync(admin, $"types/event/fields/{place}/retire", Version(1))).Ok();
        var first = (await DeleteAsync(admin, $"types/event/fields/{place}?version=2")).Ok();
        await _host.StopJobAsync(first["jobId"]!.GetValue<Guid>(), "The database went away.");

        var stopped = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(stopped).ShouldBe(("event", "place", "failed"));
        (stopped["fieldId"]!.GetValue<string>(), stopped["error"]!.GetValue<string>()).ShouldBe((place, "The database went away."));
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }""");
        (await DeleteAsync(admin, $"types/talk/fields/{place}?version=4")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);

        var second = (await DeleteAsync(admin, $"types/event/fields/{place}?version=4")).Ok();
        second["jobId"]!.GetValue<Guid>().ShouldNotBe(first["jobId"]!.GetValue<Guid>());
        (second["name"]!.GetValue<string>(), second["entries"]!.GetValue<long>()).ShouldBe(("place", 1));
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "waiting"));
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));

        // Its first job is still on the list of failed ones, and says nothing of the deletion any more.
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
        await ShouldLeaveTheListAsync(admin);
        (await _host.ActivityAsync(admin)).Count(item => item["action"]!.GetValue<string>() == "type.field_deleted").ShouldBe(2);
    }

    // The retention removes the job of a deletion that nobody looked at, and a failed job later than a succeeded one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeletedFieldIsDoneOnceItsSucceededJobIsRemoved(bool askedAgain)
    {
        using var admin = await _host.AdminAsync();
        var place = FieldId((await CreateAsync(admin, Event))["type"]!, "place");
        await EntryAsync(admin, "event", """{ "title": "Launch", "place": "Lisbon" }""");
        (await PostAsync(admin, $"types/event/fields/{place}/retire", Version(1))).Ok();
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=2")).Ok();
        if (askedAgain)
        {
            await CancelJobAsync(admin);
            (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Ok();
        }

        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        await _host.RemoveJobsAsync(JobStatus.Succeeded);

        (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);
        var item = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(item).ShouldBe(("event", "place", "done"));
        item["error"].ShouldBeNull();
        await ShouldLeaveTheListAsync(admin);
    }

    [Fact]
    public async Task ADeletionOfAFieldThatFailedStaysFailedOnceItsJobIsRemoved()
    {
        using var admin = await _host.AdminAsync();
        var place = await DeletedPlaceAsync(admin);
        await CancelJobAsync(admin);
        await _host.RemoveJobsAsync(JobStatus.DeadLettered);

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "failed"));
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Ok();
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "waiting"));
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
    }

    // When it was asked for again, its second job stays on the list of failed ones, also once the retention has removed the first.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ADeletionOfAFieldIsDoneOnceItsFailedJobIsRetriedFromTheListOfJobs(bool askedAgain, bool isRemoved)
    {
        using var admin = await _host.AdminAsync();
        var place = await DeletedPlaceAsync(admin);
        var first = (await GetAsync(admin, "types/deletions")).Ok()["items"]![0]!["jobId"];
        await CancelJobAsync(admin);
        if (askedAgain)
        {
            (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Ok();
            await CancelJobAsync(admin);
        }

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "failed"));
        (await PostAsync(admin, $"jobs/{first}/retry")).Ok();
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        if (isRemoved)
        {
            await _host.RemoveJobsAsync(JobStatus.Succeeded);
        }

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
        await ShouldLeaveTheListAsync(admin);
    }

    [Fact]
    public async Task ADeletionOfAFieldWhoseJobWasRemovedByHandHasFailedWhileValuesAreLeft()
    {
        using var admin = await _host.AdminAsync();
        var place = await DeletedPlaceAsync(admin);
        await _host.RemoveJobsAsync(JobStatus.Pending);

        var item = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(item).ShouldBe(("event", "place", "failed"));
        item["error"]!.GetValue<string>().ShouldContain("not known any more");
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Ok();
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        await _host.RemoveJobsAsync(JobStatus.Succeeded);

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
    }

    [Fact]
    public async Task ADeletionOfAFieldWithNothingLeftIsDoneThoughItsFailedJobIsGone()
    {
        using var admin = await _host.AdminAsync();
        await DeletedPlaceAsync(admin, held: false);
        await CancelJobAsync(admin);
        await _host.RemoveJobsAsync(JobStatus.DeadLettered);

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
    }

    // A job that stops after its time hands the rest to another, and that one is lost.
    [Fact]
    public async Task ADeletionOfAFieldHasNotEndedWithItsFirstJobWhileValuesAreLeft()
    {
        await using var host = new TypesHost(pass: TimeSpan.Zero);
        using var admin = await host.AdminAsync();
        var place = await DeletedPlaceAsync(admin, entries: 2);
        await host.RunJobAsync("schema.field.purge", TimeSpan.FromMinutes(2));
        await host.RemoveJobsAsync(JobStatus.Pending);

        var item = (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(item).ShouldBe(("event", "place", "failed"));
        item["error"]!.GetValue<string>().ShouldContain("still hold values");
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Ok();
        await host.RunJobsAsync(TimeSpan.FromMinutes(2));

        Shown((await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!).ShouldBe(("event", "place", "done"));
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=3")).Refused(HttpStatusCode.NotFound, ContentTypesErrorCodes.FieldNotFound);
    }

    [Fact]
    public async Task TwoRequestsThatStartAStoppedDeletionAgainAtOnceAreOneInTheActivity()
    {
        using var admin = await _host.AdminAsync();
        var place = await DeletedPlaceAsync(admin);
        await CancelJobAsync(admin);

        _host.Meeting.On = true;
        var answers = await Task.WhenAll(
            DeleteAsync(admin, $"types/event/fields/{place}?version=3"),
            DeleteAsync(admin, $"types/event/fields/{place}?version=3"));
        _host.Meeting.On = false;

        answers.Select(answer => answer.Ok()["jobId"]!.GetValue<Guid>()).Distinct().ShouldHaveSingleItem();
        (await _host.ActivityAsync(admin)).Count(item => item["action"]!.GetValue<string>() == "type.field_deleted").ShouldBe(2);
    }

    [Fact]
    public async Task TheErrorOfAJobIsShownToThoseWhoMayReadTheJobs()
    {
        using var admin = await _host.AdminAsync();
        await DeletedPlaceAsync(admin);
        var job = (await GetAsync(admin, "types/deletions")).Ok()["items"]![0]!["jobId"]!.GetValue<Guid>();
        await _host.StopJobAsync(job, "Login failed for 'cms' on the-replica_7.");
        using var deletes = await _host.WithAsync("types.read", "types.delete");
        using var operates = await _host.WithAsync("types.read", "types.delete", "jobs.manage");

        var hidden = (await GetAsync(deletes, "types/deletions")).Ok()["items"]!.AsArray().ShouldHaveSingleItem()!;
        Shown(hidden).ShouldBe(("event", "place", "failed"));
        hidden["error"]!.GetValue<string>().ShouldContain("jobs.manage");
        hidden.ToJsonString().ShouldNotContain("the-replica_7");
        (await GetAsync(operates, "types/deletions")).Ok()["items"]![0]!["error"]!.GetValue<string>().ShouldBe("Login failed for 'cms' on the-replica_7.");
    }

    [Fact]
    public async Task ACreateDoesNotTakeTheNameOfARetiredType()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);
        (await PostAsync(admin, "types/event/retire", Version(1))).Ok();

        (await PostAsync(admin, "types", Save(2, Event))).Refused(HttpStatusCode.Conflict, SchemaErrorCodes.NameOfRetired);
        (await PostAsync(admin, "types", Save(2, """{ "name": "event", "retired": true, "fields": [{ "name": "a", "type": "text" }] }"""))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameTaken);
        (await VersionAsync(admin)).ShouldBe(2);
    }

    [Fact]
    public async Task TheActivityHasTheFormerNameAndTheNamesTakenOnPurpose()
    {
        using var admin = await _host.AdminAsync();
        var place = FieldId((await CreateAsync(admin, Event))["type"]!, "place");
        (await PatchAsync(admin, "types/event", Save(1, $$"""{ "name": "occasion", "displayName": "Events", "fields": [{ "id": "{{place}}", "name": "venue", "type": "text", "indexed": true }] }"""))).Ok();
        var body = Save(2, Event);
        body["reuseNames"] = new JsonArray("event", "other");
        (await PostAsync(admin, "types", body)).Status.ShouldBe(HttpStatusCode.Created);

        var rows = await _host.ActivityAsync(admin);
        var changes = rows.Single(item => item["action"]!.GetValue<string>() == "type.changed")["details"]!["changes"]!.GetValue<string>();
        changes.ShouldContain("TypeRenamed occasion (was event)");
        changes.ShouldContain("FieldRenamed venue (was place)");
        rows.Where(item => item["action"]!.GetValue<string>() == "type.created").Select(item => item["details"]!["reusedNames"]?.GetValue<string>()).ShouldBe([null, "event"], ignoreOrder: true);
    }

    [Fact]
    public async Task ARetireThatIsRefusedNamesEveryUse()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "at", "type": "relation", "target": "event" }, { "name": "after", "type": "relation", "target": "event" }] }""");

        (await PostAsync(admin, "types/plan", new JsonObject { ["name"] = "event", ["retired"] = true })).Ok()["problems"]!.AsArray().Count.ShouldBe(2);
        var refused = await PostAsync(admin, "types/event/retire", Version(2));

        refused.Code.ShouldBe(SchemaErrorCodes.RetiredInUse, refused.Body?.ToJsonString());
        refused.Body!["errors"]!.AsArray().Count.ShouldBe(2);
    }

    // What names a type outlives it, so its name is not taken again without a word.
    [Fact]
    public async Task ANameThatATypeHadIsTakenAgainOnlyOnPurpose()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, Event);
        (await PatchAsync(admin, "types/event", Save(1, """{ "name": "occasion", "fields": [] }"""))).Ok();
        await RefusedThenTaken("event", 2);

        // The type that gave the name up may have it back.
        (await PatchAsync(admin, "types/occasion", Save(3, """{ "name": "party", "fields": [] }"""))).Ok();
        (await PatchAsync(admin, "types/party", Save(4, """{ "name": "occasion", "fields": [] }"""))).Ok();

        (await PostAsync(admin, "types/occasion/retire", Version(5))).Ok();
        (await DeleteAsync(admin, "types/occasion?version=6")).Ok();
        await _host.RunJobsAsync(TimeSpan.FromMinutes(2));
        await RefusedThenTaken("occasion", await VersionAsync(admin));

        async Task RefusedThenTaken(string name, long version)
        {
            var body = Save(version, $$"""{ "name": "{{name}}", "fields": [{ "name": "title", "type": "text" }] }""");
            (await PostAsync(admin, "types/plan", body.DeepClone())).Ok()["problems"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(ContentTypesErrorCodes.NameUsedBefore);
            (await PostAsync(admin, "types", body)).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameUsedBefore);
            body["reuseNames"] = new JsonArray(name);
            (await PostAsync(admin, "types", body)).Status.ShouldBe(HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task TheKindSaysWhichTypeOfANameIsMeant()
    {
        using var admin = await _host.AdminAsync();
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""");
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "text" }] }""", "blocks");

        (await GetAsync(admin, "types/quote")).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.AmbiguousName);
        (await GetAsync(admin, "types/quote?kind=block")).Ok()["kind"]!.GetValue<string>().ShouldBe("block");
        (await PostAsync(admin, "types/quote/retire?kind=singleton", Version(2))).Ok()["type"]!["kind"]!.GetValue<string>().ShouldBe("collection");
        (await GetAsync(admin, "types/quote?kind=sheet")).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.UnknownKind);
    }

    private static (string? Type, string? Field, string? State) Shown(JsonNode deletion) =>
        (deletion["type"]?.GetValue<string>(), deletion["field"]?.GetValue<string>(), deletion["state"]?.GetValue<string>());

    // Every reader sees the same for a day, and then nothing.
    private async Task ShouldLeaveTheListAsync(HttpClient admin)
    {
        var first = (await GetAsync(admin, "types/deletions")).Ok();
        first["items"]!.AsArray().ShouldNotBeEmpty();
        _host.Host.Time.Advance(TimeSpan.FromHours(23));
        JsonNode.DeepEquals((await GetAsync(admin, "types/deletions")).Ok(), first).ShouldBeTrue();
        _host.Host.Time.Advance(TimeSpan.FromHours(2));
        (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldBeEmpty();
        (await GetAsync(admin, "types/deletions")).Ok()["items"]!.AsArray().ShouldBeEmpty();
    }

    // Version 3 of the types: the field is deleted for good, and an entry still holds a value of it if held.
    private static async Task<string> DeletedPlaceAsync(HttpClient admin, bool held = true, int entries = 1)
    {
        var place = FieldId((await CreateAsync(admin, Event))["type"]!, "place");
        for (var i = 0; i < entries; i++)
        {
            await EntryAsync(admin, "event", held ? """{ "title": "Launch", "place": "Lisbon" }""" : """{ "title": "Launch" }""");
        }

        (await PostAsync(admin, $"types/event/fields/{place}/retire", Version(1))).Ok();
        (await DeleteAsync(admin, $"types/event/fields/{place}?version=2")).Ok();
        return place;
    }

    private async Task CancelJobAsync(HttpClient admin)
    {
        var job = (await GetAsync(admin, "types/deletions")).Ok()["items"]![0]!["jobId"];
        (await PostAsync(admin, $"jobs/{job}/cancel")).Ok();
        await _host.ActivityAsync(admin);
        _host.Host.Time.Advance(TimeSpan.FromSeconds(1));
    }

    private async Task RunUntilStoppedAsync()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await _host.RunJobsAsync(TimeSpan.FromHours(2));
        }
    }

    private static JsonObject Field(long version, string field) => new() { ["version"] = version, ["field"] = JsonNode.Parse(field) };

    private static List<string> Kinds(JsonNode answer) => [.. answer["changes"]!.AsArray().Select(change => $"{change!["kind"]} {change["field"]} {change["property"]}")];
}
