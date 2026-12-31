using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Schema;
using FluentCMS.Samples.Blog;
using FluentCMS.Schema;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// The Blog sample on SQLite, with a Super Admin signed in through the authorization server, who makes the roles the tests read the schema as.
public sealed class SchemaFixture : IAsyncLifetime
{
    public FluentCmsTestHost Host { get; } = new FluentCmsTestHost()
        .WithContentTypes([.. BlogSample.ContentTypes])
        .WithServices(services => services.Configure<RateLimitOptions>(limits =>
        {
            limits.Auth.PermitLimit = 10_000;
            limits.Management.PermitLimit = 10_000;
        }));

    public HttpClient Admin { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Admin = await ClientForAsync(BuiltInRoles.SuperAdminName);

    public async ValueTask DisposeAsync()
    {
        Admin.Dispose();
        await Host.DisposeAsync();
    }

    public async Task<HttpClient> ClientForAsync(string role) => await Host.AsUserAsync(await Host.CreateUserAsync(role));

    // An instance-wide role with these grants, as the roles endpoint takes them, and a signed-in user who holds it.
    public async Task<HttpClient> ClientWithAsync(string grants)
    {
        var name = $"role-{Guid.NewGuid():N}";
        var created = await AdminFixture.SendAsync(Admin, HttpMethod.Post, "roles", $$"""{ "name": "{{name}}", "grants": {{grants}} }""");
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        return await ClientForAsync(name);
    }

    public static Task<ApiResponse> GetAsync(string path, HttpClient client) => AdminFixture.SendAsync(client, HttpMethod.Get, path);
}

// The schema group of the Management API (#2785): permission schema.read, and the types and fields the caller may not read left out.
public sealed class SchemaEndpointsTests(SchemaFixture fixture) : IClassFixture<SchemaFixture>
{
    private const string UpdateVariable = "FLUENTCMS_UPDATE_SNAPSHOTS";

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [Fact]
    public async Task TheBlogSampleMatchesTheStoredDocument()
    {
        var schema = await SchemaFixture.GetAsync("schema", fixture.Admin);
        schema.Status.ShouldBe(HttpStatusCode.OK, schema.Body?.ToJsonString());

        ShouldMatchStoredDocument(schema.Json, "blog-schema.json");

        var article = await SchemaFixture.GetAsync("schema/types/article", fixture.Admin);
        article.Status.ShouldBe(HttpStatusCode.OK, article.Body?.ToJsonString());
        JsonNode.DeepEquals(article.Json, schema.Json["types"]![0]).ShouldBeTrue();
    }

    [Fact]
    public async Task TheDocumentReadsBackIntoTheSdkRecords()
    {
        var schema = await SchemaFixture.GetAsync("schema", fixture.Admin);

        var described = schema.Json.Deserialize<SchemaDescription>(SdkJson)!;

        described.Types.Select(type => type.Name).ShouldBe(["article", "author", "tag"]);
        var videoUrl = described.Types[0].Fields.Single(field => field.Name == "videoUrl");
        videoUrl.VisibleWhen!.Operator.ShouldBe(ConditionOperator.Equal);
        videoUrl.VisibleWhen.Field.ShouldBe("category");
        described.Types[0].Fields.Single(field => field.Name == "sections").Settings[FieldSettings.Blocks].ToString().ShouldBe("""["hero","quote","gallery"]""");
        JsonNode.DeepEquals(JsonSerializer.SerializeToNode(described, SdkJson), schema.Json).ShouldBeTrue();
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("schema/types/article")]
    [InlineData("schema/types/unknown")]
    [InlineData("schema/snapshot")]
    [InlineData("schema/field-types")]
    public async Task ACallerWithoutSchemaReadIsRefused(string path)
    {
        using var reader = await fixture.ClientWithAsync("""[ { "permission": "content.*.read" } ]""");

        var refused = await SchemaFixture.GetAsync(path, reader);

        refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.Body?.ToJsonString());
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS3103");

        using var anonymous = fixture.Host.CreateClient();
        (await SchemaFixture.GetAsync(path, anonymous)).Status.ShouldBe(HttpStatusCode.Unauthorized);

        var key = await fixture.Host.CreateApiKeyAsync(ApiKeyClass.Delivery, BuiltInRoles.SuperAdminName, cancellationToken: TestContext.Current.CancellationToken);
        using var delivery = fixture.Host.AsKey(key);
        (await SchemaFixture.GetAsync(path, delivery)).Status.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ATypeTheCallerCannotReadIsAbsentAndAnswersAsAnUnknownOne()
    {
        using var reader = await fixture.ClientWithAsync("""[ { "permission": "schema.read" }, { "permission": "content.article.read" } ]""");

        var schema = (await SchemaFixture.GetAsync("schema", reader)).Json;

        Names(schema["types"]!).ShouldBe(["article"]);
        var fields = Names(schema["types"]![0]!["fields"]!);
        fields.ShouldNotContain("author");
        fields.ShouldNotContain("tags");
        fields.ShouldContain("seo");
        schema.ToJsonString().ShouldNotContain("\"author\"");
        schema.ToJsonString().ShouldNotContain("\"tag\"");
        Names(schema["components"]!).ShouldBe(["seo"]);
        Names(schema["blocks"]!).ShouldBe(["callout", "gallery", "hero", "quote"]);

        var unreadable = await SchemaFixture.GetAsync("schema/types/author", reader);
        var unknown = await SchemaFixture.GetAsync("schema/types/nothing", reader);
        unreadable.Status.ShouldBe(HttpStatusCode.NotFound);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        Problem(unreadable.Json, "author").ShouldBe(Problem(unknown.Json, "nothing"));

        var content = await AdminFixture.SendAsync(reader, HttpMethod.Get, "content/author/" + Guid.NewGuid().ToString("D"));
        Problem(content.Json, "author").ShouldBe(Problem(unreadable.Json, "author"));
    }

    [Fact]
    public async Task AFieldOutsideTheAllowListIsLeftOutNotBlanked()
    {
        using var reader = await fixture.ClientWithAsync("""
            [
              { "permission": "schema.read" },
              { "permission": "content.author.read" },
              { "permission": "content.article.read", "constraints": { "fields": ["title", "slug", "category", "videoUrl", "author"] } }
            ]
            """);

        var schema = (await SchemaFixture.GetAsync("schema", reader)).Json;

        var article = schema["types"]!.AsArray().Single(type => type!["name"]!.GetValue<string>() == "article")!;
        Names(article["fields"]!).ShouldBe(["title", "slug", "author", "category", "videoUrl"]);
        article["fields"]!.AsArray().ShouldAllBe(field => field is JsonObject);
        article["fields"]![1]!["settings"]!["source"]!.GetValue<string>().ShouldBe("title");
        article["fields"]![4]!["visibleWhen"]!["field"]!.GetValue<string>().ShouldBe("category");
        article["fields"]![4]!["requiredWhen"]!["field"]!.GetValue<string>().ShouldBe("category");
        var author = schema["types"]!.AsArray().Single(type => type!["name"]!.GetValue<string>() == "author")!;
        author["reverseRelations"]!.AsArray().ShouldHaveSingleItem()!["sourceField"]!.GetValue<string>().ShouldBe("author");

        var described = await SchemaFixture.GetAsync("schema/types/article", reader);
        JsonNode.DeepEquals(described.Json, article).ShouldBeTrue();

        // Only the fields that went used the component and the blocks: the author's rich text bio takes no block.
        Names(schema["components"]!).ShouldBeEmpty();
        Names(schema["blocks"]!).ShouldBeEmpty();
    }

    // The slug's source is the title and the video URL's conditions read the category.
    [Fact]
    public async Task NoNameOfAFieldOutsideTheAllowListShowsAnywhere()
    {
        string[] allowed = ["slug", "videoUrl"];
        using var reader = await fixture.ClientWithAsync("""
            [
              { "permission": "schema.read" },
              { "permission": "content.article.read", "constraints": { "fields": ["slug", "videoUrl"] } }
            ]
            """);

        var hidden = Names((await SchemaFixture.GetAsync("schema/types/article", fixture.Admin)).Json["fields"]!).Except(allowed).ToList();
        var schema = (await SchemaFixture.GetAsync("schema", reader)).Json;
        var article = (await SchemaFixture.GetAsync("schema/types/article", reader)).Json;
        var snapshot = await SnapshotAsync(reader);

        Names(article["fields"]!).ShouldBe(allowed);
        hidden.ShouldContain("title");
        hidden.ShouldContain("category");
        foreach (var text in new[] { schema.ToJsonString(), article.ToJsonString(), snapshot.Text })
        {
            hidden.ShouldAllBe(name => !text.Contains($"\"{name}\"", StringComparison.Ordinal));
        }

        snapshot.Text.ShouldBe(SchemaJsonWriter.Write(new SchemaBuilder().AddSchemaJson(snapshot.Text).Build()));
    }

    [Fact]
    public async Task AReverseSideGoesWithTheFieldItComesFrom()
    {
        using var reader = await fixture.ClientWithAsync("""
            [
              { "permission": "schema.read" },
              { "permission": "content.author.read" },
              { "permission": "content.article.read", "constraints": { "fields": ["title"] } }
            ]
            """);

        var author = await SchemaFixture.GetAsync("schema/types/author", reader);

        author.Status.ShouldBe(HttpStatusCode.OK, author.Body?.ToJsonString());
        author.Json["reverseRelations"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSnapshotIsTheInstanceSnapshotForAReaderOfEverything()
    {
        var snapshot = await SnapshotAsync(fixture.Admin);
        var instance = SchemaSnapshot.Of(fixture.Host.Services.GetRequiredService<SchemaModel>());

        snapshot.Text.ShouldBe(instance.Json);
        snapshot.ETag.ShouldBe($"\"{instance.Hash}\"");

        using var reader = await fixture.ClientWithAsync("""[ { "permission": "schema.read" }, { "permission": "content.tag.read" } ]""");
        var narrow = await SnapshotAsync(reader);
        narrow.ETag.ShouldBe($"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(narrow.Text)))}\"");
        narrow.Text.ShouldBe(SchemaJsonWriter.Write(new SchemaBuilder().AddSchemaJson(narrow.Text).Build()));
        var root = JsonNode.Parse(narrow.Text)!.AsObject();
        root.Select(pair => pair.Key).ShouldBe(["collections"]);
        Names(root["collections"]!).ShouldBe(["tag"]);
    }

    [Fact]
    public async Task TheFieldTypesAreTheRegisteredOnesWithTheirSettings()
    {
        using var reader = await fixture.ClientWithAsync("""[ { "permission": "schema.read" } ]""");

        var answered = await SchemaFixture.GetAsync("schema/field-types", reader);

        answered.Status.ShouldBe(HttpStatusCode.OK, answered.Body?.ToJsonString());
        var items = answered.Json["items"]!;
        var registry = fixture.Host.Services.GetRequiredService<IFieldTypeRegistry>();
        Names(items).ShouldBe(registry.All.Select(type => type.Name));
        JsonNode Named(string name) => items.AsArray().Single(item => item!["name"]!.GetValue<string>() == name)!;
        JsonNode.DeepEquals(Named("text"), JsonNode.Parse("""{ "name": "text", "supportsMultiple": false, "acceptsAnySetting": false, "settings": [], "storage": "column", "valueKind": "string", "supportsUnique": true, "supportsIndexed": true, "supportsLength": true }""")).ShouldBeTrue(Named("text").ToJsonString());
        JsonNode.DeepEquals(Named("relation"), JsonNode.Parse("""{ "name": "relation", "supportsMultiple": true, "acceptsAnySetting": false, "settings": [], "storage": "reference", "valueKind": null, "supportsUnique": false, "supportsIndexed": false, "supportsLength": false }""")).ShouldBeTrue(Named("relation").ToJsonString());
        Named("select")["supportsMultiple"]!.GetValue<bool>().ShouldBeTrue();
        JsonNode.DeepEquals(Named("select")["settings"], JsonNode.Parse("""[ { "key": "options", "kind": "stringList", "required": true } ]""")).ShouldBeTrue(Named("select").ToJsonString());
    }

    [Fact]
    public async Task AQueryParameterTheRoutesDoNotTakeIsRefused()
    {
        (await SchemaFixture.GetAsync("schema?depth=2", fixture.Admin)).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await SchemaFixture.GetAsync("schema/types/article?populate=author", fixture.Admin)).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await SchemaFixture.GetAsync("schema/snapshot?format=yaml", fixture.Admin)).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await SchemaFixture.GetAsync("schema/field-types?page=2", fixture.Admin)).Status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [FluentCMS.Schema.Collection("story", DisplayName = "News story", TitleField = nameof(Headline))]
    private sealed class Story : ContentItem
    {
        [Text]
        public string? Headline { get; set; }
    }

    [FluentCMS.Schema.Collection("note")]
    private sealed class Note : ContentItem
    {
        [Text]
        public string? Body { get; set; }
    }

    [Fact]
    public async Task ATypeShowsItsDisplayNameAndTitleFieldAndOneWithoutShowsNeither()
    {
        await using var host = new FluentCmsTestHost().WithContentTypes(typeof(Story), typeof(Note));
        using var admin = await host.AsUserAsync(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: TestContext.Current.CancellationToken));

        var schema = (await SchemaFixture.GetAsync("schema", admin)).Json;
        var story = (await SchemaFixture.GetAsync("schema/types/story", admin)).Json;
        var note = (await SchemaFixture.GetAsync("schema/types/note", admin)).Json;
        var described = schema.Deserialize<SchemaDescription>(SdkJson)!;

        story["displayName"]!.GetValue<string>().ShouldBe("News story");
        story["titleField"]!.GetValue<string>().ShouldBe("headline");
        note.AsObject().ContainsKey("displayName").ShouldBeFalse();
        note.AsObject().ContainsKey("titleField").ShouldBeFalse();
        described.Types.Single(type => type.Name == "story").TitleField.ShouldBe("headline");
        described.Types.Single(type => type.Name == "note").DisplayName.ShouldBeNull();
        (await SnapshotAsync(admin)).Text.ShouldContain("\"displayName\": \"News story\",\n      \"titleField\": \"headline\"");
    }

    // A host of its own, since the template is a setting of the site that the stored document reads as none (#3432).
    [Fact]
    public async Task ATypeIsPreviewableWhileTheSiteHasATemplateThatTheCallerCanFill()
    {
        await using var host = new FluentCmsTestHost().WithContentTypes([.. BlogSample.ContentTypes]);
        using var admin = await host.AsUserAsync(await host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: TestContext.Current.CancellationToken));
        Previewable((await SchemaFixture.GetAsync("schema", admin)).Json).ShouldBeEmpty();

        var saved = await AdminFixture.SendAsync(admin, HttpMethod.Put, "settings/preview", """{ "templates": { "article": "https://www.example.com/{locale}/articles/{slug}?preview={token}" } }""", "\"0\"");
        saved.Status.ShouldBe(HttpStatusCode.OK, saved.Body?.ToJsonString());

        var schema = (await SchemaFixture.GetAsync("schema", admin)).Json;
        Previewable(schema).ShouldBe(["article"]);
        schema["components"]!.AsArray().Concat(schema["blocks"]!.AsArray()).ShouldAllBe(part => !part!["previewable"]!.GetValue<bool>());
        (await SchemaFixture.GetAsync("schema/types/article", admin)).Json["previewable"]!.GetValue<bool>().ShouldBeTrue();
        (await SchemaFixture.GetAsync("schema/types/author", admin)).Json["previewable"]!.GetValue<bool>().ShouldBeFalse();
        schema.Deserialize<SchemaDescription>(SdkJson)!.Types.Single(type => type.Name == "article").Previewable.ShouldBeTrue();

        var changed = await AdminFixture.SendAsync(admin, HttpMethod.Put, "settings/preview", """{ "templates": { "author": "https://www.example.com/authors/{slug}?preview={token}" } }""", saved.ETag);
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.Body?.ToJsonString());
        Previewable((await SchemaFixture.GetAsync("schema", admin)).Json).ShouldBe(["author"]);

        // The token's URL is filled from the caller's own read, so one who may not read the slug could never get it.
        var role = await AdminFixture.SendAsync(admin, HttpMethod.Post, "roles", """
            { "name": "author-names", "grants": [ { "permission": "schema.read" }, { "permission": "content.author.read", "constraints": { "fields": ["name"] } } ] }
            """);
        role.Status.ShouldBe(HttpStatusCode.Created, role.Body?.ToJsonString());
        using var reader = await host.AsUserAsync(await host.CreateUserAsync("author-names", cancellationToken: TestContext.Current.CancellationToken));
        var narrow = (await SchemaFixture.GetAsync("schema", reader)).Json;
        Names(narrow["types"]!).ShouldBe(["author"]);
        Previewable(narrow).ShouldBeEmpty();
    }

    private static List<string> Previewable(JsonNode schema) =>
        [.. schema["types"]!.AsArray().Where(type => type!["previewable"]!.GetValue<bool>()).Select(type => type!["name"]!.GetValue<string>())];

    private static readonly JsonSerializerOptions SdkJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static List<string> Names(JsonNode array) => [.. array.AsArray().Select(item => item!["name"]!.GetValue<string>())];

    // The problem without what names the type or the request.
    private static string Problem(JsonNode problem, string type)
    {
        var copy = problem.DeepClone().AsObject();
        copy.Remove("traceId");
        copy.Remove("instance");
        return copy.ToJsonString().Replace(type, "{type}", StringComparison.Ordinal);
    }

    private static async Task<(string Text, string? ETag)> SnapshotAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri(AdminFixture.Root + "schema/snapshot", UriKind.Relative), TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");
        return (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), response.Headers.ETag?.ToString());
    }

    private static void ShouldMatchStoredDocument(JsonNode actual, string name, [CallerFilePath] string callerPath = "")
    {
        var text = actual.ToJsonString(Indented);
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(callerPath)!, "Snapshots", name), text + "\n", new UTF8Encoding(false));
            return;
        }

        var stored = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Management", "Snapshots", name));
        text.ShouldBe(stored.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n'));
    }
}
