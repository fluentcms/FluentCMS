using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Sites;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.ContentTypes.Tests.TypesHost;

namespace FluentCMS.Plugins.ContentTypes.Tests;

// Who may call what, the limits, the version, and what a client may not send.
public sealed class RefusalTests
{
    private const string Event = """{ "name": "event", "fields": [{ "name": "title", "type": "text" }] }""";

    // {0} is the name of a type and {1} the id of a field of it.
    private static readonly (HttpMethod Method, string Path, JsonNode? Body, string? Permission)[] Calls =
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

    [Fact]
    public async Task EveryEndpointAsksForItsPermissionBeforeItReadsAnything()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var title = FieldId((await CreateAsync(admin, Event))["type"]!, "title");
        string[] all = ["types.read", "types.manage", "types.delete", "types.import"];

        using var editor = host.Host.AsKey(await host.Host.CreateApiKeyAsync(ApiKeyClass.Management, BuiltInRoles.EditorName, cancellationToken: Token));
        using var anonymous = host.Host.CreateClient();
        foreach (var group in Calls.GroupBy(call => call.Permission))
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

    // The types are those of the instance, so a grant for one site opens none of it.
    [Fact]
    public async Task ACallerOfOneSiteADeliveryKeyAndAMemberAreRefusedAndToldOfNoType()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        var title = FieldId((await CreateAsync(admin, """{ "name": "secretplan", "fields": [{ "name": "title", "type": "text" }] }"""))["type"]!, "title");
        const string permissions = """[{ "permission": "types.read" }, { "permission": "types.manage" }, { "permission": "types.delete" }, { "permission": "types.import" }]""";
        var site = DefaultSite.Id.ToString("D");
        var ofSite = (await PostAsync(admin, "roles", JsonNode.Parse($$"""{ "name": "site-types", "siteId": "{{site}}", "grants": {{permissions}} }"""))).Ok()["id"]!.GetValue<string>();
        var ofInstance = (await PostAsync(admin, "roles", JsonNode.Parse($$"""{ "name": "all-types", "grants": {{permissions}} }"""))).Ok()["id"]!.GetValue<string>();
        var limited = (await PostAsync(admin, "roles", JsonNode.Parse($$"""{ "name": "limited-types", "grants": {{permissions.Replace(" }", $$""", "constraints": { "sites": ["{{site}}"] } }""", StringComparison.Ordinal)}} }"""))).Ok()["id"]!.GetValue<string>();
        using var siteRole = await KeyAsync(ofSite, "management", null);
        using var limitedRole = await KeyAsync(limited, "management", null);
        using var siteKey = await KeyAsync(ofInstance, "management", site);
        using var delivery = await KeyAsync(ofInstance, "delivery", null);
        using var member = await host.Host.AsMemberAsync(await host.Host.CreateMemberAsync(cancellationToken: Token));

        // The role alone is enough, so that each of the others is refused for what it is.
        using var allowed = await KeyAsync(ofInstance, "management", null);
        (await GetAsync(allowed, "types/secretplan")).Ok();
        foreach (var (caller, client) in new[] { ("role of a site", siteRole), ("grants for a site", limitedRole), ("key of a site", siteKey), ("Delivery key", delivery), ("member", member) })
        {
            foreach (var (method, path, body, _) in Calls)
            {
                var refused = await SendAsync(client, method, string.Format(null, path, "secretplan", title), body?.DeepClone());

                refused.Status.ShouldBe(HttpStatusCode.Forbidden, $"{caller}: {method} {path}");
                (refused.Body!["detail"]?.ToJsonString() ?? "").ShouldNotContain("secretplan", Case.Insensitive, $"{caller}: {method} {path}");
            }
        }

        async Task<HttpClient> KeyAsync(string role, string keyClass, string? bound)
        {
            var request = new JsonObject { ["name"] = $"{keyClass}-{Guid.NewGuid():N}", ["class"] = keyClass, ["roleId"] = role };
            if (bound is not null)
            {
                request["siteIds"] = new JsonArray(bound);
            }

            var client = host.Host.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", (await PostAsync(admin, "api-keys", request)).Ok()["secret"]!.GetValue<string>());
            return client;
        }
    }

    [Fact]
    public async Task AMovedVersionSaysWhoSavedToACallerWhoMayKnow()
    {
        await using var host = new TypesHost();
        var user = await host.Host.CreateUserAsync(BuiltInRoles.SuperAdminName, "ada", Token);
        using var ada = await host.Host.AsUserAsync(user);
        await CreateAsync(ada, Event);
        using var reader = await host.WithAsync("types.read");
        using var manager = await host.WithAsync("types.read", "types.manage");

        var shown = (await GetAsync(reader, "types")).Ok()["updatedBy"]!;
        shown["id"]!.GetValue<Guid>().ShouldBe(user.Id);
        var moved = await PostAsync(manager, "types/event/retire", Version(0));

        moved.Refused(HttpStatusCode.Conflict, SchemaErrorCodes.DefinitionsMoved);
        moved.Body!["detail"]!.GetValue<string>().ShouldContain(user.Id.ToString());
        if (shown["name"]?.GetValue<string>() is { } name)
        {
            moved.Body["detail"]!.GetValue<string>().ShouldContain(name);
        }

        (await PostAsync(reader, "types/event/retire", Version(0))).Body!.ToJsonString().ShouldNotContain(user.Id.ToString());
    }

    [Fact]
    public async Task AnEntryOverTheLimitIsSavedOnlyWhenItDoesNotGrow()
    {
        await using var host = new TypesHost(limits => limits.MaxEntryBytes = 1000);
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, """{ "name": "quote", "fields": [{ "name": "text", "type": "longText" }, { "name": "stars", "type": "integer" }, { "name": "more", "type": "richText" }] }""", "blocks");
        await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "seats", "type": "integer" }, { "name": "note", "type": "longText" }, { "name": "text", "type": "richText" }, { "name": "body", "type": "blocks", "blocks": ["quote"] }] }""");
        var id = await EntryAsync(admin, "event", Entry("One", 50, 500).ToJsonString());

        Large(await SaveAsync(new JsonObject { ["note"] = new string('x', 900) }));
        (await SaveAsync(new JsonObject { ["note"] = new string('y', 40), ["title"] = "Two" })).Ok();
        host.Host.Services.GetRequiredService<IOptions<ContentTypesOptions>>().Value.MaxEntryBytes = 200;

        // The same size, a smaller one, and one that grows.
        (await SaveAsync(new JsonObject { ["title"] = "Six" })).Ok();
        (await SaveAsync(new JsonObject { ["note"] = new string('y', 39), ["seats"] = 1234 })).Ok();
        Large(await SaveAsync(new JsonObject { ["note"] = new string('y', 45) }));
        Large(await PostAsync(admin, "content/event", Entry("New", 10, 500)));
        (await PostAsync(admin, $"content/event/{id}/publish")).Ok();

        // The first version is larger than the draft is now, and an older one that is no larger comes back.
        Large(await PostAsync(admin, $"content/event/{id}/versions/1/restore"));
        (await SaveAsync(new JsonObject { ["note"] = "" })).Ok();
        Large(await PostAsync(admin, $"content/event/{id}/versions/2/restore"));
        (await SaveAsync(new JsonObject { ["body"] = new JsonArray(), ["title"] = "Small" })).Ok();
        Large(await SaveAsync(new JsonObject { ["note"] = new string('z', 300) }));

        async Task<Answer> SaveAsync(JsonObject change)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri($"{Root}content/event/{id}", UriKind.Relative)) { Content = new StringContent(change.ToJsonString(), Encoding.UTF8, "application/json") };
            var version = (await GetAsync(admin, $"content/event/{id}")).Ok()["version"]!.GetValue<int>();
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            return await ReadAsync(await admin.SendAsync(request, Token));
        }

        static JsonObject Entry(string title, int note, int quote) => new()
        {
            ["title"] = title,
            ["seats"] = 12,
            ["note"] = new string('x', note),
            ["text"] = Text(),
            ["body"] = new JsonArray(new JsonObject { ["type"] = "quote", ["text"] = new string('q', quote), ["stars"] = 5, ["more"] = Text() }),
        };

        static JsonNode Text() => JsonNode.Parse("""{ "type": "doc", "content": [{ "type": "paragraph", "content": [{ "type": "text", "text": "\"Héllo\" <b> & \u4f60" }] }] }""")!;

        static void Large(Answer answer)
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.Body?.ToJsonString());
            answer.Body!["errors"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(ContentTypesErrorCodes.EntryTooLarge);
        }
    }

    [Theory]
    [InlineData(500, 300)]
    [InlineData(300, 500)]
    public async Task AnEntryIsMeasuredAgainstItselfWhenAHookSavesAnother(int stored, int other)
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, """{ "name": "event", "fields": [{ "name": "title", "type": "text" }, { "name": "note", "type": "longText" }] }""");
        var id = await EntryAsync(admin, "event", Entry(stored));
        host.Nested.Other = await EntryAsync(admin, "event", Entry(other));
        host.Host.Services.GetRequiredService<IOptions<ContentTypesOptions>>().Value.MaxEntryBytes = 200;

        (await SaveAsync(stored)).Ok();
        (await SaveAsync(stored + 1)).Refused(HttpStatusCode.UnprocessableEntity, ContentTypesErrorCodes.EntryTooLarge);

        async Task<Answer> SaveAsync(int note)
        {
            host.Nested.Of = id;
            using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri($"{Root}content/event/{id}", UriKind.Relative)) { Content = new StringContent($$"""{ "note": "{{new string('x', note)}}" }""", Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{(await GetAsync(admin, $"content/event/{id}")).Ok()["version"]}\"");
            return await ReadAsync(await admin.SendAsync(request, Token));
        }

        static string Entry(int note) => $$"""{ "title": "Old", "note": "{{new string('x', note)}}" }""";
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
            plan["changes"]!.AsArray().ShouldBeEmpty();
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
    [InlineData("""{ "name": "export", "fields": [{ "name": "a", "type": "text" }] }""", SchemaErrorCodes.ReservedName)]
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

    // One list for all the ways a type is defined: core's, and for a type made here the plugin's beside it.
    [Fact]
    public async Task AReservedNameIsRefusedByTheCreateTheChangeThePlanAndTheImport()
    {
        await using var host = new TypesHost();
        using var admin = await host.AdminAsync();
        await CreateAsync(admin, """{ "name": "talk", "fields": [{ "name": "a", "type": "text" }] }""");

        foreach (var (name, code) in SchemaValidator.ReservedTypeNames.Select(name => (name, SchemaErrorCodes.ReservedName)).Concat(ChangeReader.Reserved.Select(name => (name, ContentTypesErrorCodes.ReservedName))))
        {
            var type = $$"""{ "name": "{{name}}", "fields": [{ "name": "a", "type": "text" }] }""";

            (await PostAsync(admin, "types", Save(1, type))).Refused(HttpStatusCode.BadRequest, code);
            (await PatchAsync(admin, "types/talk", Save(1, type))).Refused(HttpStatusCode.BadRequest, code);
            (await PostAsync(admin, "types/import", Save(1, type))).Refused(HttpStatusCode.BadRequest, code);
            var plan = (await PostAsync(admin, "types/plan", new JsonObject { ["definitions"] = Of(type) })).Ok();
            plan["problems"]!.AsArray().Select(problem => (string?)problem!["code"]).ShouldBe([code]);
        }
    }

    // A new route beside /types/{name} fails this until its name is reserved, by core or by the plugin. The reference host's
    // tests say which of the two: core has those that take a request of the type.
    [Fact]
    public async Task EveryRouteBesideThatOfATypeHasAReservedName()
    {
        await using var host = new TypesHost();
        await host.AdminAsync();
        var beside = host.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(route => route.RoutePattern.RawText!)
            .Where(route => route.StartsWith($"{Root}types/", StringComparison.Ordinal))
            .Select(route => route[$"{Root}types/".Length..].Split('/')[0])
            .Where(segment => segment.Length > 0 && segment != "{name}");

        beside.ShouldBe([.. SchemaValidator.ReservedTypeNames, .. ChangeReader.Reserved.Where(name => name != "new")], ignoreOrder: true);
    }

    [Fact]
    public async Task AHostWithATypeOfAReservedNameDoesNotStart()
    {
        await using var host = new TypesHost(host: new FluentCmsTestHost().WithContentTypes<Shipment>());

        var refused = await Should.ThrowAsync<SchemaValidationException>(host.AdminAsync);

        refused.Errors.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            error => error.Code.ShouldBe("FCMS1206"),
            error => error.Message.ShouldContain($"collection 'export' ({typeof(Shipment).FullName}) has the reserved name 'export'"));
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
