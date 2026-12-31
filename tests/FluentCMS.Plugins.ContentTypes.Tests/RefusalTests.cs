using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Schema;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.ContentTypes.Tests.TypesHost;

namespace FluentCMS.Plugins.ContentTypes.Tests;

// Who may call what, the limits, the version, and what a client may not send.
public sealed class RefusalTests
{
    private const string Event = """{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }""";

    [Fact]
    public async Task EveryEndpointAsksForItsPermissionBeforeItReadsAnything()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var title = FieldId((await CreateAsync(admin, Event))["type"]!, "title");
        (HttpMethod Method, string Path, JsonNode? Body, string? Permission)[] calls =
        [
            (HttpMethod.Get, "types", null, null),
            (HttpMethod.Get, "types/export", null, null),
            (HttpMethod.Get, "types/{0}", null, null),
            (HttpMethod.Get, "types/{0}/entries", null, null),
            (HttpMethod.Get, "types/{0}/fields/{1}/entries", null, null),
            (HttpMethod.Post, "types", Save(99, Event), "types.manage"),
            (HttpMethod.Post, "types/plan", Save(99, Event), "types.manage"),
            (HttpMethod.Post, "types/plan", new JsonObject { ["name"] = "event", ["retired"] = true }, "types.manage"),
            (HttpMethod.Patch, "types/{0}", Save(99, Event), "types.manage"),
            (HttpMethod.Post, "types/{0}/retire", Version(99), "types.manage"),
            (HttpMethod.Post, "types/{0}/restore", Version(99), "types.manage"),
            (HttpMethod.Post, "types/{0}/fields", new JsonObject { ["version"] = 99, ["field"] = JsonNode.Parse("""{ "name": "a", "type": "text" }""") }, "types.manage"),
            (HttpMethod.Patch, "types/{0}/fields/{1}", new JsonObject { ["version"] = 99, ["field"] = JsonNode.Parse("""{ "name": "a", "type": "text" }""") }, "types.manage"),
            (HttpMethod.Post, "types/{0}/fields/{1}/retire", Version(99), "types.manage"),
            (HttpMethod.Post, "types/{0}/fields/{1}/restore", Version(99), "types.manage"),
            (HttpMethod.Delete, "types/{0}?version=99", null, "types.delete"),
            (HttpMethod.Delete, "types/{0}/fields/{1}?version=99", null, "types.delete"),
            (HttpMethod.Get, "types/deletions", null, "types.delete"),
            (HttpMethod.Post, "types/import", Save(99, Event), "types.import"),
            (HttpMethod.Post, "types/plan", new JsonObject { ["import"] = true, ["definitions"] = Of(Event) }, "types.import"),
        ];
        string[] all = ["types.read", "types.manage", "types.delete", "types.import"];

        using var editor = host.Host.AsKey(await host.Host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.EditorName, cancellationToken: Token));
        using var anonymous = host.Host.CreateClient();
        foreach (var group in calls.GroupBy(call => call.Permission))
        {
            using var reader = await host.WithAsync("types.read");
            using var without = await host.WithAsync([.. all.Where(permission => permission != (group.Key ?? "types.read"))]);
            using var unread = await host.WithAsync([.. all.Where(permission => permission != "types.read")]);
            using var allowed = await host.WithAsync(["types.read", .. group.Key is null ? Array.Empty<string>() : [group.Key]]);
            foreach (var (method, path, body, permission) in group)
            {
                async Task<Answer> CallAsync(HttpClient client, string name) => await SendAsync(client, method, string.Format(null, path, name, title), body?.DeepClone());

                (await CallAsync(anonymous, "event")).Status.ShouldBe(HttpStatusCode.Unauthorized, path);
                (await CallAsync(editor, "event")).Status.ShouldBe(HttpStatusCode.Forbidden, path);
                (await CallAsync(without, "event")).Status.ShouldBe(HttpStatusCode.Forbidden, path);
                if (permission is not null)
                {
                    (await CallAsync(reader, "event")).Status.ShouldBe(HttpStatusCode.Forbidden, path);
                }

                // A caller without types.read is told the same of a type that is there and of one that is not.
                var known = await CallAsync(unread, "event");
                var unknown = await CallAsync(unread, "nothing");
                known.Status.ShouldBe(HttpStatusCode.Forbidden, path);
                (known.Code, known.Body!["detail"]?.ToJsonString()).ShouldBe((unknown.Code, unknown.Body!["detail"]?.ToJsonString()), path);

                // With it the call gets as far as the version, or is answered.
                var answer = await CallAsync(allowed, "event");
                answer.Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
                if (body?["version"] is not null && path != "types/plan")
                {
                    answer.Code.ShouldBe(SchemaErrorCodes.DefinitionsMoved, path);
                }
            }
        }
    }

    [Fact]
    public async Task EveryWriteNeedsTheVersionInForce()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, Event);
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "title", "type": "text" }] }""");

        var moved = await PatchAsync(admin, "types/event", Save(1, """{ "name": "event", "displayName": "x", "fields": [] }"""));
        moved.Refused(HttpStatusCode.Conflict, SchemaErrorCodes.DefinitionsMoved);
        moved.Body!["detail"]!.GetValue<string>().ShouldContain("version 2");
        (await PostAsync(admin, "types", new JsonObject { ["definitions"] = Of(Event) })).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.VersionMissing);
        (await PostAsync(admin, "types/event/retire", new JsonObject())).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.VersionMissing);
        (await DeleteAsync(admin, "types/event")).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.VersionMissing);
        (await VersionAsync(admin)).ShouldBe(2);
    }

    [Fact]
    public async Task TheLimitsHoldForACreateAChangeAFieldAndAnImport()
    {
        await using var host = new TypesHost(limits =>
        {
            limits.MaxTypes = 1;
            limits.MaxFieldsPerType = 3;
            limits.MaxIndexedFieldsPerType = 1;
            limits.MaxPatternLength = 5;
            limits.MaxEntryBytes = 200;
        });
        using var admin = await host.AdminAsync();
        (string Type, string Code)[] refused =
        [
            ("""{ "name": "event", "fields": [{ "name": "a", "type": "text" }, { "name": "b", "type": "text" }, { "name": "c", "type": "text" }, { "name": "d", "type": "text" }] }""", ContentTypesErrorCodes.TooManyFields),
            ("""{ "name": "event", "fields": [{ "name": "a", "type": "text", "indexed": true }, { "name": "b", "type": "text", "unique": true }] }""", ContentTypesErrorCodes.TooManyIndexedFields),
            ("""{ "name": "event", "fields": [{ "name": "a", "type": "text", "pattern": "^[a-z]+$" }] }""", ContentTypesErrorCodes.PatternTooLong),
        ];
        foreach (var (type, code) in refused)
        {
            (await PostAsync(admin, "types", Save(0, type))).Refused(HttpStatusCode.UnprocessableEntity, code);
            (await PostAsync(admin, "types/import", Save(0, type))).Refused(HttpStatusCode.UnprocessableEntity, code);
            var plan = (await PostAsync(admin, "types/plan", new JsonObject { ["definitions"] = Of(type) })).Ok();
            plan["problems"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(code);
        }

        var created = (await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "a", "type": "text", "indexed": true }, { "name": "b", "type": "longText" }] }"""))["type"]!;
        (await PostAsync(admin, "types", Save(1, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }"""))).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.TooManyTypes);
        (await PostAsync(admin, "types/import", Save(1, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }"""))).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.TooManyTypes);

        // A field that is left out of a change still counts, and so does one that is retired.
        (await PostAsync(admin, $"types/event/fields/{FieldId(created, "a")}/retire", Version(1))).Ok();
        (await PatchAsync(admin, "types/event", Save(2, """{ "name": "event", "fields": [{ "name": "c", "type": "text" }, { "name": "d", "type": "text" }] }"""))).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.TooManyFields);
        (await PatchAsync(admin, "types/event", Save(2, """{ "name": "event", "fields": [{ "name": "c", "type": "text", "unique": true }] }"""))).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.TooManyIndexedFields);

        await EntryAsync(admin, "event", """{ "b": "short" }""");
        var large = await PostAsync(admin, "content/event", new JsonObject { ["b"] = new string('x', 250) });
        large.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        large.Body!["errors"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(ContentTypesErrorCodes.EntryTooLarge);
        await EntryAsync(admin, "article", new JsonObject { ["title"] = "Long", ["code"] = new string('x', 250) }.ToJsonString());
    }

    [Fact]
    public async Task ATypeOverALoweredLimitMayStillChange()
    {
        var max = 3;
        await using var host = new TypesHost(limits => limits.MaxFieldsPerType = max);
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "a", "type": "text" }, { "name": "b", "type": "text" }, { "name": "c", "type": "text" }] }""");
        host.Host.Services.GetService(typeof(Microsoft.Extensions.Options.IOptions<ContentTypesOptions>)).ShouldBeAssignableTo<Microsoft.Extensions.Options.IOptions<ContentTypesOptions>>()!.Value.MaxFieldsPerType = 2;

        (await PatchAsync(admin, "types/event", Save(1, """{ "name": "event", "displayName": "Events", "fields": [] }"""))).Ok();
        (await PatchAsync(admin, "types/event", Save(2, """{ "name": "event", "fields": [{ "name": "d", "type": "text" }] }"""))).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.TooManyFields);
    }

    [Theory]
    [InlineData("""{ "id": "abcdefgh", "name": "event", "fields": [] }""", ContentTypesErrorCodes.IdNotAccepted)]
    [InlineData("""{ "name": "event", "fields": [{ "id": "abcdefgh", "name": "a", "type": "text" }] }""", ContentTypesErrorCodes.IdNotAccepted)]
    [InlineData("""{ "name": "event", "retired": true, "fields": [] }""", ContentTypesErrorCodes.OwnRequest)]
    [InlineData("""{ "name": "event", "fields": [{ "name": "a", "type": "text", "retired": true }] }""", ContentTypesErrorCodes.OwnRequest)]
    [InlineData("""{ "name": "plan", "fields": [{ "name": "a", "type": "text" }] }""", ContentTypesErrorCodes.ReservedName)]
    [InlineData("""{ "name": "", "fields": [] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "fields": [] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "fields": {} }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "fields": [{ "type": "text" }] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "fields": [{ "name": "a", "type": "text", "pattern": "" }] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "name": "talk", "fields": [] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "displayName": "\u0000", "fields": [] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "displayName": "\ud800", "fields": [] }""", ContentTypesErrorCodes.InvalidDefinitions)]
    [InlineData("""{ "name": "event", "fields": [{ "name": "a", "type": "text", "pattern": "(" }] }""", SchemaErrorCodes.InvalidField)]
    public async Task WhatACreateMayNotSayIsRefusedWithACode(string type, string code)
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        using var body = new StringContent($$"""{ "version": 0, "definitions": { "collections": [{{type}}] } }""", Encoding.UTF8, "application/json");

        var refused = await ReadAsync(await admin.PostAsync(new Uri(Root + "types", UriKind.Relative), body, Token));

        refused.Refused(HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public async Task AChangeMayNotRetireRestoreOrNameAnIdOfAnotherType()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var title = FieldId((await CreateAsync(admin, Event))["type"]!, "title");
        var talk = (await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }, { "name": "b", "type": "text" }] }"""))["type"]!;
        (await PostAsync(admin, $"types/talk/fields/{FieldId(talk, "b")}/retire", Version(2))).Ok();

        await RefusedAsync("""{ "name": "talk", "retired": true, "fields": [] }""", ContentTypesErrorCodes.OwnRequest);
        await RefusedAsync("""{ "name": "talk", "fields": [{ "name": "a", "type": "text", "retired": true }] }""", ContentTypesErrorCodes.OwnRequest);
        await RefusedAsync("""{ "name": "talk", "fields": [{ "name": "b", "type": "text", "retired": false }] }""", ContentTypesErrorCodes.OwnRequest);
        await RefusedAsync($$"""{ "name": "talk", "fields": [{ "id": "{{title}}", "name": "title", "type": "text" }] }""", ContentTypesErrorCodes.IdNotAccepted);
        (await PatchAsync(admin, "types/talk", new JsonObject { ["version"] = 3, ["definitions"] = new JsonObject() })).Refused(HttpStatusCode.BadRequest, ContentTypesErrorCodes.OneTypeExpected);
        (await PostAsync(admin, "types", Save(3, Event))).Refused(HttpStatusCode.Conflict, ContentTypesErrorCodes.NameTaken);

        async Task RefusedAsync(string type, string code) => (await PatchAsync(admin, "types/talk", Save(3, type))).Refused(HttpStatusCode.BadRequest, code);
    }
}
