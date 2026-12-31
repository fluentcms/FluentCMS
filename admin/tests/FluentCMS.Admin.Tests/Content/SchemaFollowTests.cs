using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Admin.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// A session open while the schema of the host changes (ADR 0017, #4312): the answers to what the user does name the schema
// they were served under, and the shell reads it again when that is another one.
public sealed class SchemaFollowTests : ContentFormTestContext
{
    private const string SignedInUser = "0193a1b2-0000-7000-8000-000000000001";

    private readonly MovableTime _time = new();

    public SchemaFollowTests()
    {
        Services.AddSingleton<TimeProvider>(_time);
        Management.SchemaVersion = "first";
        Management.SetTypes(MainSite, Article());
    }

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    private static CancellationToken Token => Xunit.TestContext.Current.CancellationToken;

    [Fact]
    public async Task ATypeAddedAppearsInTheNavigationAndIsEditedAndARetiredOneLeaves()
    {
        var app = Load("content/article");
        Links(app).ShouldBe(["Article"]);
        Serve("second", Article(), Event("title"));

        await AnswerAsync(app);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));
        await app.InvokeAsync(() => Navigation.NavigateTo("content/event/new"));
        app.WaitForAssertion(() => Editor(app, "title").ShouldNotBeNull());
        app.Settle();
        Input(app, "title").Input("Launch");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Path.ShouldBe("content/event"));
        Content.Writes[0].Body["title"]!.GetValue<string>().ShouldBe("Launch");
        app.WaitForAssertion(() => Navigation.Uri.ShouldNotEndWith("/new"));

        await app.InvokeAsync(() => Navigation.NavigateTo("content/event"));
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Event"));
        Serve("third", Article());
        await AnswerAsync(app);
        _time.Advance(SchemaFollower.Gap);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article"]));
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe(Text("Content.List.NotFoundHeading")));
        Management.Count("schema").ShouldBe(3);
    }

    [Fact]
    public async Task AListFollowsTheFieldsOfItsType()
    {
        Content.Add("event", new JsonObject { ["title"] = "Launch", ["place"] = "Oslo" });
        Management.SetTypes(MainSite, Event("title", "place"));
        var app = Load("content/event?columns=place");
        app.WaitForAssertion(() => Headers(app).ShouldContain("Place"));

        Serve("second", Event("title", "city"));
        await AnswerAsync(app);

        app.WaitForAssertion(() => Headers(app).ShouldNotContain("Place"));
        app.WaitForAssertion(() => app.FindAll("#columns-menu .fl-menu__item").Select(item => item.TextContent.Trim()).ShouldContain("City"));
    }

    [Fact]
    public async Task TheOriginOfATypeIsHeld()
    {
        var type = Event("title");
        type["origin"] = "runtime";
        Management.SetTypes(MainSite, Article(), type);
        var app = Load("");

        var types = OnRenderer(() => Context.Schema).ShouldNotBeNull().Types;

        types.Select(item => (item.Name, item.Origin)).ShouldBe([("article", null), ("event", "runtime")]);
        await AnswerAsync(app);
        Management.Count("schema").ShouldBe(1);
    }

    // Neither a host whose schema stays nor one that sends no version causes a read, whatever the user does.
    [Theory]
    [InlineData("first")]
    [InlineData(null)]
    public async Task WithoutAChangeNothingIsReadAgain(string? version)
    {
        Management.SchemaVersion = version;
        var app = Load("content/article");

        await AnswerAsync(app);
        await AnswerAsync(app);
        _time.Advance(TimeSpan.FromHours(1));

        (Management.Count("schema"), Management.Count("me/access")).ShouldBe((1, 1));
    }

    [Fact]
    public async Task ABurstOfAnswersCausesOneRead()
    {
        var app = Load("");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith("/schema", StringComparison.Ordinal) ? held.Task : null;
        Serve("second", Article(), Event("title"));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AnswerAsync(app)));
        await AnswerAsync(app);
        held.SetResult();

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));
        await AnswerAsync(app);
        (Management.Count("schema"), Management.Count("me/access")).ShouldBe((2, 2));
    }

    // Two instances of one host take a change some seconds apart, and the answers come from either.
    [Fact]
    public async Task AnswersOfTheSchemaJustLeftCauseNoReadUntilThePauseIsOver()
    {
        var app = Load("");
        Serve("second", Article(), Event("title"));
        await AnswerAsync(app);
        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));

        for (var turn = 0; turn < 3; turn++)
        {
            Management.SchemaVersion = "first";
            await AnswerAsync(app);
            Management.SchemaVersion = "second";
            await AnswerAsync(app);
        }

        Management.Count("schema").ShouldBe(2);
        _time.Advance(SchemaFollower.Pause);
        app.Settle();
        Management.Count("schema").ShouldBe(2);

        Serve("first", Article());
        await AnswerAsync(app);
        app.WaitForAssertion(() => Links(app).ShouldBe(["Article"]));
    }

    // Three instances, or two changes in a row, whose answers come in turn: each version is read once in the pause, and no two
    // reads follow each other within the gap.
    [Fact]
    public async Task AnswersOfThreeSchemasInTurnCauseNoReadAfterRead()
    {
        var app = Load("");
        Serve("second", Article(), Event("title"));
        await AnswerAsync(app);
        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));

        for (var turn = 0; turn < 3; turn++)
        {
            foreach (var version in (string[])["third", "first", "second"])
            {
                Management.SchemaVersion = version;
                await AnswerAsync(app);
            }
        }

        Management.SchemaVersion = "third";
        await AnswerAsync(app);
        Management.Count("schema").ShouldBe(2);
        _time.Advance(SchemaFollower.Gap);
        app.WaitForAssertion(() => Management.Count("schema").ShouldBe(3));
        app.Settle();

        for (var turn = 0; turn < 3; turn++)
        {
            foreach (var version in (string[])["first", "second", "third"])
            {
                Management.SchemaVersion = version;
                await AnswerAsync(app);
                _time.Advance(TimeSpan.FromMilliseconds(500));
            }
        }

        app.Settle();
        Management.Count("schema").ShouldBe(3);
    }

    // A change taken back within the pause is followed once it is over, without another answer.
    [Fact]
    public async Task AChangeTakenBackIsFollowedAfterThePause()
    {
        var app = Load("");
        Serve("second", Article(), Event("title"));
        await AnswerAsync(app);
        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));

        Serve("first", Article());
        await AnswerAsync(app);
        Links(app).ShouldBe(["Article", "Event"]);
        _time.Advance(SchemaFollower.Pause);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article"]));
    }

    [Fact]
    public async Task AReadThatFailsIsMadeAgainByAnAnswerAfterThePauseOnly()
    {
        var app = Load("");
        Serve("second", Article(), Event("title"));
        Management.Answer = (_, path) => path == "schema" ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null;
        await AnswerAsync(app);
        app.WaitForAssertion(() => Management.Count("schema").ShouldBe(2));
        app.Settle();
        Links(app).ShouldBe(["Article"]);
        Management.Answer = null;

        _time.Advance(SchemaFollower.Pause);
        app.Settle();
        Management.Count("schema").ShouldBe(2);
        await AnswerAsync(app);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));
        Management.Count("schema").ShouldBe(3);
    }

    [Fact]
    public async Task AFormOfATypeThatChangedSaysSoAndKeepsWhatWasTyped()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Typed");

        Serve("second", Type("article", fields: [Field("title"), Field("subtitle")]));
        await AnswerAsync(app);

        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Added.Title")));
        Input(app, "title").GetAttribute("value").ShouldBe("Typed");
        Editor(app, "subtitle").ShouldBeNull();
        Save(app);
        app.WaitForAssertion(() => Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Typed"));
    }

    // The server refuses a body with a name the type no longer has, so it is left out, and a required one stops no publish.
    [Fact]
    public async Task AFormIsSavedAfterAFieldOfItsTypeIsRemoved()
    {
        var subtitle = Field("subtitle");
        subtitle["validation"] = new JsonObject { ["required"] = true };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), subtitle]));
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello", ["subtitle"] = "Old" });
        var app = Load($"content/article/{id:D}");
        Input(app, "title").Input("Typed");

        Serve("second", Article());
        await AnswerAsync(app);
        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Removed.Title")));
        Input(app, "subtitle").Input("");
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        Content.Writes[0].Body.ToJsonString().ShouldBe("""{"title":"Typed"}""");
        app.WaitForAssertion(() => Toasts(app).ShouldNotBeEmpty());
        Problems(app).ShouldBeEmpty();
        Input(app, "title").GetAttribute("value").ShouldBe("Typed");

        app.Settle();
        HeaderButton(app, "Publish").Click();
        app.WaitForAssertion(() => Content.Writes[^1].Path.ShouldEndWith("/publish"));
    }

    // In a component, in a block and in a block of that block.
    [Fact]
    public async Task AFormIsSavedAfterAFieldOfItsComponentOrBlockIsRemoved()
    {
        var article = Type("article", fields:
        [
            Field("title"),
            Field("seo", "component", settings: new JsonObject { ["component"] = "seo" }),
            Field("sections", "blocks", settings: new JsonObject { ["blocks"] = new JsonArray("band") }),
        ]);
        Management.SetTypes(MainSite, article);
        ServeParts("metaDescription", "note");
        var id = Content.Add("article", JsonNode.Parse("""
            {
              "title": "Hello",
              "seo": { "metaTitle": "M", "metaDescription": "D" },
              "sections": [{ "type": "band", "id": "bandAAAAAAAA", "title": "B", "note": "N", "cards": [{ "type": "card", "id": "cardAAAAAAAA", "title": "C", "note": "N" }] }]
            }
            """)!.AsObject());
        var app = Load($"content/article/{id:D}");
        var editor = await app.InvokeAsync(() => app.FindComponents<FieldEditorBase>().First(found => found.Instance.Field.Name == "title"));
        editor.Find("input").Input("Typed");

        Management.SetTypes(MainSite, article.DeepClone().AsObject());
        ServeParts();
        Management.SchemaVersion = "second";
        await AnswerAsync(app);
        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Removed.Title")));
        Save(app);

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        JsonNode.DeepEquals(Content.Writes[0].Body, JsonNode.Parse("""
            {
              "title": "Typed",
              "seo": { "metaTitle": "M" },
              "sections": [{ "type": "band", "id": "bandAAAAAAAA", "title": "B", "cards": [{ "type": "card", "id": "cardAAAAAAAA", "title": "C" }] }]
            }
            """)).ShouldBeTrue(Content.Writes[0].Body.ToJsonString());

        void ServeParts(string? ofComponent = null, string? ofBlock = null)
        {
            JsonObject[] component = ofComponent is null ? [Field("metaTitle")] : [Field("metaTitle"), Field(ofComponent)];
            JsonObject[] block = ofBlock is null ? [Field("title")] : [Field("title"), Field(ofBlock)];
            Management.Schemas[MainSite]["components"] = new JsonArray(Type("seo", "component", fields: component));
            Management.Schemas[MainSite]["blocks"] = new JsonArray(
                Type("band", "block", fields: [.. block.Select(field => field.DeepClone().AsObject()), Field("cards", "blocks", settings: new JsonObject { ["blocks"] = new JsonArray("card") })]),
                Type("card", "block", fields: block));
        }
    }

    // A block whose type is gone is still sent, and the server refuses it, so the form names it until it is taken out.
    [Theory]
    [InlineData("card", true)]
    [InlineData("band", false)]
    public async Task AFormNamesTheBlockWhoseTypeIsGone(string held, bool named)
    {
        Serve("first", "band", "card");
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello", ["sections"] = new JsonArray(new JsonObject { ["type"] = held, ["id"] = "heldAAAAAAAA", ["title"] = "B" }) });
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));

        Serve("second", "band");
        await AnswerAsync(app);

        app.WaitForAssertion(() => OnRenderer(() => Context.Schema)!.Blocks.Count.ShouldBe(1));
        app.WaitForAssertion(() => Notices(app).Any(notice => notice.StartsWith(Text("Content.Form.Type.Block.Title"), StringComparison.Ordinal) && notice.Contains("Card")).ShouldBe(named));

        void Serve(string version, params string[] blocks)
        {
            Management.SetTypes(MainSite, Type("article", fields: [Field("title"), Field("sections", "blocks", settings: new JsonObject { ["blocks"] = new JsonArray([.. blocks.Select(block => JsonValue.Create(block))]) })]));
            Management.Schemas[MainSite]["blocks"] = new JsonArray([.. blocks.Select(block => Type(block, "block", fields: Field("title")))]);
            Management.SchemaVersion = version;
        }
    }

    // The changes a session left in the browser may hold a block whose type went before the form was opened again.
    [Fact]
    public async Task AFormOpenedLaterNamesTheBlockItsRestoredChangesHold()
    {
        Serve("first", "card");
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));
        app.Settle();
        app.FindAll("main button").First(button => button.TextContent.Trim() == "Add Card").Click();
        app.Settle();
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync(SignedInUser);

        Serve("second", "band");
        await using var tab = new Tab(Storage, Management);
        var again = tab.Load($"content/article/{id:D}");

        again.WaitForAssertion(() => Notices(again).ShouldContain(notice => notice.StartsWith(Text("Content.Form.Type.Block.Title"), StringComparison.Ordinal) && notice.Contains("Card")));

        void Serve(string version, string block)
        {
            Management.SetTypes(MainSite, Type("article", fields: [Field("title"), Field("sections", "blocks", settings: new JsonObject { ["blocks"] = new JsonArray(block) })]));
            Management.Schemas[MainSite]["blocks"] = new JsonArray(Type(block, "block", fields: Field("title")));
            Management.SchemaVersion = version;
        }
    }

    // The node of a retired block that the entry was read with is taken back by the server, and one of the same type beside it is not.
    [Theory]
    [InlineData("one", null)]
    [InlineData("two", "card")]
    public void ABlockTheEntryWasReadWithIsNoneOfTheChangesPutBack(string id, string? gone)
    {
        var story = new SchemaTypeDescription { Name = "article", Kind = "collection", Fields = [new SchemaFieldDescription { Name = "story", Type = "richText", Validation = new(), Settings = [] }] };
        var schema = new SchemaDescription { Types = [story], Components = [], Blocks = [] };

        SchemaChanges.GoneBlocks("article", Values(id), Values("one"), schema, schema).Select(block => block.Name).ShouldBe(gone is null ? [] : [gone]);

        static JsonObject Values(string id) => new()
        {
            ["story"] = JsonNode.Parse($$$"""{"type":"doc","content":[{"type":"inlineBlock","attrs":{"blockType":"card","id":"{{{id}}}"}}]}"""),
        };
    }

    // The schema says what holds blocks, since a json field may hold what only looks like one.
    [Theory]
    [InlineData("""{"sections":[{"type":"band","cards":[{"type":"card"}]}]}""", "card")]
    [InlineData("""{"seo":{"sections":[{"type":"card"}]}}""", "card")]
    [InlineData("""{"seo":[{"sections":[{"type":"card"}]}]}""", "card")]
    [InlineData("""{"story":{"type":"doc","content":[{"type":"paragraph","content":[{"type":"inlineBlock","attrs":{"blockType":"card","data":{}}}]}]}}""", "card")]
    [InlineData("""{"data":[{"type":"card"}],"story":{"type":"doc","content":[{"type":"card"}]}}""", null)]
    public void ABlockIsFoundWhereTheSchemaPutsOne(string values, string? gone)
    {
        SchemaTypeDescription Part(string name, params (string Name, string Type)[] fields) => new()
        {
            Name = name,
            Kind = "collection",
            Fields = [.. fields.Select(field => new SchemaFieldDescription { Name = field.Name, Type = field.Type, Validation = new(), Settings = new JsonObject { ["component"] = "seo" } })],
        };
        var article = Part("article", ("sections", "blocks"), ("seo", "component"), ("story", "richText"), ("data", "json"));
        var before = new SchemaDescription { Types = [article], Components = [Part("seo", ("sections", "blocks"))], Blocks = [Part("band", ("cards", "blocks")), Part("card")] };
        var after = new SchemaDescription { Types = [article], Components = before.Components, Blocks = [Part("band")] };

        SchemaChanges.GoneBlocks("article", JsonNode.Parse(values)!.AsObject(), [], before, after).Select(block => block.Name).ShouldBe(gone is null ? [] : [gone]);
    }

    // A new type that points to the article adds the other side of its relation to it, and no form shows the rest.
    [Fact]
    public async Task AFormSaysNothingOfWhatItDoesNotShow()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        var article = Article();
        article["reverseRelations"] = new JsonArray(new JsonObject { ["name"] = "events", ["sourceType"] = "event", ["sourceField"] = "article" });
        (article["maxVersions"], article["trashRetentionDays"], article["titleField"]) = (5, 7, "title");
        (article["fields"]![0]!["indexed"], article["fields"]![0]!["searchable"]) = (true, true);

        Serve("second", article, Event("title"));
        await AnswerAsync(app);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));
        app.Settle();
        Notices(app).ShouldBeEmpty();
    }

    // The change of a component is one of the types that hold it, and the change of another type is none.
    [Fact]
    public async Task AFormSaysNothingOfAChangeThatIsNotOfItsType()
    {
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), Field("seo", "component", settings: new JsonObject { ["component"] = "seo" })]));
        Management.Schemas[MainSite]["components"] = new JsonArray(Type("seo", "component", fields: Field("metaTitle")));
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        Serve("second", Type("article", fields: [Field("title"), Field("seo", "component", settings: new JsonObject { ["component"] = "seo" })]), Event("title"));
        await AnswerAsync(app);
        app.WaitForAssertion(() => Links(app).ShouldBe(["Article", "Event"]));
        app.Settle();
        Notices(app).ShouldBeEmpty();

        Management.Schemas[MainSite]["components"] = new JsonArray(Type("seo", "component", fields: [Field("metaTitle"), Field("metaDescription")]));
        Management.SchemaVersion = "third";
        await AnswerAsync(app);
        _time.Advance(SchemaFollower.Gap);

        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Added.Title")));
    }

    // The page of an entry, of a singleton, whose route is its type's, and the panel of a list.
    [Theory]
    [InlineData("entry")]
    [InlineData("singleton")]
    [InlineData("panel")]
    public async Task AFormOfATypeThatIsRetiredSaysSoAndKeepsWhatWasTyped(string place)
    {
        Management.SetTypes(MainSite, Article(), Type("event", place == "singleton" ? "singleton" : "collection", fields: Field("title")));
        var id = Content.Add("event", new JsonObject { ["title"] = "Launch" });
        var app = Load(place == "entry" ? $"content/event/{id:D}" : "content/event");
        if (place == "panel")
        {
            app.WaitForAssertion(() => app.FindAll("tbody button[aria-haspopup='dialog']").ShouldNotBeEmpty());
            app.Find("tbody button[aria-haspopup='dialog']").Click();
        }

        app.WaitForAssertion(() => Editor(app, "title").ShouldNotBeNull());
        app.Settle();
        Input(app, "title").Input("Typed");

        Serve("second", Article());
        await AnswerAsync(app);

        app.WaitForAssertion(() => Links(app).ShouldBe(["Article"]));
        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Gone.Title")));
        Input(app, "title").GetAttribute("value").ShouldBe("Typed");
    }

    private static JsonObject Article() => Type("article", fields: Field("title"));

    private static JsonObject Event(params string[] fields) => Type("event", fields: [.. fields.Select(name => Field(name))]);

    private void Serve(string version, params JsonObject[] types)
    {
        Management.SetTypes(MainSite, types);
        Management.SchemaVersion = version;
    }

    // Any answer of the API tells, as those to what the user does.
    private Task<MyPreferences> AnswerAsync(IRenderedComponent<AdminApp> app) =>
        app.InvokeAsync(() => Services.GetRequiredService<ManagementClient>().GetMyPreferencesAsync(Token));

    private static string[] Links(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#admin-nav a[href*='content/'] .fl-navigation__label").Select(link => link.TextContent.Trim())];

    private static string[] Headers(IRenderedComponent<AdminApp> app) => [.. app.FindAll("thead th").Select(header => header.TextContent.Trim())];

    private static string[] Notices(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll(".fl-alert--warning").Select(alert => alert.TextContent.Trim())];

    // A new page load of the same tab after a new sign-in: its sessionStorage and server, its own services and renderer.
    private sealed class Tab : ContentFormTestContext
    {
        public Tab(MemorySessionStorage storage, FakeManagementServer management) => (Storage, Management) = (storage, management);

        public new IRenderedComponent<AdminApp> Load(string route) => base.Load(route);
    }
}
