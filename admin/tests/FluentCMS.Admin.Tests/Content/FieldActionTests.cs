using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using Bunit.TestDoubles;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// What an action on a field answers and which value fits a field (spec 5.5).
public sealed class FieldActionTests
{
    // The contract's result for another locale (#3513): it names the locale, and the results of before name none.
    [Fact]
    public void ReplaceInNamesItsLocaleAndTheOtherResultsNameNone()
    {
        var value = JsonValue.Create("ailleurs");

        var elsewhere = FluentCMS.Admin.Actions.FieldActionResult.ReplaceIn("fr", value);

        (elsewhere.Replaces, elsewhere.Locale, elsewhere.Value).ShouldBe((true, "fr", (JsonNode?)value));
        FluentCMS.Admin.Actions.FieldActionResult.Replace(value).Locale.ShouldBeNull();
        FluentCMS.Admin.Actions.FieldActionResult.Unchanged.Locale.ShouldBeNull();
        Should.Throw<ArgumentException>(() => FluentCMS.Admin.Actions.FieldActionResult.ReplaceIn(" ", value));
    }

    // The shape a field action's value must have for the field: a field of several takes an array of values of its type, and
    // a number field a number.
    [Theory]
    [InlineData("text", false, "\"a\"", true)]
    [InlineData("text", false, "[\"a\"]", false)]
    [InlineData("text", true, "[\"a\", \"b\"]", true)]
    [InlineData("text", true, "\"a\"", false)]
    [InlineData("text", true, "[\"a\", 1]", false)]
    [InlineData("text", true, "[\"a\", null]", false)]
    [InlineData("integer", false, "4", true)]
    [InlineData("integer", false, "\"4\"", false)]
    [InlineData("integer", true, "[4, 5]", true)]
    [InlineData("integer", true, "4", false)]
    [InlineData("decimal", false, "4.5", true)]
    [InlineData("decimal", false, "\"4.5\"", false)]
    [InlineData("decimal", false, "true", false)]
    [InlineData("boolean", false, "false", true)]
    [InlineData("boolean", false, "\"false\"", false)]
    [InlineData("relation", false, "{ \"id\": 1 }", true)]
    [InlineData("integer", false, "null", true)]
    public void AValueFitsAFieldOnlyInTheShapeOfItsType(string type, bool multiple, string json, bool fits) =>
        FieldValues.Fits(new SchemaFieldDescription { Name = "value", Type = type, Multiple = multiple, Validation = new() }, JsonNode.Parse(json)).ShouldBe(fits);
}

// The field actions of the admin halves in the form (A-38, spec 5.1), through the sample half: the menu of a field whose type
// an enabled half's action names, on the fields its FieldsFrom names and that the caller may change; the half loaded when
// the menu first opens; and a result that goes into the draft as an unsaved change, or leaves it as it was.
public sealed class FieldActionFormTests : ContentFormTestContext
{
    private const string Sample = "FluentCMS.Admin.Plugins.Sample.";
    private const string FieldsRead = "reviews/fields";

    private readonly SampleLoader loader = new();
    private readonly List<string?> fieldReads = [];
    private readonly Guid review;
    private readonly Guid other;

    public FieldActionFormTests()
    {
        Management.SetTypes(MainSite, Type("review", fields: [Field("title"), Field("body", "longText"), Field("rating", "integer")]));
        review = Content.Add("review", new JsonObject { ["title"] = "great", ["body"] = "A fine place.", ["rating"] = 4 });
        other = Content.Add("review", new JsonObject { ["title"] = "poor", ["body"] = "Cold soup.", ["rating"] = 1 });
        var content = Management.Respond;
        Management.Respond = (request, path, body) => path == FieldsRead ? FieldsAnswer(request) : content?.Invoke(request, path, body);
    }

    [Fact]
    public void TheSampleHalfsActionShowsOnItsFieldTypesAndItsHalfLoadsWhenTheMenuFirstOpens()
    {
        var app = LoadReview(Reviews);

        Menus(app).ShouldBe(["title", "body"]);
        loader.Loads.ShouldBe(0);

        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Shout"]));
        loader.Loads.ShouldBe(1);
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();

        Run(app, "title", "Shout");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("GREAT"));
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeTrue();
        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.Changed", "Shout", "Title")));
        Content.Writes.ShouldBeEmpty();

        Open(app, "body");
        app.WaitForAssertion(() => Items(app, "body").ShouldBe(["Shout"]));
        loader.Loads.ShouldBe(1);

        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Body["title"]!.GetValue<string>().ShouldBe("GREAT"));
    }

    [Fact]
    public void AnActionThatAsksIsConfirmedFirstAndItsCancelLeavesTheDraft()
    {
        var app = LoadReview(Reviews with { FieldActions = [Declared("ClearFieldAction", "clear")] });
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Clear"]));

        Run(app, "title", "Clear");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Clear").Instance.Open).ShouldBeTrue());
        Dialog(app, "Clear").Find("p").TextContent.ShouldBe("Clear title?");
        Answer(app, "Clear", Text("Content.FieldActions.Cancel"));

        app.WaitForAssertion(() => OnRenderer(() => app.FindComponents<FlDialog>().Any(found => found.Instance.Open)).ShouldBeFalse());
        Input(app, "title").GetAttribute("value").ShouldBe("great");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();

        Run(app, "title", "Clear");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Clear").Instance.Open).ShouldBeTrue());
        Answer(app, "Clear", "Clear");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBeNullOrEmpty());
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeTrue();
    }

    // The "…" of a label says the item asks first; the texts about what the action did name it without.
    [Fact]
    public void TheToastNamesAnActionThatAsksWithoutItsEllipsis()
    {
        var app = LoadReview(Reviews with { FieldActions = [Declared("AskingFieldAction", "asking")] });
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Rewrite…"]));

        Run(app, "title", "Rewrite…");

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.Changed", "Rewrite", "Title")));
    }

    [Theory]
    [InlineData("ThrowingFieldAction", "throw", "Throw", "Content.FieldActions.Failed")]
    [InlineData("ObjectFieldAction", "object", "Object", "Content.FieldActions.WrongValue")]
    public void AnActionThatFailsOrGivesAValueTheFieldDoesNotTakeSaysSoAndLeavesTheDraft(string type, string name, string label, string said)
    {
        var app = LoadReview(Reviews with { FieldActions = [Declared(type, name)] });
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe([label]));

        Run(app, "title", label);

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text(said)));
        Input(app, "title").GetAttribute("value").ShouldBe("great");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
    }

    [Fact]
    public void AnActionThatDoesNotApplyToTheFieldIsLeftOut()
    {
        var app = LoadReview(Reviews with { FieldActions = [Declared("NeverFieldAction", "never")] });

        Open(app, "title");

        app.WaitForAssertion(() => Menu(app, "title").Find(".fl-menu__item").TextContent.Trim().ShouldBe(Text("Content.FieldActions.None")));
        Items(app, "title").ShouldBeEmpty();
    }

    [Fact]
    public void FieldsFromNamesTheFieldsBeforeTheHalfLoadsAndIsReadOnce()
    {
        var app = LoadReview(Reviews with { FieldActions = [Declared("ShoutAction", "shout", fieldsFrom: FieldsRead + "#fields")] });

        app.WaitForAssertion(() => Menus(app).ShouldBe(["body"]));
        fieldReads.ShouldHaveSingleItem();
        loader.Loads.ShouldBe(0);
    }

    [Fact]
    public void AFieldTheCallerMayNotChangeHasNoActions()
    {
        Management.Access[MainSite]["types"]!["review"]!["updatableFields"] = new JsonArray("body", "rating");

        var app = LoadReview(Reviews);

        Menus(app).ShouldBe(["body"]);
    }

    [Fact]
    public void ACallerWhoMayNotChangeTheEntryHasNoActionsAndReadsNoFieldsFrom()
    {
        Management.Access[MainSite]["types"]!["review"]!["update"] = false;

        var app = LoadReview(Reviews with { FieldActions = [Declared("ShoutAction", "shout", fieldsFrom: FieldsRead + "#fields")] });

        Menus(app).ShouldBeEmpty();
        fieldReads.ShouldBeEmpty();
    }

    // The result of an action asked on one entry never reaches the next entry the form shows.
    [Fact]
    public async Task AResultThatComesAfterTheFormLoadedAnotherEntryIsDropped()
    {
        HeldFieldAction.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        HeldFieldAction.Answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = LoadReview(Reviews with { FieldActions = [Declared("HeldFieldAction", "held")] });
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Held"]));
        Run(app, "title", "Held");

        Navigation.NavigateTo($"content/review/{other:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("poor"));
        HeldFieldAction.Release.SetResult();
        await HeldFieldAction.Answered.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);

        // The menu's continuation after the action is posted to the renderer, which these calls let run first.
        app.Settle();
        app.Settle();
        Toasts(app).ShouldNotContain(text => text.StartsWith("Held changed", StringComparison.Ordinal));
        Input(app, "title").GetAttribute("value").ShouldBe("poor");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
    }

    // An action that throws ObjectDisposedException once its menu went with the entry was stopped, not failed.
    [Fact]
    public async Task AnActionThatFindsItsFormGoneIsNotAFailure()
    {
        DisposedFieldAction.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DisposedFieldAction.Thrown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = LoadReview(Reviews with { FieldActions = [Declared("DisposedFieldAction", "disposed")] });
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Disposed"]));
        Run(app, "title", "Disposed");

        Navigation.NavigateTo($"content/review/{other:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("poor"));
        DisposedFieldAction.Release.SetResult();
        await DisposedFieldAction.Thrown.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);

        app.Settle();
        app.Settle();
        Toasts(app).ShouldNotContain(Text("Content.FieldActions.Failed"));
    }

    // Without unsaved changes the form moves to the locale at once; the value is an unsaved change there, and the locale the
    // form showed keeps its value.
    [Fact]
    public void AValueForAnotherLocaleMovesTheFormThereAsAnUnsavedChange()
    {
        var app = LoadTwoLocales();

        RunElsewhere(app);

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=fr"));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("ailleurs"));
        Input(app, "body").GetAttribute("value").ShouldBe("Un bel endroit.");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeTrue();
        ElsewhereFieldAction.InSidePanel[review].ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();

        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Locale.ShouldBe("fr"));
        Content.Writes[0].Body["title"]!.GetValue<string>().ShouldBe("ailleurs");
    }

    // A declined leave keeps the locale shown as the user left it, drops the value and says so.
    [Fact]
    public void ADeclinedLeaveDropsTheValueAndSaysSo()
    {
        var app = LoadTwoLocales();
        Input(app, "body").Input("Mine");

        RunElsewhere(app);
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Leave.Title")).Instance.Open).ShouldBeTrue());
        Answer(app, Text("Content.Form.Leave.Title"), Text("Content.Form.Leave.Cancel"));

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.Stayed", "Elsewhere", "fr")));
        Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=en");
        Input(app, "body").GetAttribute("value").ShouldBe("Mine");
        Input(app, "title").GetAttribute("value").ShouldBe("great");
    }

    // A confirmed leave gives the change up in the locale it was typed in, and the other locale shows as it is stored. bUnit ends
    // the navigation the question held off the renderer's thread, so the router does not draw it (NavigationEnd); the same
    // address again, which nothing holds now, draws it.
    [Fact]
    public async Task AConfirmedLeaveShowsTheOtherLocaleWithoutTheChange()
    {
        var app = LoadTwoLocales();
        var body = Input(app, "body").GetAttribute("value");
        Input(app, "body").Input("Mine");

        var pages = Services.GetRequiredService<BunitNavigationManager>();
        var ended = pages.Records().Length;
        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Leave.Title")).Instance.Open).ShouldBeTrue());
        Answer(app, Text("Content.Form.Leave.Title"), Text("Content.Form.Leave.Confirm"));
        await pages.EndedAsync(ended, NavigationState.Succeeded);
        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("génial"));
        Input(app, "body").GetAttribute("value").ShouldBe("Un bel endroit.");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
        Navigation.NavigateTo($"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("great"));
        Input(app, "body").GetAttribute("value").ShouldBe(body);
        Content.Writes.ShouldBeEmpty();
    }

    // Two menus' values that come in before French has loaded, while the shell still reads its schema: the second replaces
    // the first, so only it goes in.
    [Fact]
    public void ASecondValueReplacesOneThatWaits()
    {
        var app = LoadTwoLocales();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = 1;
        Management.HoldPath = path => path.StartsWith("/api/management/v1/schema", StringComparison.Ordinal) && Interlocked.Exchange(ref holding, 0) == 1 ? held.Task : null;

        RunElsewhere(app);
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=fr"));
        Open(app, "body");
        app.WaitForAssertion(() => Items(app, "body").ShouldBe(["Elsewhere"]));
        Run(app, "body", "Elsewhere");
        app.Settle();
        holding.ShouldBe(0);
        held.SetResult();

        app.WaitForAssertion(() => Input(app, "body").GetAttribute("value").ShouldBe("ailleurs"));
        Input(app, "title").GetAttribute("value").ShouldBe("génial");
        Toasts(app).ShouldBe([Text("Content.FieldActions.ChangedIn", "Elsewhere", "Body", "fr")]);
        Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=fr");
    }

    // A draft of French kept from an ended session holds the title: the value replaces it, and the form says so.
    [Fact]
    public async Task AValueThatReplacesTheTextOfAKeptDraftSaysSo()
    {
        var app = LoadTwoLocales();
        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("génial"));
        Input(app, "title").Input("gardé");
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync("0193a1b2-0000-7000-8000-000000000001");
        Navigation.NavigateTo($"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("great"));

        RunElsewhere(app);

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("ailleurs"));
        Toasts(app).ShouldContain(Text("Content.FieldActions.ChangedInKept", "Elsewhere", "Title", "fr"));
    }

    // The draft keeps only the fields the user changed, so a title another editor changed meanwhile is not taken for the
    // user's kept text.
    [Fact]
    public async Task AValueOverAFieldAnotherEditorChangedSinceTheDraftDoesNotSayItReplacedKeptText()
    {
        var app = LoadTwoLocales();
        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => Input(app, "body").GetAttribute("value").ShouldBe("Un bel endroit."));
        Input(app, "body").Input("gardé");
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync("0193a1b2-0000-7000-8000-000000000001");
        Navigation.NavigateTo($"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("great"));
        Content.ChangeElsewhere(review, "title", "le leur", locale: "fr");

        RunElsewhere(app);

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("ailleurs"));
        Input(app, "body").GetAttribute("value").ShouldBe("gardé");
        Toasts(app).ShouldContain(Text("Content.FieldActions.ChangedIn", "Elsewhere", "Title", "fr"));
    }

    // The locale the value is for cannot be loaded: the value goes, and the form says so.
    [Fact]
    public void AValueForALocaleThatFailsToLoadIsDroppedWithAMessage()
    {
        var app = LoadTwoLocales();
        Management.Answer = (method, path) => method == HttpMethod.Get && path == $"content/review/{review:D}" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;

        RunElsewhere(app);

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.DroppedNotLoaded", "Elsewhere", "fr")));
        Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=fr");
    }

    // An entry not created yet has no other locale to move to: the value is refused, and the form stays where it is.
    [Fact]
    public void AValueForAnotherLocaleOnANewEntryIsRefused()
    {
        var app = LoadTwoLocales("content/review/new");
        var before = Navigation.Uri;

        RunElsewhere(app);

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.LocaleRefused", "fr")));
        Navigation.Uri.ShouldBe(before);
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
    }

    // A type that is not localized has one value per field, so a value for a locale is refused.
    [Fact]
    public void AValueForALocaleOfATypeThatIsNotLocalizedIsRefused()
    {
        Management.AddLocale(MainSite, "fr", 1);
        ElsewhereFieldAction.Locale = "fr";
        var app = LoadReview(Reviews with { FieldActions = [Declared("ElsewhereFieldAction", "elsewhere")] });
        var before = Navigation.Uri;

        RunElsewhere(app);

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.LocaleRefused", "fr")));
        Navigation.Uri.ShouldBe(before);
        Input(app, "title").GetAttribute("value").ShouldBe("great");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
    }

    // A menu without OnResultIn, as a host that does not move between locales draws it, refuses a value for another locale.
    [Fact]
    public void AMenuWithoutOnResultInRefusesAValueForAnotherLocale()
    {
        var app = LoadTwoLocales();
        var declared = Reviews with { FieldActions = [Declared("ElsewhereFieldAction", "elsewhere")] };
        var context = OnRenderer(() => Menu(app, "title").Instance.Context);
        var changed = new List<JsonNode?>();
        var menu = Render<FieldActionMenu>(parameters => parameters
            .Add(component => component.Actions, [(declared, declared.FieldActions[0])])
            .Add(component => component.FieldLabel, "Title")
            .Add(component => component.Context, context)
            .Add(component => component.OnResult, changed.Add));

        _ = menu.InvokeAsync(() => menu.FindComponents<FlButton>()[0].Instance.OnClick.InvokeAsync());
        menu.WaitForAssertion(() => menu.FindComponents<FlMenuItem>().Where(item => !item.Instance.Busy && !item.Instance.Disabled).ShouldHaveSingleItem());
        var item = OnRenderer(() => menu.FindComponents<FlMenuItem>().Single(found => !found.Instance.Busy && !found.Instance.Disabled));
        _ = item.InvokeAsync(() => item.Instance.OnClick.InvokeAsync());

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.LocaleRefused", "fr")));
        changed.ShouldBeEmpty();
        Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=en");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
    }

    // Back to the locale shown while the other one loads: the value waits for French, so it goes, and the form says so.
    [Fact]
    public void BackWhileTheOtherLocaleLoadsDropsTheValueAndSaysSo()
    {
        var app = LoadTwoLocales();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = 1;
        Management.HoldPath = path => path == $"/api/management/v1/content/review/{review:D}" && Interlocked.Exchange(ref holding, 0) == 1 ? held.Task : null;

        RunElsewhere(app);
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=fr"));
        Navigation.NavigateTo($"content/review/{review:D}?locale=en");

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.FieldActions.DroppedElsewhere", "Elsewhere", "fr")));
        held.SetResult();
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("great"));
        app.Settle();
        Input(app, "title").GetAttribute("value").ShouldBe("great");
        OnRenderer(() => Form(app).HasUnsavedChanges).ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();
    }

    private static AdminPluginManifest Reviews => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));

    private static AdminManifestFieldAction Declared(string type, string name, string? fieldsFrom = null) =>
        new() { Type = Sample + type, Name = name, FieldTypes = ["text", "longText"], FieldsFrom = fieldsFrom };

    private HttpResponseMessage FieldsAnswer(HttpRequestMessage request)
    {
        lock (fieldReads)
        {
            fieldReads.Add(request.RequestUri!.Query);
        }

        return Json(new JsonObject { ["fields"] = new JsonObject { ["review"] = new JsonArray("body") } });
    }

    private IRenderedComponent<AdminApp> LoadReview(AdminPluginManifest half, string? route = null)
    {
        Services.AddSingleton(new AdminPluginCatalog([half], []));
        Services.AddScoped<IAdminAssemblyLoader>(_ => loader);
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        var app = Load(route ?? $"content/review/{review:D}");
        app.WaitForAssertion(() => Input(app, "title"));
        return app;
    }

    // The review in English and French, its title and body localizable, with the sample's action that gives a value for French.
    private IRenderedComponent<AdminApp> LoadTwoLocales(string? route = null)
    {
        Management.AddLocale(MainSite, "fr", 1);
        var title = Field("title");
        title["localizable"] = true;
        var body = Field("body", "longText");
        body["localizable"] = true;
        var localized = Type("review", fields: [title, body, Field("rating", "integer")]);
        localized["localized"] = true;
        Management.SetTypes(MainSite, localized);
        Content.Add("review", new JsonObject { ["title"] = "génial", ["body"] = "Un bel endroit.", ["rating"] = 4 }, id: review, locale: "fr");
        ElsewhereFieldAction.Locale = "fr";
        var app = LoadReview(Reviews with { FieldActions = [Declared("ElsewhereFieldAction", "elsewhere")] }, route);
        if (route is null)
        {
            app.WaitForAssertion(() => Navigation.Uri.ShouldBe($"http://localhost/content/review/{review:D}?locale=en"));
        }

        return app;
    }

    private void RunElsewhere(IRenderedComponent<AdminApp> app)
    {
        Open(app, "title");
        app.WaitForAssertion(() => Items(app, "title").ShouldBe(["Elsewhere"]));
        Run(app, "title", "Elsewhere");
    }

    private static ContentForm Form(IRenderedComponent<AdminApp> app) => app.FindComponent<ContentForm>().Instance;

    // The fields with a menu of actions, by name.
    private string[] Menus(IRenderedComponent<AdminApp> app) =>
        OnRenderer(() => app.FindComponents<FieldActionMenu>().Select(menu => menu.Instance.FieldLabel.ToLowerInvariant()).ToArray());

    private static IRenderedComponent<FieldActionMenu> Menu(IRenderedComponent<AdminApp> app, string field) =>
        app.InvokeAsync(() => app.FindComponents<FieldActionMenu>().Single(menu => string.Equals(menu.Instance.FieldLabel, field, StringComparison.OrdinalIgnoreCase)))
            .GetAwaiter().GetResult();

    // The menu's button, which opens the library's popover and reads the actions that apply.
    private static void Open(IRenderedComponent<AdminApp> app, string field)
    {
        var menu = Menu(app, field);
        _ = menu.InvokeAsync(() => menu.FindComponents<FlButton>()[0].Instance.OnClick.InvokeAsync());
    }

    private string[] Items(IRenderedComponent<AdminApp> app, string field) => OnRenderer(() =>
        Menu(app, field).FindComponents<FlMenuItem>().Where(item => !item.Instance.Disabled && !item.Instance.Busy).Select(item => item.Find(".fl-menu__text").TextContent.Trim()).ToArray());

    private static void Run(IRenderedComponent<AdminApp> app, string field, string label)
    {
        var item = Menu(app, field).FindComponents<FlMenuItem>().Single(found => found.Find(".fl-menu__text").TextContent.Trim() == label);
        _ = item.InvokeAsync(() => item.Instance.OnClick.InvokeAsync());
    }

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        private int loads;

        public int Loads => loads;

        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            if (assemblyName == EditorAssembly.AssemblyName)
            {
                return Task.FromResult(typeof(ContentForm).Assembly);
            }

            Interlocked.Increment(ref loads);
            return Task.FromResult(typeof(ReviewsAdminPlugin).Assembly);
        }
    }
}
