using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The content list starts the run of a confirmed bulk action: the entries the confirmation named, in the site and content
// locale of the list, all that match read once as the action is asked; after the run the entries left stay selected, and a
// confirmation closed while all that match are read, or open when the site, locale or type changes, sends nothing.
public sealed class ContentListBulkTests : AdminTestContext
{
    private const string Bulk = "content/article/bulk";

    private readonly List<(JsonObject Body, string? Site, string? Locale)> sent = [];
    private readonly List<string> idReads = [];
    private readonly HashSet<int> failing = [];
    private readonly HashSet<int> gone = [];
    private long toggles;

    // The entries all that match finds, by the read of their ids.
    private int matching;

    public ContentListBulkTests()
    {
        UseNeutralResources();
        Document.SetupVoid("focusInDialog", _ => true).SetVoidResult();
        Management.SetTypes(MainSite, Type("article", fields: [Field("title", required: true)]), Type("review", fields: [Field("title")]));
        Management.Entries["article"] = [Entry(1), Entry(2), Entry(3)];
        Management.Entries["review"] = [Entry(1), Entry(2), Entry(3)];
        Management.Respond = (request, path, body) => path == Bulk ? Answer(request, body!) : IdRead(request, path);
    }

    [Fact]
    public void APublishOfTheSelectionSendsItsIdsInTheListsSiteAndLocaleAndKeepsTheFailedSelected()
    {
        Management.AddLocale(MainSite, "de", 1);
        Management.AddLocale(MainSite, "fr", 2);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        Management.Entries["article"] = [Entry(1, "de"), Entry(2, "de"), Entry(3, "de")];
        foreach (var locale in new[] { "en", "fr" })
        {
            Management.LocaleEntries[("article", locale)] = [Entry(1, locale), Entry(2, locale), Entry(3, locale)];
        }

        failing.Add(3);
        var app = Load("content/article?locale=de");
        Check(app, 0);
        Check(app, 2);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "2")));

        Ask(app, Text("Content.Bulk.Publish"));
        app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.Confirm.Publish", "2", "Article", Text("Content.Bulk.Publish")));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 1 succeeded, 1 failed."));
        var call = sent.ShouldHaveSingleItem();
        Ids(call.Body).ShouldBe([Id(1), Id(3)]);
        call.Body["operation"]!.GetValue<string>().ShouldBe("publish");
        call.Site.ShouldBe(MainSite.ToString("D"));
        call.Locale.ShouldBe("de");

        var listReads = ListReads();
        var focused = HeadingFocuses();
        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "1")));
        Checked(app).ShouldBe(["Entry 3"]);
        app.WaitForAssertion(() => HeadingFocuses().ShouldBeGreaterThan(focused));
        ListReads().ShouldBe(listReads + 1);
    }

    [Fact]
    public void SelectingAllThatMatchIsReadOutOnceByTheSelectionsCount()
    {
        matching = 120;
        Management.Total = 120;
        var app = Load("content/article");
        Check(app, 0);

        SelectAllMatching(app, "120");
        app.Settle();

        var sentence = Text("Content.List.AllMatchingSelected", "120");
        var live = app.FindAll("[role=status], [role=alert], [aria-live]").Where(region => region.TextContent.Contains(sentence, StringComparison.Ordinal)).ToList();
        live.ShouldHaveSingleItem().ClassList.ShouldContain("fl-toolbar__count");
    }

    [Fact]
    public void AnEntryThatIsGoneLeavesTheSelectionAfterTheRunAndOneThatFailedStays()
    {
        gone.Add(2);
        failing.Add(3);
        var app = Load("content/article");
        Check(app, 0);
        Check(app, 1);
        Check(app, 2);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "3")));

        Ask(app, Text("Content.Bulk.Publish"));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 1 succeeded, 1 failed."));
        Dialog(app).QuerySelector(".fl-alert")!.TextContent.ShouldContain(Text("Content.Bulk.GoneOne"));
        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "1")));
        Checked(app).ShouldBe(["Entry 3"]);
    }

    [Fact]
    public void AllThatMatchAreReadOnceAsTheActionIsAskedAndTheConfirmedThousandAreSent()
    {
        matching = 1001;
        Management.Total = 1001;
        failing.Add(5);
        var app = Load("content/article");
        Check(app, 0);
        SelectAllMatching(app, "1,001");

        Ask(app, Text("Content.Bulk.Delete"));
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.ConfirmFilter.Delete", "1,000", "Article", Text("Content.Bulk.Delete"))));
        Paragraphs(app.Find("#confirm-bulk")).ShouldContain(Text("Content.Bulk.FirstOnly", "1,000"));
        idReads.Count.ShouldBe(11);
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 999 succeeded, 1 failed."), TimeSpan.FromSeconds(10));
        idReads.Count.ShouldBe(11);
        sent.SelectMany(call => Ids(call.Body)).ShouldBe([.. Enumerable.Range(1, 1000).Select(Id)]);
        sent.ShouldAllBe(call => call.Body["operation"]!.GetValue<string>() == "delete" && call.Site == MainSite.ToString("D"));

        // The confirmation said that the limit cut the set; the run's dialog does not say it again.
        Titles(app).ShouldNotContain(Text("Content.Bulk.FirstOnly", "1,000"));

        Close(app);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "1")));
    }

    [Fact]
    public void APublishOfAllThatMatchOfAnEveryLocaleListSendsTheEntriesAsListedInTheContentLocale()
    {
        var article = Type("article", fields: [Field("title", required: true)]);
        article["localized"] = true;
        Management.SetTypes(MainSite, article);
        Management.AddLocale(MainSite, "fr", 1);
        Management.Entries["article"] = [EveryLocale(1), EveryLocale(2), EveryLocale(3)];
        matching = 3;

        // As the server answers a publish of an entry without a row in the locale.
        failing.Add(2);
        var app = Load("content/article");
        Check(app, 0);
        SelectAllMatching(app, "3");

        Ask(app, Text("Content.Bulk.Publish"));
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.ConfirmFilter.Publish", "3", "Article", Text("Content.Bulk.Publish"))));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 1 failed."));
        idReads.ShouldAllBe(query => query.Contains("locale=all", StringComparison.Ordinal));
        var call = sent.ShouldHaveSingleItem();
        Ids(call.Body).ShouldBe([Id(1), Id(2), Id(3)]);
        call.Site.ShouldBe(MainSite.ToString("D"));

        // The content locale is the site's default, which a request that names no locale acts in.
        call.Locale.ShouldBeNull();

        Close(app);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "1")));
        Checked(app).ShouldBe(["Entry 2"]);
    }

    [Fact]
    public void ClosingTheConfirmationWhileAllThatMatchAreReadSendsNothingAndKeepsTheSelection()
    {
        matching = 120;
        Management.Total = 120;
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => Uri.UnescapeDataString(path).Contains("fields=id,title", StringComparison.Ordinal) ? hold.Task : null;
        var app = Load("content/article");
        Check(app, 0);
        SelectAllMatching(app, "120");

        Ask(app, Text("Content.Bulk.Publish"));
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.Reading")));
        app.FindAll("#confirm-bulk button")[^1].HasAttribute("disabled").ShouldBeTrue();
        app.Settle();
        app.FindAll("#confirm-bulk button").Single(button => button.TextContent.Trim() == Text("Content.Bulk.ConfirmCancel")).Click();
        hold.SetResult();

        app.WaitForAssertion(() => app.FindAll("#confirm-bulk-text").ShouldBeEmpty());
        Management.Calls.ShouldNotContain(call => call.Path == Bulk);
        app.FindAll("#bulk-run").ShouldBeEmpty();
        Services.GetRequiredService<BulkProgressService>().Current.ShouldBeNull();
        app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.AllMatchingSelected", "120"));
    }

    [Fact]
    public void AFailedReadOfAllThatMatchSaysSoAndSendsNothing()
    {
        Management.Total = 120;
        Management.Respond = (request, path, body) => request.Method == HttpMethod.Get && path == "content/article"
            && Uri.UnescapeDataString(request.RequestUri!.Query).Contains("fields=id,title", StringComparison.Ordinal)
                ? ServerProblem(System.Net.HttpStatusCode.InternalServerError, "FCMS1000", "Failed", "No answer.")
                : null;
        var app = Load("content/article");
        Check(app, 0);
        SelectAllMatching(app, "120");

        Ask(app, Text("Content.Bulk.Publish"));

        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.ReadFailed")));
        app.FindAll("#confirm-bulk button")[^1].HasAttribute("disabled").ShouldBeTrue();
        Management.Calls.ShouldNotContain(call => call.Path == Bulk);
    }

    [Fact]
    public void AHalfsActionOverAllThatMatchIsConfirmedAndRunWithTheIdsRead()
    {
        Management.Total = 120;
        Services.AddSingleton(new AdminPluginCatalog([Reviews], []));
        Services.AddScoped<IAdminAssemblyLoader, SampleLoader>();
        Management.Grant(MainSite, ["schema.read", "reviews.notes.manage"]);
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        var app = Load("content/review");
        Check(app, 0);
        SelectAllMatching(app, "120");

        app.WaitForAssertion(() => app.FindAll("#bulk-menu button").ShouldNotBeEmpty());
        app.Settle();
        var approve = app.FindAll("#bulk-menu button").Single(item => item.TextContent.Trim() == "Approve");
        // The half names its icon in kebab case.
        approve.QuerySelector("svg")!.InnerHtml.ShouldBe(Render<FlIcon>(icon => icon.Add(p => p.Icon, FlIcons.CircleCheck)).Find("svg").InnerHtml);
        approve.Click();
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldBe("Approve 3 reviews?"));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 3 succeeded, 0 failed."));
        Dialog(app).QuerySelectorAll("tbody th").Select(cell => cell.TextContent).ShouldBe(["Entry 1", "Entry 2", "Entry 3"]);
        Management.Calls.ShouldNotContain(call => call.Path.EndsWith("/bulk", StringComparison.Ordinal));

        Close(app);
        app.WaitForAssertion(() => app.FindAll(".fl-toolbar--selection").ShouldBeEmpty());
    }

    // The halves' actions are items of the "More actions" menu after the built-in buttons; one that throws on the second entry
    // shows its failure, and the entry it did not reach stays selected, with focus on the list's heading.
    [Fact]
    public void AHalfsActionThatFailsOnAPageSelectionShowsItsProblemAndKeepsTheEntryItDidNotReachSelected()
    {
        var throwing = new AdminManifestAction { Type = typeof(ThrowingBulkAction).FullName!, Name = "throw", ContentTypes = ["review"], Permission = "reviews.notes.manage" };
        Services.AddSingleton(new AdminPluginCatalog([Reviews with { BulkActions = [.. Reviews.BulkActions, throwing] }], []));
        Services.AddScoped<IAdminAssemblyLoader, SampleLoader>();
        Management.Grant(MainSite, ["schema.read", "reviews.notes.manage"]);
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        var app = Load("content/review");
        Check(app, 0);
        Check(app, 1);

        app.WaitForAssertion(() => app.FindAll("#bulk-menu button").Count.ShouldBe(2));
        var group = app.Find(".fl-toolbar--selection .fl-toolbar__group");
        group.Children.Where(child => child.LocalName == "button").Select(button => button.TextContent.Trim())
            .ShouldBe([Text("Content.Bulk.Publish"), Text("Content.Bulk.Unpublish"), Text("Content.Bulk.Delete"), Text("Content.Bulk.More")]);
        app.FindAll("#bulk-menu button").Select(item => (item.TextContent.Trim(), item.GetAttribute("role"), item.GetAttribute("aria-haspopup"))).ShouldBe([("Approve", "menuitem", "dialog"), ("Throw", "menuitem", "dialog")]);
        var selected = Checked(app);

        app.Settle();
        app.FindAll("#bulk-menu button").Single(item => item.TextContent.Trim() == "Throw").Click();
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text"));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Stopped: 1 of 2 done, 0 failed."));
        Titles(app).ShouldContain("The action failed. The browser's console has the cause.");
        var focused = HeadingFocuses();
        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "1")));
        Checked(app).ShouldBe([selected[1]]);
        app.WaitForAssertion(() => HeadingFocuses().ShouldBeGreaterThan(focused));
    }

    [Fact]
    public void AConfirmationOpenWhenTheLocaleOrTheTypeChangesClosesAndSendsNothing()
    {
        Localized("de");
        Management.Entries["article"] = [EveryLocale(1), EveryLocale(3)];
        var app = Load("content/article");
        Check(app, 0);
        Check(app, 1);
        Ask(app, Text("Content.Bulk.Publish"));

        // The access and the schema of the new locale are held: the window in which the old ask could be confirmed.
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith("/me/access", StringComparison.Ordinal) || path.EndsWith("/schema", StringComparison.Ordinal) ? hold.Task : null;
        Go(app, "content/article?locale=de", wait: false);
        app.WaitForAssertion(() => app.FindAll("#confirm-bulk-text").ShouldBeEmpty());
        Management.HoldPath = null;
        hold.SetResult();

        Go(app, "content/article");
        Check(app, 0);
        Ask(app, Text("Content.Bulk.Delete"));
        Go(app, "content/review", wait: false);
        app.WaitForAssertion(() => app.FindAll("#confirm-bulk-text").ShouldBeEmpty());

        Management.Calls.ShouldNotContain(call => call.Path.EndsWith("/bulk", StringComparison.Ordinal));
        app.FindAll("#bulk-run").ShouldBeEmpty();
    }

    [Fact]
    public void TheConfirmationNamesTheLocaleOfAPublishInOneLocaleAndEveryLocaleForAMoveToTrash()
    {
        Localized("de");
        Management.Entries["article"] = [Entry(1, "de"), Entry(2, "de")];
        Management.LocaleEntries[("article", "en")] = [Entry(1), Entry(2)];
        var app = Load("content/article?locale=de");
        Check(app, 0);
        Ask(app, Text("Content.Bulk.Publish"));
        Paragraphs(app.Find("#confirm-bulk")).ShouldContain("In Deutsch only. The other locales stay as they are.");
        CancelAsk(app);

        Management.Entries["article"] = [EveryLocale(1), EveryLocale(3)];
        Go(app, "content/article");
        Check(app, 0);
        Ask(app, Text("Content.Bulk.Delete"));
        Paragraphs(app.Find("#confirm-bulk")).ShouldContain("In every locale: each entry goes to the trash with all its translations.");
    }

    [Fact]
    public void ASelectionMadeOnTwoPagesSendsExactlyItsIds()
    {
        Management.Total = 60;
        var app = Load("content/article");
        Check(app, 0);
        Management.Entries["article"] = [Entry(4), Entry(5)];
        Go(app, "content/article?page=2");
        app.WaitForAssertion(() => app.Find("tbody tr").TextContent.ShouldContain("Entry 4"));
        Check(app, 1);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "2")));

        Ask(app, Text("Content.Bulk.Publish"));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 2 succeeded, 0 failed."));
        Ids(sent.ShouldHaveSingleItem().Body).ShouldBe([Id(1), Id(5)]);
    }

    [Fact]
    public void AnUnpublishOfTheSelectionSendsItsIds()
    {
        var app = Load("content/article");
        Check(app, 1);

        Ask(app, Text("Content.Bulk.Unpublish"));
        app.Find("#confirm-bulk-text").TextContent.ShouldBe(Text("Content.Bulk.Confirm.Unpublish", "1", "Article", Text("Content.Bulk.Unpublish")));
        Confirm(app);

        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 1 succeeded, 0 failed."));
        var call = sent.ShouldHaveSingleItem();
        call.Body["operation"]!.GetValue<string>().ShouldBe("unpublish");
        Ids(call.Body).ShouldBe([Id(2)]);
    }

    [Fact]
    public async Task AListLeftDuringARunIsNotReadAgainAndThePageShownTakesTheFocus()
    {
        failing.Add(1);
        var app = Load("content/article");
        Check(app, 0);
        Ask(app, Text("Content.Bulk.Publish"));
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith(Bulk, StringComparison.Ordinal) ? hold.Task : null;
        Confirm(app);
        app.WaitForAssertion(() => Management.Calls.Count(call => call.Path == Bulk).ShouldBe(1));

        var navigation = Services.GetRequiredService<NavigationManager>();
        _ = app.InvokeAsync(() => navigation.NavigateTo("users"));
        app.WaitForAssertion(() => Titles(app).ShouldContain("Stop the run?"));
        app.Settle();
        await EndUnseenAsync(() => Dialog(app).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Stop").Click());
        navigation.Uri.ShouldEndWith("/users");
        hold.SetResult();
        app.WaitForAssertion(() => Outcome(app).ShouldBe("Done: 0 succeeded, 1 failed."));

        var reads = Management.ContentQueries.Count;
        var focused = HeadingFocuses();
        Close(app);

        app.WaitForAssertion(() => app.FindAll("#bulk-run").ShouldBeEmpty());
        app.WaitForAssertion(() => HeadingFocuses().ShouldBeGreaterThan(focused));
        Management.ContentQueries.Count.ShouldBe(reads);
    }

    [Fact]
    public async Task ARunThatSendsNothingLeavesTheListAndTheSelectionAsTheyAre()
    {
        var app = Load("content/article");
        Check(app, 0);
        Check(app, 1);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "2")));
        var service = Services.GetRequiredService<BulkProgressService>();

        // Another run goes on, so the service answers null.
        await app.InvokeAsync(() => { service.Start("Elsewhere", 1); });
        var reads = Management.ContentQueries.Count;
        var focused = HeadingFocuses();
        Ask(app, Text("Content.Bulk.Publish"));
        app.Settle();
        app.FindAll("#confirm-bulk button")[^1].Click();

        app.WaitForAssertion(() => app.FindAll("#confirm-bulk-text").ShouldBeEmpty());
        sent.ShouldBeEmpty();
        service.Current.ShouldNotBeNull().Title.ShouldBe("Elsewhere");
        app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "2"));
        Checked(app).ShouldBe(["Entry 1", "Entry 2"]);
        Management.ContentQueries.Count.ShouldBe(reads);
        HeadingFocuses().ShouldBe(focused);
    }

    private static AdminPluginManifest Reviews => AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)));

    private void Localized(string other)
    {
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        Management.AddLocale(MainSite, other, 1);
    }

    private void Go(IRenderedComponent<AdminApp> app, string address, bool wait = true)
    {
        app.InvokeAsync(() => Services.GetRequiredService<NavigationManager>().NavigateTo(address)).GetAwaiter().GetResult();
        if (wait)
        {
            app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
            app.WaitForAssertion(() => app.FindAll("input[name='selected']").ShouldNotBeEmpty());
        }
    }

    private void CancelAsk(IRenderedComponent<AdminApp> app)
    {
        app.Settle();
        app.FindAll("#confirm-bulk button").Single(button => button.TextContent.Trim() == Text("Content.Bulk.ConfirmCancel")).Click();
        app.WaitForAssertion(() => app.FindAll("#confirm-bulk-text").ShouldBeEmpty());
    }

    // The reads of a page of the list, apart from the reads of the other locales' states of its rows.
    private int ListReads() => Management.ContentQueries.Count(query => query.Contains("withTotal=true", StringComparison.Ordinal));

    private static void Check(IRenderedComponent<AdminApp> app, int row) => app.FindAll("input[name='selected']")[row].Change(true);

    private static List<string> Checked(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("tbody tr").Where(row => row.QuerySelector("input[name='selected']")!.HasAttribute("checked")).Select(row => row.QuerySelector("th a")!.TextContent)];

    private void SelectAllMatching(IRenderedComponent<AdminApp> app, string total)
    {
        app.WaitForAssertion(() => app.Find(".fl-toolbar--selection .fl-link").TextContent.ShouldBe(Text("Content.List.SelectAllMatching", total)));
        app.Settle();
        app.Find(".fl-toolbar--selection .fl-link").Click();
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.AllMatchingSelected", total)));
    }

    private static void Ask(IRenderedComponent<AdminApp> app, string action)
    {
        app.Settle();
        app.FindAll(".fl-toolbar--selection .fl-toolbar__group button").First(button => button.TextContent.Trim() == action).Click();
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text"));
    }

    private static void Confirm(IRenderedComponent<AdminApp> app)
    {
        app.Settle();
        app.FindAll("#confirm-bulk button")[^1].Click();
        app.WaitForAssertion(() => app.Find("dialog#bulk-run"));
    }

    private static List<string> Paragraphs(IElement dialog) => [.. dialog.QuerySelectorAll("p").Select(text => text.TextContent)];

    private static IElement Dialog(IRenderedComponent<AdminApp> app) => app.Find("dialog#bulk-run");

    private static List<string> Titles(IRenderedComponent<AdminApp> app) =>
        [.. Dialog(app).QuerySelectorAll(".fl-alert__title").Select(title => title.TextContent)];

    private static string Outcome(IRenderedComponent<AdminApp> app) =>
        Titles(app).Single(title => title.StartsWith("Done:", StringComparison.Ordinal) || title.StartsWith("Stopped:", StringComparison.Ordinal));

    // The page closes the run's dialog, by its close button, Close or Escape, which the library's script reports.
    private void Close(IRenderedComponent<AdminApp> app)
    {
        var toggle = new ChangeEventArgs { Value = JsonSerializer.SerializeToElement(new { sequence = ++toggles, open = false }) };
        Dialog(app).TriggerEventAsync("onfloverlaytoggle", toggle).GetAwaiter().GetResult();
    }

    private IRenderedComponent<AdminApp> Load(string address)
    {
        Start();
        Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        app.WaitForAssertion(() => app.FindAll("input[name='selected']").ShouldNotBeEmpty());
        app.Settle();
        return app;
    }

    private HttpResponseMessage Answer(HttpRequestMessage request, string body)
    {
        var json = JsonNode.Parse(body)!.AsObject();
        lock (sent)
        {
            sent.Add((json, Header(request, "X-Cms-Site"), Header(request, "X-Cms-Locale")));
        }

        var answered = Ids(json).Select((id, index) =>
        {
            var n = int.Parse(id[^12..], System.Globalization.CultureInfo.InvariantCulture);
            var item = failing.Contains(n)
                ? new JsonObject { ["status"] = "failed", ["problem"] = new JsonObject { ["status"] = 404, ["code"] = "FCMS1404", ["title"] = "Problem", ["detail"] = "The entry was not found." } }
                : gone.Contains(n)
                    ? new JsonObject { ["status"] = "failed", ["problem"] = new JsonObject { ["status"] = 404, ["code"] = "FCMS2412", ["title"] = "Entry not found", ["detail"] = "There is no article." } }
                    : new JsonObject { ["status"] = "succeeded", ["version"] = 2 };
            item["index"] = index;
            item["id"] = id;
            return (JsonNode)item;
        });
        return Json(new JsonObject { ["items"] = new JsonArray([.. answered]), ["cancelled"] = false });
    }

    // A read of the ids of all that match of the articles, by the cursor, which here is the number of entries read before.
    private HttpResponseMessage? IdRead(HttpRequestMessage request, string path)
    {
        var query = Uri.UnescapeDataString(request.RequestUri!.Query.TrimStart('?'));
        if (request.Method != HttpMethod.Get || path != "content/article" || !query.Contains("fields=id,title", StringComparison.Ordinal))
        {
            return null;
        }

        idReads.Add(query);
        var cursor = query.Split('&').FirstOrDefault(pair => pair.StartsWith("cursor=", StringComparison.Ordinal));
        var from = cursor is null ? 0 : int.Parse(cursor["cursor=".Length..], System.Globalization.CultureInfo.InvariantCulture);
        var count = Math.Max(0, Math.Min(100, matching - from));
        var rows = Enumerable.Range(from + 1, count).Select(n => query.Contains("locale=all", StringComparison.Ordinal) ? EveryLocale(n) : (JsonNode)Entry(n));
        return Json(new JsonObject
        {
            ["items"] = new JsonArray([.. rows]),
            ["pageSize"] = 100,
            ["nextCursor"] = from + count < matching ? (from + count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
        });
    }

    private static string? Header(HttpRequestMessage request, string name) => request.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    private static List<string> Ids(JsonObject body) => [.. body["items"]!.AsArray().Select(item => item!["id"]!.GetValue<string>())];

    private static string Id(int n) => $"0193a1b2-0000-7000-8000-{n:D12}";

    private static JsonObject Entry(int n, string locale = "en") => new()
    {
        ["id"] = Id(n),
        ["status"] = "draft",
        ["locale"] = locale,
        ["version"] = 1,
        ["updatedAt"] = "2026-11-01T10:00:00Z",
        ["title"] = $"Entry {n}",
    };

    // An entry of a list of every locale: entry 2 has no row in the default locale.
    private static JsonObject EveryLocale(int n) => new()
    {
        ["id"] = Id(n),
        ["locales"] = new JsonObject { [n == 2 ? "fr" : "en"] = Entry(n, n == 2 ? "fr" : "en") },
    };

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) =>
            Task.FromResult(assemblyName == EditorAssembly.AssemblyName ? typeof(ContentForm).Assembly : typeof(ReviewsAdminPlugin).Assembly);
    }
}
