using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The entry panels of the halves beside the form (ADR 0014, section 10), through the sample half: which entries show one,
// what it is given as the form saves, changes and moves to another locale, the read its Changed asks for, its line under the
// header, and a panel that fails alone.
public sealed class PluginEntryPanelTests : ContentFormTestContext
{
    private const string Sample = "FluentCMS.Admin.Plugins.Sample.";
    private const string Permission = "reviews.notes.manage";

    private readonly SampleLoader loader = new();
    private readonly Guid review;

    public PluginEntryPanelTests()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var title = Field("title");
        title["localizable"] = true;
        var localized = Type("review", fields: title);
        localized["localized"] = true;
        Management.SetTypes(MainSite, localized, Type("article", fields: Field("title")));
        review = Content.Add("review", new JsonObject { ["title"] = "great" }, version: 3);
    }

    [Fact]
    public void TheSamplesPanelShowsOverTheStatusOfItsTypesOnly()
    {
        var app = LoadEntry(Reviews, $"content/review/{review:D}");

        app.WaitForAssertion(() => Panel(app, "Review").TextContent.ShouldContain("Version 3 waits for a review."));
        app.FindAll("aside.fl-columns__side .fl-card").Select(card => card.QuerySelector("h2")?.TextContent).Take(2).ShouldBe(["Review", "Status and schedule"]);
        loader.Loads.ShouldBe(1);

        Panel(app, "Review").QuerySelector("button")!.Click();
        app.WaitForAssertion(() => Panel(app, "Review").TextContent.ShouldContain("Version 3 is approved."));

        var article = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Navigation.NavigateTo($"content/article/{article:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));
        app.FindAll("aside h2").Select(heading => heading.TextContent).ShouldNotContain("Review");
    }

    [Fact]
    public void AUserWithoutThePermissionSeesNoPanelAndTheHalfIsNotLoaded()
    {
        var app = LoadEntry(Reviews, $"content/review/{review:D}", permitted: false);

        app.FindAll("aside h2").Select(heading => heading.TextContent).ShouldNotContain("Review");
        loader.Loads.ShouldBe(0);
    }

    // The style sheet shows the line only while the panels stand under the form.
    [Fact]
    public void ThePanelSaysItsLineUnderTheHeaderAndTheLineLeadsToThePanel()
    {
        var app = LoadEntry(Reviews, $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => Lines(app).ShouldBe(["Review: Version 3 waits for a review."]));

        Panel(app, "Review").QuerySelector("button")!.Click();
        app.WaitForAssertion(() => Lines(app).ShouldBe(["Review: Version 3 is approved."]));

        app.Find(".admin-panel-line").Click();
        var led = OnRenderer(() => Document.Invocations.Single(call => call.Identifier == "focusPanel").Arguments[0]);
        app.Find($"[id='{led}'] h2").TextContent.ShouldBe("Review");

        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => app.FindAll("aside h2").Select(heading => heading.TextContent).ShouldNotContain("Review"));
        Lines(app).ShouldBeEmpty();
    }

    [Fact]
    public void ThePanelsLineGoesWithThePanelAndNoneIsDrawnForAPanelThatSaysNothing()
    {
        var app = LoadEntry(With("ThrowingPanel", "ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => Lines(app).ShouldBe(["Fragile: It holds for now."]));

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => Failed(app).Length.ShouldBe(1));
        app.WaitForAssertion(() => Lines(app).ShouldBeEmpty());
    }

    // The approval is the panel's own state, which a new instance would not have.
    [Fact]
    public async Task APanelStaysTheSameWhenAnotherBeforeItGoes()
    {
        var both = Reviews with
        {
            EntryPanels =
            [
                new AdminManifestEntryPanel { Type = Sample + "ParametersPanel", Name = "parameters", Permission = Permission },
                new AdminManifestEntryPanel { Type = Sample + "ReviewPanel", Name = "review" },
            ],
        };
        var app = LoadEntry(both, $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        app.WaitForAssertion(() => Panel(app, "Review").QuerySelector("button")!.Click());
        app.WaitForAssertion(() => Panel(app, "Review").TextContent.ShouldContain("Version 3 is approved."));

        Management.Access[MainSite]["permissions"] = new JsonArray();
        await app.InvokeAsync(() => Services.GetRequiredService<AdminContext>().ReadAccessAsync());
        Input(app, "title").Input("greater");

        app.WaitForAssertion(() => app.FindAll(".parameters").ShouldBeEmpty());
        Panel(app, "Review").TextContent.ShouldContain("Version 3 is approved.");
    }

    // The panel is about a saved draft: a new entry has none until its first save, and a locale not added yet neither.
    [Fact]
    public void ANewEntryAndANewLocaleShowThePanelOnceSaved()
    {
        var app = LoadEntry(With("ParametersPanel"), "content/review/new");
        app.FindAll(".parameters").ShouldBeEmpty();
        loader.Loads.ShouldBe(0);

        Input(app, "title").Input("fresh");
        Save(app);

        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v1 draft"));

        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => app.FindAll(".parameters").ShouldBeEmpty());
        app.WaitForAssertion(() => Input(app, "title").Input("génial"));
        Save(app);

        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldBe($"review {review:D} fr v1 draft"));
    }

    [Fact]
    public void ThePanelIsToldOfUnsavedChangesTheVersionTheStatusAndTheLocale()
    {
        Content.Add("review", new JsonObject { ["title"] = "génial" }, version: 7, id: review, status: "published", locale: "fr");
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldBe($"review {review:D} en v3 draft"));

        Input(app, "title").Input("greater");
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v3 draft unsaved"));

        Save(app);
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v4 draft"));

        HeaderButton(app, "Publish").Click();
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v4 published"));

        Navigation.NavigateTo($"content/review/{review:D}?locale=fr");
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" fr v7 published"));

        var article = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Navigation.NavigateTo($"content/article/{article:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldBe($"article {article:D} - v1 draft"));
    }

    // What a panel changed on the server, a new version included, is on the form once it raised Changed.
    [Fact]
    public void ChangedReadsTheEntryAgain()
    {
        Content.Gate(review, "A review is missing.");
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeTrue();

        Content.ChangeElsewhere(review, "title", "reviewed");
        Content.Gate(review);
        app.Find("button.changed").Click();

        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v4 draft"));
        Input(app, "title").GetAttribute("value").ShouldBe("reviewed");
        app.FindAll("[id='publish-gate']").ShouldBeEmpty();
        HeaderButton(app, "Publish").HasAttribute("disabled").ShouldBeFalse();
        app.Find(".fl-page-header__meta").TextContent.ShouldNotContain("Unsaved changes");
    }

    // The gate of the entry changes under the unsaved changes, which stay; a draft that changed too is the next save's question.
    [Fact]
    public void ChangedKeepsTheUnsavedChanges()
    {
        Content.Gate(review, "A review is missing.");
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        Input(app, "title").Input("mine");

        Content.Gate(review);
        app.Find("button.changed").Click();
        app.WaitForAssertion(() => app.FindAll("[id='publish-gate']").ShouldBeEmpty());
        Input(app, "title").GetAttribute("value").ShouldBe("mine");
        Toasts(app).ShouldBeEmpty();

        Content.ChangeElsewhere(review, "title", "theirs");
        app.Find("button.changed").Click();
        app.WaitForAssertion(() => Toasts(app).ShouldBe([Text("Content.Form.ChangedElsewhere")]));
        Input(app, "title").GetAttribute("value").ShouldBe("mine");

        // Told once for each version, though a panel may ask any number of times.
        Content.Gate(review, "A review is missing.");
        app.Find("button.changed").Click();
        app.WaitForAssertion(() => app.FindAll("[id='publish-gate']").Count.ShouldBe(1));
        Toasts(app).Length.ShouldBe(1);
        Content.ChangeElsewhere(review, "title", "theirs again");
        app.Find("button.changed").Click();
        app.WaitForAssertion(() => Toasts(app).Length.ShouldBe(2));

        Save(app);
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Conflict.Title")).Instance.Open).ShouldBeTrue());
        Content.Fields(review)["title"]!.GetValue<string>().ShouldBe("theirs again");
    }

    // A panel that raises Changed while a save runs has its read after the save, so the save's answer is not lost.
    [Fact]
    public void ChangedDuringASaveIsReadAfterIt()
    {
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = Content.Reads.Count(IsRead);
        Input(app, "title").Input("mine");
        app.Settle();
        Management.HoldPath = _ => held.Task;
        Save(app);

        app.Find("button.changed").Click();
        Content.Reads.Count(IsRead).ShouldBe(reads);
        Management.HoldPath = null;
        held.SetResult();

        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v4 draft"));
        app.WaitForAssertion(() => Content.Reads.Count(IsRead).ShouldBe(reads + 1));
        Input(app, "title").GetAttribute("value").ShouldBe("mine");
    }

    // One that throws, at first or later, one of no panel's class and one that is missing each leave a card of their own.
    [Fact]
    public void APanelThatFailsLeavesItsCardAndTheFormGoesOn()
    {
        var app = LoadEntry(With("ThrowingPanel", "ReviewsSettingsPage", "NoSuchPanel", "ParametersPanel"), $"content/review/{review:D}?locale=en");

        app.WaitForAssertion(() => Failed(app).Length.ShouldBe(2));
        app.Find("aside.fl-columns__side").TextContent.ShouldContain("It holds for now.");
        Failed(app).ShouldAllBe(text => text.Contains("A panel of the plugin reviews could not be shown.", StringComparison.Ordinal));

        HeaderButton(app, "Publish").Click();

        app.WaitForAssertion(() => Failed(app).Length.ShouldBe(3));
        app.Find(".parameters").TextContent.ShouldEndWith(" en v3 published");
        Input(app, "title").Input("still here");
        Save(app);
        app.WaitForAssertion(() => Content.Fields(review)["title"]!.GetValue<string>().ShouldBe("still here"));
        app.WaitForAssertion(() => app.Find(".parameters").TextContent.ShouldEndWith(" en v4 modified"));
    }

    // The manifest check refuses it, but a half that got past it does not take the form down.
    [Fact]
    public void TwoPanelsOfOneNameAreBothShown()
    {
        var app = LoadEntry(With("ParametersPanel", "ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.FindAll(".parameters").Count.ShouldBe(2));

        Input(app, "title").Input("mine");

        app.WaitForAssertion(() => app.FindAll(".parameters").ShouldAllBe(panel => panel.TextContent.EndsWith(" unsaved", StringComparison.Ordinal)));
    }

    // Nothing of the entry moved, but what the panel changed is still to be read.
    [Fact]
    public void ChangedDuringATrashThatFailsIsReadAfterIt()
    {
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = Content.Reads.Count(IsRead);
        Management.HoldPath = _ => held.Task;
        Content.NextWrite = _ => ServerProblem(HttpStatusCode.Conflict, "FCMS2409", "Not moved", "The server says no.");
        MenuItem(app, "Move to trash").Click();
        Answer(app, "Move this entry to the trash?", "Move to trash");

        app.Find("button.changed").Click();
        Content.Reads.Count(IsRead).ShouldBe(reads);
        Management.HoldPath = null;
        held.SetResult();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldContain("The server says no."));
        app.WaitForAssertion(() => Content.Reads.Count(IsRead).ShouldBe(reads + 1));
    }

    // The read finds the entry gone before the answer of the trash has come, which is no reason to load the form again.
    [Fact]
    public void AReadThatATrashOvertakesDoesNotKeepTheTrashFromEnding()
    {
        var app = LoadEntry(With("ParametersPanel"), $"content/review/{review:D}?locale=en");
        app.WaitForAssertion(() => app.Find(".parameters"));
        app.Settle();
        var (read, trash) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var requests = Management.Calls.Count;
        Management.HoldPath = _ => read.Task;
        app.Find("button.changed").Click();
        app.WaitForAssertion(() => Management.Calls.Count.ShouldBe(requests + 1));

        Management.HoldPath = _ => trash.Task;
        MenuItem(app, "Move to trash").Click();
        Answer(app, "Move this entry to the trash?", "Move to trash");
        app.WaitForAssertion(() => Management.Calls.Count.ShouldBe(requests + 2));
        Content.MoveToTrash(review, Content.Now);
        Content.NextWrite = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        Management.HoldPath = null;
        var reads = Content.Reads.Count;
        read.SetResult();
        // The second asks whether the entry has another locale.
        app.WaitForAssertion(() => Content.Reads.Count.ShouldBe(reads + 2));
        app.Settle();
        trash.SetResult();

        app.WaitForAssertion(() => new Uri(Navigation.Uri).AbsolutePath.ShouldEndWith("content/review"));
        app.WaitForAssertion(() => Toasts(app).ShouldHaveSingleItem().ShouldContain("great"));
    }

    private static AdminPluginManifest Reviews => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));

    // The sample's half with panels of the test's own, on every type and for everyone.
    private static AdminPluginManifest With(params string[] panels) =>
        Reviews with { EntryPanels = [.. panels.Select(panel => new AdminManifestEntryPanel { Type = Sample + panel, Name = panel })] };

    private static IElement Panel(IRenderedComponent<AdminApp> app, string title) =>
        app.FindAll("aside .fl-card").Single(card => card.QuerySelector("h2")?.TextContent == title);

    private static string[] Failed(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("aside .fl-card").Where(card => card.QuerySelector("h2")?.TextContent == "Panel of reviews unavailable").Select(card => card.TextContent)];

    private static string[] Lines(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll(".admin-panel-line").Select(line => $"{line.QuerySelector(".admin-panel-line__title")!.TextContent}: {line.QuerySelector(".admin-panel-line__text")!.TextContent}")];

    private bool IsRead(string read) => read.Contains($"content/review/{review:D}?", StringComparison.Ordinal) && !read.Contains("locale=all", StringComparison.Ordinal);

    private IRenderedComponent<AdminApp> LoadEntry(AdminPluginManifest half, string route, bool permitted = true)
    {
        Services.AddSingleton(new AdminPluginCatalog([half], []));
        Services.AddScoped<IAdminAssemblyLoader>(_ => loader);
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        if (permitted)
        {
            Management.Access[MainSite]["permissions"]!.AsArray().Add(Permission);
        }

        var app = Load(route);
        app.WaitForAssertion(() => Input(app, "title"));
        return app;
    }

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public int Loads { get; private set; }

        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            if (assemblyName == EditorAssembly.AssemblyName)
            {
                return typeof(ContentForm).Assembly;
            }

            Loads++;
            await Task.Yield();
            return typeof(ReviewsAdminPlugin).Assembly;
        }
    }
}
