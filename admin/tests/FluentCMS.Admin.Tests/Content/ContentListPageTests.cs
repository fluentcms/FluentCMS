using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Dashboard;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The list of a collection: its address is its state and is one read, its actions follow the access, a failed read is shown in
// place of the table, and a confirmed bulk action goes to the bulk progress service.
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
    public void AConfirmedActionOnTheSelectionGoesToTheBulkProgressService()
    {
        var bulk = new RecordingBulk();
        Services.AddSingleton<IBulkProgressService>(bulk);

        var app = Load("content/article");
        app.FindAll("input[name='selected']")[0].Change(true);
        app.FindAll("input[name='selected']")[1].Change(true);
        app.WaitForAssertion(() => app.Find(".fl-toolbar__count").TextContent.ShouldBe(Text("Content.List.Selected", "2")));
        app.FindAll(".fl-toolbar--selection .fl-toolbar__group button").First(button => button.TextContent.Trim() == Text("Content.Bulk.Publish")).Click();
        app.WaitForAssertion(() => app.Find("#confirm-bulk-text").TextContent.ShouldContain("2"));
        app.FindAll("#confirm-bulk button")[^1].Click();

        app.WaitForAssertion(() => bulk.Started.ShouldHaveSingleItem().Total.ShouldBe(2));
        bulk.Started[0].Title.ShouldContain(Text("Content.Bulk.Publish"));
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

    [Fact]
    public void AnUnknownTypeIsNotFoundAndASingletonHasNoList()
    {
        var app = Load("content/missing");
        app.Find("h1").TextContent.ShouldBe(Text("Content.List.NotFoundHeading"));

        Navigation.NavigateTo("content/homepage");
        app.WaitForAssertion(() => app.Find("main p:not(.fl-page-header__subtitle)").TextContent.ShouldBe(Text("Content.Singleton.StandIn")));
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
        return app;
    }

    private sealed class RecordingBulk : IBulkProgressService
    {
        public List<(string Title, int Total)> Started { get; } = [];

        public IBulkProgress Start(string title, int total)
        {
            Started.Add((title, total));
            return new Progress();
        }

        private sealed class Progress : IBulkProgress
        {
            public CancellationToken Cancelled => CancellationToken.None;

            public void Report(BulkItemResult result)
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
