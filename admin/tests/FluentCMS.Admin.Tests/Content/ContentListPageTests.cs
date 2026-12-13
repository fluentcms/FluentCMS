using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Dashboard;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The list of a collection: its address is its state and is one read, its actions follow the access, and a failed read is
// shown in place of the table.
public sealed class ContentListPageTests : AdminTestContext
{
    private static readonly DateTimeOffset Saved = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid First = new("0193a1b2-0000-7000-8000-0000000000e1");
    private static readonly Guid Second = new("0193a1b2-0000-7000-8000-0000000000e2");

    public ContentListPageTests()
    {
        UseNeutralResources();
        var title = Field("title", required: true);
        title["searchable"] = true;
        Management.SetTypes(MainSite, Type("article", fields: [title, Field("rank", "integer"), Field("online", "boolean")]), Type("author", fields: Field("name")), Type("homepage", "singleton", fields: Field("title")));
        Management.Entries["author"] = [];
        Management.Entries["article"] = [Row(First, "Release notes", "draft"), Row(Second, "Winter events", "published")];
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void TheAddressIsReadIntoOneRequestAndShown()
    {
        Management.Total = 120;

        var app = Load("content/article?q=tour&filter[status][eq]=draft&filter[rank][gt]=2&sort=-rank&page=2&pageSize=50&columns=status,rank");

        var query = Management.ContentQueries.ShouldHaveSingleItem();
        query.ShouldContain("q=tour");
        query.ShouldContain("filter[status][eq]=draft");
        query.ShouldContain("filter[rank][gt]=2");
        query.ShouldContain("sort=-rank");
        query.ShouldContain("page=2");
        query.ShouldContain("pageSize=50");
        query.ShouldContain("fields=title,status,rank");
        app.Find("h1").TextContent.ShouldBe("Article");
        app.Find(".fl-page-header__count [aria-hidden='true']").TextContent.ShouldBe("120");
        app.Find("th[aria-sort='descending']").TextContent.ShouldStartWith("Rank");
        app.Find("[popovertarget='status-menu'] .fl-toolbar__value").TextContent.ShouldBe(Text("Content.Status.draft"));
        app.FindAll("tbody tr").Count.ShouldBe(2);
    }

    [Fact]
    public void WithoutCreateOrABulkRightThereIsNoNewAndNoCheckbox()
    {
        var access = Management.Access[MainSite]["types"]!["article"]!;
        foreach (var right in new[] { "create", "publish", "unpublish", "delete" })
        {
            access[right] = false;
        }

        var app = Load("content/article");

        app.FindAll(".fl-page-header__actions").ShouldBeEmpty();
        app.FindAll("input[name='selected']").ShouldBeEmpty();
    }

    [Fact]
    public void EachBulkActionNeedsItsOwnRight()
    {
        var access = Management.Access[MainSite]["types"]!["article"]!;
        access["publish"] = false;
        access["unpublish"] = false;

        var app = Load("content/article");
        app.FindAll("input[name='selected']")[0].Change(true);

        app.WaitForAssertion(() => app.Find(".fl-toolbar--selection").ShouldNotBeNull());
        app.FindAll(".fl-toolbar--selection .fl-toolbar__group button").Select(button => button.TextContent.Trim()).ShouldBe([Text("Content.Bulk.Delete")]);
        app.Find(".fl-page-header__actions a").GetAttribute("href").ShouldEndWith("content/article/new");
    }

    [Fact]
    public void TheDefaultLocaleOfThreeIsReadOnceAndAnotherLocaleOnceMorePerOtherLocale()
    {
        Management.AddLocale(MainSite, "de", 1);
        Management.AddLocale(MainSite, "fr", 2);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        Management.Entries["article"] = [EveryLocale(First, "Release notes"), EveryLocale(Second, "Winter events")];

        Load("content/article");

        var query = Management.ContentQueries.ShouldHaveSingleItem();
        query.ShouldContain("locale=all");
    }

    [Fact]
    public void ANamedLocaleOfThreeReadsItsListAndTheStatusOfEachOtherLocale()
    {
        Management.AddLocale(MainSite, "de", 1);
        Management.AddLocale(MainSite, "fr", 2);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        Management.Entries["article"] = [Row(First, "Release notes", "draft", "de"), Row(Second, "Winter events", "published", "de")];
        foreach (var locale in new[] { "en", "fr" })
        {
            Management.LocaleEntries[("article", locale)] = [Row(First, "Release notes", "draft", locale), Row(Second, "Winter events", "published", locale)];
        }

        var app = Load("content/article?locale=de");

        app.WaitForAssertion(() => Management.ContentQueries.Count.ShouldBe(3));
        Management.ContentQueries.Count(query => query.Contains("filter[id][in]", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public void AFailedReadIsTheContentOfTheTablesEmptyRow()
    {
        Management.Answer = (method, path) => path == "content/article"
            ? ServerProblem(HttpStatusCode.InternalServerError, "FCMS1000", "The list could not be read", "The database did not answer.")
            : null;

        var app = Load("content/article");

        app.Find("table .fl-table__empty [role='alert'] .fl-empty-state").TextContent.ShouldContain("The database did not answer.");
        app.FindAll("table thead th").ShouldNotBeEmpty();
        app.FindAll(".fl-page-header__count").ShouldBeEmpty();
    }

    // Try again leaves with the alert: focus goes to the heading, and the status line says what the read brought.
    [Fact]
    public void TryAgainFocusesTheHeadingAndSaysWhatTheReadBrought()
    {
        var failing = true;
        Management.Answer = (method, path) => failing && path == "content/article" ? Problem(HttpStatusCode.InternalServerError, "FCMS1000") : null;
        var announcer = new RecordingAnnouncer();
        Start(ready: false);
        Services.Replace(ServiceDescriptor.Singleton<IAnnouncer>(announcer));
        Ready();
        Navigation.NavigateTo("content/article");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("table .fl-table__empty [role='alert']").ShouldNotBeNull());
        app.FindAll("[role='alert'] .fl-empty-state__text").ShouldBeEmpty();
        var focused = HeadingFocuses();
        failing = false;

        app.Settle();
        app.FindAll("[role='alert'] button").Single(button => button.TextContent.Trim() == Text("Content.List.TryAgain")).Click();

        app.WaitForAssertion(() => app.FindAll("tbody tr").Count.ShouldBe(2));
        HeadingFocuses().ShouldBe(focused + 1);
        announcer.Messages.ShouldBe([Text("Content.List.Total", "2")]);
    }

    [Fact]
    public void APagePastTheServersLastOnTheFirstPageOffersNothingToDo()
    {
        Management.Answer = (method, path) => path == "content/article" ? Problem(HttpStatusCode.NotFound, "FCMS1404") : null;

        var app = Load("content/article");

        app.Find("table .fl-table__empty [role='alert'] .fl-empty-state__title").TextContent.ShouldBe(Text("Content.List.NotFoundText"));
        app.FindAll("[role='alert'] .fl-empty-state__actions, [role='alert'] .fl-empty-state__text").ShouldBeEmpty();
    }

    [Fact]
    public void AnUnknownTypeIsNotFoundAndASingletonHasNoList()
    {
        var app = Load("content/missing");
        app.Find("h1").TextContent.ShouldBe(Text("Content.List.NotFoundHeading"));

        Navigation.NavigateTo("content/homepage");
        app.WaitForAssertion(() => OnRenderer(() => app.FindComponent<ContentForm>().Instance.Type).ShouldBe("homepage"));
        app.FindAll("table").ShouldBeEmpty();
    }

    [Fact]
    public void AUserLimitedToOneLocaleSeesNoBadgeOfTheOthers()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.AddLocale(MainSite, "de", 2);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        var english = Management.Access[MainSite].DeepClone().AsObject();
        Management.LocaleAccess[(MainSite, "en")] = english;
        foreach (var locale in new[] { "fr", "de" })
        {
            var other = english.DeepClone().AsObject();
            other["types"]!.AsObject().Remove("article");
            Management.LocaleAccess[(MainSite, locale)] = other;
        }

        Management.Entries["article"] = [EveryLocale(First, "Release notes")];

        var app = Load("content/article");

        app.WaitForAssertion(() => app.Find("tbody tr .fl-cluster").TextContent.ShouldContain("EN"));
        app.Find("tbody tr .fl-cluster").TextContent.ShouldNotContain("FR");
        app.Find("tbody tr .fl-cluster").TextContent.ShouldNotContain("DE");
    }

    [Fact]
    public void AllThatMatchAreCountedAndReadOnceAsTheActionIsAsked()
    {
        Management.Total = 120;

        var app = Load("content/article");
        app.FindAll("input[name='selected']")[0].Change(true);
        var all = app.Find(".fl-toolbar--selection .fl-link");
        all.TextContent.ShouldBe(Text("Content.List.SelectAllMatching", "120"));
        all.Click();

        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.AllMatchingSelected", "120")));
        app.FindAll("input[name='selected']").ShouldAllBe(box => box.HasAttribute("checked"));
        app.Settle();
        app.FindAll(".fl-toolbar--selection .fl-toolbar__group button").First(button => button.TextContent.Trim() == Text("Content.Bulk.Delete")).Click();
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldContain("2"));
        Management.ContentQueries.Count(query => query.Contains("fields=id,title", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public void PagingAndSortingKeepTheSelectionAndAnotherCriterionLocaleOrTypeClearsIt()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.Total = 120;
        var app = Load("content/article");

        Select(app);
        Go(app, "content/article?page=2");
        app.FindAll(".fl-toolbar--selection").ShouldNotBeEmpty();
        Go(app, "content/article?page=2&sort=title");
        app.FindAll(".fl-toolbar--selection").ShouldNotBeEmpty();

        foreach (var address in new[] { "content/article?q=winter", "content/article?filter[rank][gt]=1", "content/article?locale=fr", "content/author" })
        {
            Go(app, "content/article");
            Select(app);
            Go(app, address);
            app.FindAll(".fl-toolbar--selection").ShouldBeEmpty(address);
        }

        Go(app, "content/article");
        app.FindAll(".fl-toolbar--selection").ShouldBeEmpty();
    }

    [Fact]
    public void ARefusedReadShowsNeitherTheToolbarNorNew()
    {
        Management.Answer = (method, path) => path == "content/article" ? Problem(HttpStatusCode.Forbidden, "FCMS1000") : null;

        var app = Load("content/article");

        app.Find("[role='alert'] .fl-empty-state").TextContent.ShouldContain(Text("Content.List.Forbidden"));
        app.FindAll("[role='alert'] .fl-empty-state__actions, [role='alert'] .fl-empty-state__text").ShouldBeEmpty();
        app.FindAll(".fl-page-header__actions").ShouldBeEmpty();
        app.FindAll("main .fl-toolbar").ShouldBeEmpty();
    }

    [Fact]
    public void AFilterValueNobodyChoseIsNotApplied()
    {
        var app = Load("content/article");
        var before = Navigation.Uri;

        app.FindAll("main .fl-toolbar button").First(button => button.TextContent.Trim() == Text("Content.Filter.Add")).Click();
        app.Find("#filter-dialog select").Change("online");
        app.WaitForAssertion(() => app.FindAll("#filter-dialog select").Count.ShouldBe(3));
        app.FindAll("#filter-dialog select")[2].GetAttribute("value").ShouldBeNullOrEmpty();
        app.Settle();
        app.FindAll("#filter-dialog button").First(button => button.TextContent.Trim() == Text("Content.Filter.Apply")).Click();

        app.WaitForAssertion(() => app.Find("#filter-dialog").TextContent.ShouldContain(Text("Content.Filter.Invalid")));
        Navigation.Uri.ShouldBe(before);
    }

    [Fact]
    public void ASortLinkWritesTheNextSortAndTheDefaultTurnsToTheOldestFirst()
    {
        var app = Load("content/article");

        SortHref(app, "Updated").ShouldEndWith("content/article?sort=updatedAt");
        SortHref(app, "Title").ShouldEndWith("content/article?sort=title");

        Go(app, "content/article?sort=updatedAt&page=2");
        SortHref(app, "Updated").ShouldEndWith("content/article");
        SortHref(app, "Title").ShouldEndWith("content/article?sort=title");
    }

    [Fact]
    public void ADateFieldShowsItsDayWithTheShortMonthAndTheYear()
    {
        var british = new FormatService(System.Globalization.CultureInfo.GetCultureInfo("en-GB"), TimeZoneInfo.Utc);
        var american = new FormatService(System.Globalization.CultureInfo.GetCultureInfo("en-US"), TimeZoneInfo.Utc);

        DashboardTime.FullDay(british, new DateOnly(2026, 11, 24)).ShouldBe("24 Nov 2026");
        DashboardTime.FullDay(american, new DateOnly(2026, 11, 24)).ShouldBe("Nov 24, 2026");
        Start();
        var text = Services.GetRequiredService<IStringLocalizer<AdminResources>>();
        DashboardTime.FullDayAndTime(british, text, new DateTimeOffset(2026, 11, 26, 18, 0, 0, TimeSpan.Zero)).ShouldBe("26 Nov 2026, 18:00");
    }

    [Fact]
    public void KeysTheListDoesNotReadLeaveTheAddressAndTheListIsReadOnce()
    {
        var app = Load("content/article?sort=bogus,title&filter[nope][eq]=1&filter[status][ne]=draft&filter[rank][gt]=2&columns=bogus,rank&page=2");

        app.WaitForAssertion(() => Uri.UnescapeDataString(Navigation.Uri).ShouldNotContain("bogus"));
        var address = Uri.UnescapeDataString(Navigation.Uri);
        address.ShouldContain("sort=title");
        address.ShouldContain("columns=rank");
        address.ShouldContain("filter[rank][gt]=2");
        address.ShouldContain("page=2");
        address.ShouldNotContain("nope");
        address.ShouldNotContain("filter[status]");
        Management.ContentQueries.ShouldHaveSingleItem().ShouldContain("filter[rank][gt]=2");
    }

    [Fact]
    public void AnAddressTheListReadsWhollyStaysAsItIs()
    {
        const string Address = "content/article?q=tour&filter[status][eq]=draft&filter[rank][gt]=2&sort=-rank&columns=status,rank";

        Load(Address);

        Navigation.Uri.ShouldEndWith(Address);
    }

    [Fact]
    public void APagePastTheEndShowsTheLastPageInItsPlace()
    {
        Management.Total = 120;
        Management.Entries["article"] = [];

        var app = Load("content/article?page=9");

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("content/article?page=5"));
        app.WaitForAssertion(() => Management.ContentQueries[^1].ShouldContain("page=5"));
        Management.ContentQueries.Count.ShouldBe(2);
    }

    [Fact]
    public void APagePastTheServersLastOffersTheFirstPageAndNoTryAgain()
    {
        Management.Answer = (method, path) => path == "content/article" ? Problem(HttpStatusCode.NotFound, "FCMS1404") : null;

        var app = Load("content/article?page=3");

        var empty = app.Find("table .fl-table__empty [role='alert']");
        empty.QuerySelector("a")!.TextContent.Trim().ShouldBe(Text("Content.List.FirstPage"));
        empty.QuerySelector("a")!.GetAttribute("href").ShouldEndWith("content/article");
        empty.QuerySelectorAll("button").Select(button => button.TextContent.Trim()).ShouldNotContain(Text("Content.List.TryAgain"));
    }

    [Fact]
    public void TheColourKeyIsUnderTheTableWhileAListOfSeveralLocalesLoads()
    {
        Management.AddLocale(MainSite, "de", 1);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        Management.Entries["article"] = [EveryLocale(First, "Release notes")];
        var hold = new TaskCompletionSource();
        Management.HoldPath = path => Uri.UnescapeDataString(path).Contains("withTotal=true", StringComparison.Ordinal) ? hold.Task : null;
        Start();
        Navigation.NavigateTo("content/article");

        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldNotBeEmpty());
        app.WaitForAssertion(() => Key(app).ShouldNotBeNull());
        hold.SetResult();
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        Key(app).ShouldNotBeNull();
    }

    [Fact]
    public void EnterWhileAnInputMethodComposesDoesNotSearch()
    {
        var app = Load("content/article");
        var before = Navigation.Uri;
        app.Find(".fl-toolbar__search input").Input("東京");

        app.Find(".fl-toolbar__search").KeyDown(new KeyboardEventArgs { Key = "Enter", IsComposing = true });
        Navigation.Uri.ShouldBe(before);

        app.Find(".fl-toolbar__search").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        app.WaitForAssertion(() => Uri.UnescapeDataString(Navigation.Uri).ShouldEndWith("content/article?q=東京"));
    }

    [Fact]
    public void BackToAnEarlierAddressReadsAndShowsItAgain()
    {
        var app = Load("content/article?filter[status][eq]=draft");
        var first = Navigation.Uri;
        app.Find(".fl-toolbar__search input").Input("winter");
        app.Find(".fl-toolbar__search").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        app.WaitForAssertion(() => Management.ContentQueries[^1].ShouldContain("q=winter"));
        var searched = Navigation.Uri;

        // Back is the browser's: the address changes, as here.
        Go(app, first);
        app.WaitForAssertion(() => Management.ContentQueries[^1].ShouldNotContain("q=winter"));
        Management.ContentQueries[^1].ShouldContain("filter[status][eq]=draft");
        app.Find(".fl-toolbar__search input").GetAttribute("value").ShouldBeNullOrEmpty();
        app.Find("[popovertarget='status-menu'] .fl-toolbar__value").TextContent.ShouldBe(Text("Content.Status.draft"));

        Go(app, searched);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__search input").GetAttribute("value").ShouldBe("winter"));
    }

    private AngleSharp.Dom.IElement? Key(IRenderedComponent<AdminApp> app) =>
        app.FindAll(".fl-cluster[aria-hidden='true']").FirstOrDefault(key => key.TextContent.Contains(Text("Content.Badge.Missing"), StringComparison.Ordinal));

    private static void Select(IRenderedComponent<AdminApp> app)
    {
        app.WaitForAssertion(() => app.FindAll("input[name='selected']").ShouldNotBeEmpty());
        app.FindAll("input[name='selected']")[0].Change(true);
        app.WaitForAssertion(() => app.FindAll(".fl-toolbar--selection").ShouldNotBeEmpty());
    }

    private void Go(IRenderedComponent<AdminApp> app, string address)
    {
        Navigation.NavigateTo(address);
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        app.WaitForAssertion(() => app.FindAll("main h1").ShouldNotBeEmpty());
    }

    private static string SortHref(IRenderedComponent<AdminApp> app, string column) =>
        app.FindAll("thead a.fl-table__sort").First(link => link.TextContent.StartsWith(column, StringComparison.Ordinal)).GetAttribute("href")!;

    private static JsonObject Row(Guid id, string title, string status, string locale = "en") => new()
    {
        ["id"] = id,
        ["status"] = status,
        ["locale"] = locale,
        ["version"] = 1,
        ["updatedAt"] = Saved,
        ["title"] = title,
    };

    private static JsonObject EveryLocale(Guid id, string title) => new()
    {
        ["id"] = id,
        ["locales"] = new JsonObject
        {
            ["en"] = Row(id, title, "published"),
            ["de"] = Row(id, title, "draft", "de"),
        },
    };

    private IRenderedComponent<AdminApp> Load(string address)
    {
        Start();
        Navigation.NavigateTo(address);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        app.WaitForAssertion(() => app.FindAll("main h1").ShouldNotBeEmpty());
        app.Settle();
        return app;
    }

    private sealed class RecordingAnnouncer : IAnnouncer
    {
        public List<string> Messages { get; } = [];

        public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite) => Messages.Add(message);
    }
}
