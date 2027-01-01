using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Dashboard;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Dashboard;

// The home page's parts by the user's access: a part the access does not allow is absent and is not read, the content parts
// read once per type and part, and a part whose read failed shows it with a retry while the others load.
public sealed class DashboardTests : AdminTestContext
{
    private static readonly DateTimeOffset Saved = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    public DashboardTests()
    {
        UseNeutralResources();
        Management.SetTypes(MainSite, Type("article", fields: Field("title")), Type("author", fields: Field("title")), Type("homepage", "singleton", fields: Field("title")));
        Management.Entries["article"] = [Row("Release notes", "draft"), Row("Winter events", "modified")];
        Management.Entries["author"] = [Row("Ada Lindqvist", "draft")];
        Management.Entries["homepage"] = [Row("Homepage", "published")];
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void AnEditorWithContentOnlySeesTheTilesAndTheContentCardsAndNothingElseIsRead()
    {
        var app = Load(["schema.read"]);

        app.WaitForAssertion(() => Tiles(app).ShouldBe([("Your drafts", "4"), ("Published this week", "4"), ("Entries", "4")]));
        Cards(app).ShouldBe(["Continue editing", "Content by type"]);
        app.FindAll("main .fl-columns__side").ShouldBeEmpty();
        Management.Requests.Select(request => request.Path).ShouldNotContain(path => path == "activity" || path.StartsWith("system/", StringComparison.Ordinal) || path == "jobs");
    }

    [Fact]
    public void AnAdministratorSeesEveryPart()
    {
        AnswerOperations();

        var app = Load(["schema.read", "activity.read"], instance: ["system.read", "jobs.manage"]);

        app.WaitForAssertion(() => app.Find("#card-system dl").TextContent.ShouldContain("5 of 5 pass"));
        Cards(app).ShouldBe(["Continue editing", "Recent activity", "Content by type", "System"]);
        app.Find("#card-system .fl-card__actions").TextContent.Trim().ShouldBe("Healthy");
        Facts(app).ShouldBe([("Health checks", "5 of 5 pass"), ("Jobs", "2 running"), ("Dead letters", "2"), ("Plugins", "0 enabled"), ("Database", "PostgreSQL"), ("Version", "1.0.0-preview.2")]);
        app.WaitForAssertion(() => app.Find("#card-activity .fl-timeline__text").TextContent.ShouldContain("Jonas Weber saved a draft of"));
        app.Find("#card-activity .fl-timeline__text a").GetAttribute("href").ShouldStartWith($"content/article/{ActivityEntry:D}");
    }

    [Fact]
    public void TheSystemCardShowsWhatTheInstancePermissionsAllowAndIsAbsentWithoutThem()
    {
        AnswerOperations();

        var app = Load(["schema.read"], instance: ["jobs.manage"]);

        app.WaitForAssertion(() => Facts(app).ShouldBe([("Jobs", "2 running"), ("Dead letters", "2"), ("Plugins", "0 enabled")]));
        app.FindAll("#card-system .fl-card__actions").ShouldBeEmpty();
        Management.Count("system/health").ShouldBe(0);
        Management.Count("system/diagnostics").ShouldBe(0);
    }

    [Fact]
    public void ATypeWhoseDraftsTheUserMayNotReadIsCountedPublishedAndHasNoDraftRead()
    {
        foreach (var type in Management.Access[MainSite]["types"]!.AsObject())
        {
            type.Value!["drafts"] = false;
        }

        var app = Load(["schema.read"]);

        app.WaitForAssertion(() => Tiles(app).Select(tile => tile.Label).ShouldBe(["Published this week", "Entries"]));
        Cards(app).ShouldBe(["Content by type"]);
        Management.ContentQueries.ShouldAllBe(query => query.Contains("status=published", StringComparison.Ordinal));
        Management.ContentQueries.ShouldNotContain(query => query.Contains("updatedBy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EachContentPartReadsEachTypeOnceAndNotAgainWhileThePageStaysOpen()
    {
        var app = Load(["schema.read"]);
        app.WaitForAssertion(() => app.Find("#card-types .fl-card__actions").TextContent.Trim().ShouldBe("3 entries in this site"));

        await app.InvokeAsync(() => Services.GetRequiredService<AdminContext>().ReadSitesAsync());
        app.Render();

        app.WaitForAssertion(() => app.Find("#card-types .fl-card__actions").TextContent.Trim().ShouldBe("3 entries in this site"));
        var reads = Management.Requests.Where(request => request.Path.StartsWith("content/", StringComparison.Ordinal)).ToList();
        reads.Count(request => request.Path == "content/article").ShouldBe(3);
        reads.Count.ShouldBe(9);
        Management.ContentQueries.Count(query => query.Contains("filter[updatedBy][eq]", StringComparison.Ordinal)).ShouldBe(3);
        Management.ContentQueries.Count(query => query.Contains("filter[publishedAt][gte]", StringComparison.Ordinal)).ShouldBe(3);
        Management.ContentQueries.Count(query => query.Contains("fields=id", StringComparison.Ordinal)).ShouldBe(3);
    }

    [Fact]
    public void WithManyTypesNoMoreThanSixReadsAreUnderWayAtOnce()
    {
        Management.SetTypes(MainSite, [.. Enumerable.Range(1, 20).Select(number => Type($"type{number}", fields: Field("title")))]);
        var held = new TaskCompletionSource();
        var underWay = 0;
        Management.HoldPath = path => path.Contains("/content/", StringComparison.Ordinal) ? Held() : null;

        var app = Load(["schema.read"], settled: false);

        app.WaitForAssertion(() => Volatile.Read(ref underWay).ShouldBe(6));
        app.Render();
        Volatile.Read(ref underWay).ShouldBe(6);
        held.SetResult();
        app.WaitForAssertion(() => Management.Requests.Count(request => request.Path.StartsWith("content/", StringComparison.Ordinal)).ShouldBe(60));
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());

        Task Held()
        {
            Interlocked.Increment(ref underWay);
            return held.Task;
        }
    }

    [Fact]
    public void WithOnlySingletonsTheContentCardIsEmptyAndShowsNoTotal()
    {
        Management.SetTypes(MainSite, Type("homepage", "singleton", fields: Field("title")));

        var app = Load(["schema.read"]);

        app.WaitForAssertion(() => app.Find("#card-types .fl-empty-state__title").TextContent.ShouldNotBeEmpty());
        app.FindAll("#card-types .fl-card__actions").ShouldBeEmpty();
        Tiles(app)[2].ShouldBe(("Entries", "1"));
    }

    [Fact]
    public void TheNewEntryMenuListsTheCollectionsTheUserMayCreateIn()
    {
        Management.Access[MainSite]["types"]!["author"]!["create"] = false;

        var app = Load(["schema.read"]);

        app.FindAll("main .fl-page-header__actions .fl-menu__item").Select(item => (item.GetAttribute("href"), item.TextContent.Trim()))
            .ShouldBe([("content/article/new", "Article")]);
    }

    [Fact]
    public void WithoutSchemaReadThePageSaysSoAndShowsNothingElse()
    {
        var app = Load([]);

        app.Find("main .fl-alert--info").TextContent.ShouldContain("Your roles in this site do not let you read its content types");
        app.Find("main .fl-empty-state__title").TextContent.ShouldBe("There is nothing to show you in this site yet.");
        app.FindAll("main .fl-stat-tile, main .fl-columns, main .fl-page-header__actions").ShouldBeEmpty();
        Management.Requests.ShouldNotContain(request => request.Path.StartsWith("content/", StringComparison.Ordinal));
    }

    [Fact]
    public void APluginAdminPartThatDidNotLoadIsNamedWithALinkToItsPage()
    {
        Services.AddSingleton(new AdminPluginCatalog([], [new PluginProblem(PluginProblemKind.Unreadable)]));

        var app = Load(["schema.read"]);

        app.Find("main .fl-alert--warning .fl-alert__text").TextContent.ShouldBe("Some plugin admin parts of this admin are not loaded.");
        app.Find("main .fl-alert--warning a").GetAttribute("href").ShouldBe("system/plugins");
    }

    [Fact]
    public void AFailedReadFailsItsOwnPartsOnlyAndItsRetryReadsAgainOnlyWhatFailed()
    {
        AnswerOperations();
        var failing = true;
        var operations = Management.Answer!;
        Management.Answer = (method, path) => failing && path == "system/health" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : operations(method, path);
        Management.Respond = (request, path, _) =>
            failing && path == "content/author" && request.RequestUri!.Query.Contains("fields=id", StringComparison.Ordinal) ? Problem(HttpStatusCode.InternalServerError, "FCMS9999") : null;

        var app = Load(["schema.read", "activity.read"], instance: ["system.read", "jobs.manage"]);

        app.WaitForAssertion(() => app.Find("#card-types .fl-empty-state__title").TextContent.ShouldBe("The content types could not be counted"));
        app.WaitForAssertion(() => app.Find("#card-system .fl-empty-state__title").TextContent.ShouldBe("The state of the system could not be read"));
        Tiles(app).ShouldBe([("Your drafts", "4"), ("Published this week", "4"), ("Entries", "—")]);
        app.Find("#card-drafts table").TextContent.ShouldContain("Release notes");
        app.WaitForAssertion(() => app.Find("#card-activity .fl-timeline__text").TextContent.ShouldContain("Jonas Weber"));
        var counts = Management.ContentQueries.Count(query => query.Contains("fields=id", StringComparison.Ordinal));

        failing = false;
        app.Settle();
        app.Find("#card-types .fl-empty-state__actions button").Click();
        app.Find("#card-system .fl-empty-state__actions button").Click();

        app.WaitForAssertion(() => app.Find("#card-types .fl-card__actions").TextContent.Trim().ShouldBe("3 entries in this site"));
        app.WaitForAssertion(() => Facts(app).ShouldContain(("Health checks", "5 of 5 pass")));
        Tiles(app)[2].ShouldBe(("Entries", "4"));
        Management.ContentQueries.Count(query => query.Contains("fields=id", StringComparison.Ordinal)).ShouldBe(counts + 1);
        Management.Count("system/health").ShouldBe(2);
        Management.Count("system/diagnostics").ShouldBe(1);
        Management.Count("activity").ShouldBe(1);
    }

    [Fact]
    public void AnActivityRowIsNamedInItsOwnLocale()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.LocaleEntries[("article", "fr")] = [Row("Release notes", "draft")];
        Management.LocaleEntries[("article", "fr")][0]!["title"] = "Notes de version";
        AnswerOperations(locale: "fr");

        var app = Load(["schema.read", "activity.read"]);

        app.WaitForAssertion(() => app.Find("#card-activity .fl-timeline__text a").TextContent.ShouldBe("Notes de version"));
        app.Find("#card-activity .fl-timeline__text a").GetAttribute("href").ShouldBe(ContentRoutes.InLocale($"content/article/{ActivityEntry:D}", "fr"));
        Management.ContentQueries.ShouldContain(query => query.Contains("filter[id][in]", StringComparison.Ordinal) && query.Contains("locale=fr", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("publish", "FCMS2413,FCMS1820", "not published, since the publish gate was closed")]
    [InlineData("publish", "FCMS2101", "not published")]
    [InlineData("unpublish", "FCMS3103", "not unpublished")]
    [InlineData("unpublish", "FCMS2413,FCMS1820", "not unpublished, since a publish gate was closed")]
    public void AScheduleThatWasRefusedIsToldWithWhatDidNotHappen(string schedule, string codes, string text)
    {
        AnswerOperations(action: "content.schedule_refused", details: new JsonObject { ["version"] = "1", ["schedule"] = schedule, ["codes"] = codes });

        var app = Load(["schema.read", "activity.read"]);

        app.WaitForAssertion(() => app.Find("#card-activity .fl-timeline__text").TextContent.ShouldContain("Jonas Weber had a schedule refused for"));
        app.Find("#card-activity .fl-timeline__detail").TextContent.Trim().ShouldEndWith(text);
    }

    [Fact]
    public void TheGreetingWrapsALongName()
    {
        Management.UserName = "elena.marsh@northwind.example";

        var app = Load(["schema.read"]);

        var greeting = app.Find("main h1");
        greeting.TextContent.ShouldEndWith("elena.marsh@northwind.example");
        greeting.Closest("header")!.ClassList.ShouldContain("fl-page-header--wrap");
    }

    [Theory]
    [InlineData("site")]
    [InlineData("locale")]
    public async Task ASwitchOfSiteOrLocaleCancelsTheReadsOfTheViewBefore(string switched)
    {
        Management.AddSite(Shop, "Shop", "shop");
        Management.AddLocale(MainSite, "fr", 1);
        Management.SetTypes(Shop, Type("product", fields: Field("title")));
        Management.Entries["product"] = [Row("Desk lamp", "draft")];
        var holding = true;
        var never = new TaskCompletionSource();
        Management.HoldPath = path => Volatile.Read(ref holding) && path.Contains("/content/", StringComparison.Ordinal) ? never.Task : null;

        var app = Load(["schema.read"], settled: false);
        app.WaitForAssertion(() => Management.Requests.Count(request => request.Path.StartsWith("content/", StringComparison.Ordinal)).ShouldBe(DashboardReads.ReadsAtOnce));
        Volatile.Write(ref holding, false);
        var context = Services.GetRequiredService<AdminContext>();
        await app.InvokeAsync(() => switched == "site" ? context.SwitchSiteAsync(Shop) : context.UseLocaleAsync("fr"));

        app.WaitForAssertion(() => Management.Cancelled.Count.ShouldBe(DashboardReads.ReadsAtOnce));
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        Tiles(app)[2].ShouldBe(("Entries", switched == "site" ? "1" : "4"));
    }

    // While the access of a new locale is read the view of the one before stays, and a read of it that waited for its turn
    // goes out in its own locale, not in the new one, which would refuse the types of the one before.
    [Fact]
    public void AReadThatWaitsForItsTurnIsSentInTheLocaleOfItsViewAfterASwitch()
    {
        Management.AddLocale(MainSite, "de", 1);
        var none = Management.Access[MainSite].DeepClone().AsObject();
        none["types"] = new JsonObject();
        Management.LocaleAccess[(MainSite, "de")] = none;
        var lists = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Management.HoldPath = path => path.Contains("/content/", StringComparison.Ordinal) ? lists.Task : null;
        var sentIn = new List<string?>();
        Management.Respond = (request, path, body) =>
        {
            if (path.StartsWith("content/", StringComparison.Ordinal))
            {
                lock (sentIn)
                {
                    sentIn.Add(request.Headers.TryGetValues("X-Cms-Locale", out var locales) ? locales.Single() : null);
                }
            }

            return null;
        };

        var app = Load(["schema.read"], settled: false);
        app.WaitForAssertion(() => Management.Requests.Count(request => request.Path.StartsWith("content/", StringComparison.Ordinal)).ShouldBe(DashboardReads.ReadsAtOnce));
        Management.HoldPath = path => path.Contains("/content/", StringComparison.Ordinal) ? lists.Task : path.EndsWith("/me/access", StringComparison.Ordinal) ? access.Task : null;
        Navigation.NavigateTo("?locale=de");
        app.WaitForAssertion(() => Management.Count("me/access").ShouldBe(2));

        lists.SetResult();
        access.SetResult();

        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().AccessCurrent.ShouldBeTrue());
        app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        lock (sentIn)
        {
            sentIn.ShouldNotContain("de");
        }
    }

    private static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");

    private static readonly Guid ActivityEntry = Guid.NewGuid();

    private static JsonObject Row(string title, string status) => new()
    {
        ["id"] = title == "Release notes" ? ActivityEntry : Guid.NewGuid(),
        ["status"] = status,
        ["locale"] = "en",
        ["version"] = 1,
        ["updatedAt"] = Saved,
        ["publishedAt"] = status == "draft" ? null : Saved,
        ["title"] = title,
    };

    private static (string Label, string Value)[] Tiles(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("main .fl-stat-tile").Select(tile => (tile.QuerySelector(".fl-stat-tile__label")!.TextContent, tile.QuerySelector(".fl-stat-tile__value")?.TextContent ?? ""))];

    private static string[] Cards(IRenderedComponent<AdminApp> app) => [.. app.FindAll("main .fl-columns .fl-card__title").Select(title => title.TextContent)];

    private static (string Term, string Value)[] Facts(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("#card-system .fl-description-list__item").Select(item => (item.QuerySelector("dt")!.TextContent, item.QuerySelector("dd")!.TextContent))];

    private void AnswerOperations(string locale = "en", string action = "content.draft_saved", JsonObject? details = null) => Management.Answer = (method, path) => path switch
    {
        "activity" => Json(new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject
            {
                ["id"] = Guid.NewGuid(),
                ["occurredAt"] = Saved,
                ["actorKind"] = "adminUser",
                ["actorName"] = "Jonas Weber",
                ["origin"] = "admin",
                ["action"] = action,
                ["targetType"] = "article",
                ["targetId"] = ActivityEntry,
                ["locale"] = locale,
                ["details"] = details?.DeepClone() ?? new JsonObject(),
            }),
        }),
        "system/health" => Json(new JsonObject
        {
            ["status"] = "Healthy",
            ["checks"] = new JsonArray([.. Enumerable.Range(0, 5).Select(_ => (JsonNode)new JsonObject { ["status"] = "Healthy" })]),
        }),
        "system/diagnostics" => Json(new JsonObject { ["version"] = "1.0.0-preview.2", ["dataProvider"] = new JsonObject { ["provider"] = "PostgreSQL", ["providerVersion"] = "1.0.0-dev" } }),
        "jobs" => Json(new JsonObject { ["items"] = new JsonArray(), ["total"] = 2 }),
        _ => null,
    };

    private IRenderedComponent<AdminApp> Load(string[] permissions, string[]? instance = null, bool settled = true)
    {
        Management.Grant(MainSite, permissions);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray([.. (instance ?? []).Select(name => (JsonNode)name)]);
        Start();
        Navigation.NavigateTo("");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        if (settled)
        {
            app.WaitForAssertion(() => app.FindAll("main [aria-busy='true']").ShouldBeEmpty());
        }

        app.Settle();
        return app;
    }
}
