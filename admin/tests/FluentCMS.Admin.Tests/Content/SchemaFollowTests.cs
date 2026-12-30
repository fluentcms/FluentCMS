using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// A session open while the schema of the host changes (ADR 0017, #4312): the answers to what the user does name the schema
// they were served under, and the shell reads it again when that is another one.
public sealed class SchemaFollowTests : ContentFormTestContext
{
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

        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Changed.Title")));
        Input(app, "title").GetAttribute("value").ShouldBe("Typed");
        Editor(app, "subtitle").ShouldBeNull();
        Save(app);
        app.WaitForAssertion(() => Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Typed"));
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

        app.WaitForAssertion(() => Notices(app).ShouldHaveSingleItem().ShouldStartWith(Text("Content.Form.Type.Changed.Title")));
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
}
