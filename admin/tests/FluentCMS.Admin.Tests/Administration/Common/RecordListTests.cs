using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Administration.Common;

// The list page of records: the search, the page and the page's filters in the address, and its states.
public sealed class RecordListTests : AdminTestContext
{
    private static readonly IReadOnlyList<FlColumn<Row>> Columns =
    [
        new("name", "Name", row => builder => builder.AddContent(0, row.Name)) { RowHeader = true },
    ];

    private readonly List<RecordQuery> reads = [];
    private readonly RecordingAnnouncer announcer = new();

    private Func<RecordQuery, RecordPage<Row>> answer = _ => new([], 0);

    public RecordListTests()
    {
        UseNeutralResources();
        Start(ready: false);
        Services.Replace(ServiceDescriptor.Singleton<IAnnouncer>(announcer));
        Ready();
        Navigation.NavigateTo("users");
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void TheFirstReadAsksForTheFirstPageWithoutASearchAndShowsItsRowsTheCountAndThePager()
    {
        answer = _ => new([new("Ada"), new("Grace")], 2);

        var list = RenderList();

        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada", "Grace"]));
        reads.ShouldBe([new RecordQuery(null, 1, 25)]);
        list.Find("h1").TextContent.ShouldBe("Users");
        list.Find("section.fl-card").GetAttribute("aria-label").ShouldBe("Users");
        list.Find(".fl-table-scroll").GetAttribute("aria-label").ShouldBe("Users");
        list.Find(".fl-page-header__count").TextContent.ShouldBe("2 users");
        list.Find(".fl-toolbar").GetAttribute("aria-label").ShouldBe("Search and filters");
        var pager = list.Find("footer nav.fl-pagination");
        pager.GetAttribute("aria-label").ShouldBe("Pages of Users");
        pager.TextContent.ShouldContain("1 to 2 of 2");
        list.FindAll(".fl-pagination__size").ShouldBeEmpty();
    }

    [Fact]
    public void TheAddressGivesTheSearchAndThePageSoAReloadKeepsThem()
    {
        Navigation.NavigateTo("users?q=ada&page=3");
        answer = _ => new([new("Ada")], 55);

        var list = RenderList();

        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        reads.ShouldBe([new RecordQuery("ada", 3, 25)]);
        list.Find("input[type=search]").GetAttribute("value").ShouldBe("ada");
        list.Find("[aria-current=page]").TextContent.ShouldBe("3");
        list.Find(".fl-page-header__count").TextContent.ShouldBe("55 users match the search");
    }

    [Fact]
    public void EnterSearchesFromTheFirstPageInTheAddressReadsAgainAndAnnouncesWhatItFinds()
    {
        Navigation.NavigateTo("users?page=2");
        answer = query => query.Search is null ? new([new("Ada")], 30) : new([new("Grace")], 1);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        list.FindAll("form[role=search] button[type=submit]").ShouldBeEmpty();

        list.Find("input[type=search]").Change("  grace ");
        list.Find("form[role=search]").Submit();

        list.WaitForAssertion(() => Names(list).ShouldBe(["Grace"]));
        Navigation.Uri.ShouldEndWith("/users?q=grace");
        reads.ShouldBe([new RecordQuery(null, 2, 25), new RecordQuery("grace", 1, 25)]);
        announcer.Messages.ShouldBe(["1 found."]);
    }

    [Fact]
    public void TheCrossClearsTheSearchAndShowsTheFirstPage()
    {
        Navigation.NavigateTo("users?q=ada&page=2");
        answer = query => new([new(query.Search ?? "all")], 30);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["ada"]));

        list.Find("input[type=search]").Change("");

        list.WaitForAssertion(() => Names(list).ShouldBe(["all"]));
        Navigation.Uri.ShouldEndWith("/users");
    }

    [Fact]
    public void ThePagerLinksToEachPageInTheAddressWhichIsRead()
    {
        answer = query => new([new($"Page {query.Page}")], 60);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Page 1"]));
        list.Find(".fl-pagination__step[aria-disabled=true]").GetAttribute("aria-label").ShouldBe("Previous page");
        var next = list.Find("a[rel=next]").GetAttribute("href")!;
        next.ShouldEndWith("/users?page=2");

        Navigation.NavigateTo(next);

        list.WaitForAssertion(() => Names(list).ShouldBe(["Page 2"]));
        list.Find("a[rel=prev]").GetAttribute("href")!.ShouldEndWith("/users");
    }

    // The pager stays while the page it asked for is read, so the link that had focus keeps it, and its range, a live text,
    // says the new rows; nothing is announced besides.
    [Fact]
    public void WhileThePagerReadsAnotherPageItStaysAndItsLiveRangeSaysTheNewRows()
    {
        var held = new TaskCompletionSource<RecordPage<Row>>();
        var first = new TaskCompletionSource<RecordPage<Row>>();
        var list = RenderList(read: (query, _) => query.Page == 1 ? first.Task : held.Task);
        list.FindAll("footer").ShouldBeEmpty();
        first.SetResult(new([new("Page 1")], 60));
        list.WaitForAssertion(() => Names(list).ShouldBe(["Page 1"]));

        Navigation.NavigateTo(list.Find("a[rel=next]").GetAttribute("href")!);

        list.WaitForAssertion(() => list.Find("table").GetAttribute("aria-busy").ShouldBe("true"));
        var range = list.Find("footer nav.fl-pagination .fl-pagination__range");
        range.GetAttribute("aria-live").ShouldBe("polite");
        range.TextContent.ShouldContain("26 to 50 of 60");
        held.SetResult(new([new("Page 2")], 60));
        list.WaitForAssertion(() => Names(list).ShouldBe(["Page 2"]));
        announcer.Messages.ShouldBeEmpty();
    }

    [Fact]
    public void ACountOfOneUsesTheOneRecordFormsOfItsTexts()
    {
        answer = _ => new([new("Ada")], 1);
        var list = RenderList();
        list.WaitForAssertion(() => list.Find(".fl-page-header__count").TextContent.ShouldBe("1 user"));

        Navigation.NavigateTo("users?q=ada");

        list.WaitForAssertion(() => list.Find(".fl-page-header__count").TextContent.ShouldBe("1 user matches the search"));
    }

    // As the jobs: filters and no search, so the count names the filters alone.
    [Fact]
    public void AListWithFiltersAndNoSearchCountsWhatMatchesTheFilters()
    {
        Navigation.NavigateTo("jobs?status=failed&q=ada");
        answer = _ => new([new("Mail")], 12);
        var list = RenderList(searchable: false, filters: ["status"]);
        list.WaitForAssertion(() => list.Find(".fl-page-header__count").TextContent.ShouldBe("12 users match the filters"));

        answer = _ => new([new("Mail")], 1);
        Navigation.NavigateTo("jobs?status=queued");

        list.WaitForAssertion(() => list.Find(".fl-page-header__count").TextContent.ShouldBe("1 user matches the filters"));
    }

    [Fact]
    public void ASearchAndFiltersThatFindNothingOfferToClearEitherAndClearingTheFiltersKeepsTheSearch()
    {
        Navigation.NavigateTo("users?q=zed&status=failed&page=2&other=x");
        var list = RenderList(filters: ["status"]);
        list.WaitForAssertion(() => list.Find(".fl-table__empty .fl-empty-state__title").TextContent.ShouldBe("Nothing matches the search and filters."));
        list.Find(".fl-page-header__count").TextContent.ShouldBe("0 users match the search and filters");
        list.FindAll(".fl-table__empty button").Select(button => button.TextContent.Trim()).ShouldBe(["Clear the search", "Clear filters"]);

        list.Settle();
        Button(list, "Clear filters").Click();

        list.WaitForAssertion(() => list.Find(".fl-table__empty .fl-empty-state__title").TextContent.ShouldBe("Nothing matches the search."));
        Navigation.Uri.ShouldEndWith("/users?q=zed&other=x");
        list.FindAll(".fl-table__empty button").Select(button => button.TextContent.Trim()).ShouldBe(["Clear the search"]);
    }

    [Fact]
    public void AListWithoutRecordsSaysSoWithThePagesActionAndASearchThatFindsNoneOffersToClearIt()
    {
        var list = RenderList();
        list.WaitForAssertion(() => list.Find(".fl-table__empty .fl-empty-state__title").TextContent.ShouldBe("No users yet."));
        list.Find(".fl-table__empty .fl-empty-state__actions").TextContent.ShouldBe("New user");
        list.Find(".fl-page-header__count").TextContent.ShouldBe("0 users");
        list.FindAll("footer").ShouldBeEmpty();

        Navigation.NavigateTo("users?q=nobody");

        list.WaitForAssertion(() => list.Find(".fl-table__empty .fl-empty-state__title").TextContent.ShouldBe("Nothing matches the search."));
        list.Find(".fl-page-header__count").TextContent.ShouldBe("0 users match the search");
        list.Settle();
        list.FindAll(".fl-table__empty .fl-empty-state__actions button").Single(button => button.TextContent == "Clear the search").Click();
        list.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/users"));
    }

    [Fact]
    public void WhileItReadsTheTableAndTheCardAreBusyAndTheCountIsAbsent()
    {
        var held = new TaskCompletionSource<RecordPage<Row>>();

        var list = RenderList(read: (_, _) => held.Task);

        list.Find("table").GetAttribute("aria-busy").ShouldBe("true");
        list.Find("section.fl-card").GetAttribute("aria-busy").ShouldBe("true");
        list.FindAll(".fl-skeleton").ShouldNotBeEmpty();
        list.FindAll(".fl-page-header__count").ShouldBeEmpty();
        held.SetResult(new([new("Ada")], 1));
        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        list.Find("table").HasAttribute("aria-busy").ShouldBeFalse();
        list.Find("section.fl-card").HasAttribute("aria-busy").ShouldBeFalse();
    }

    [Fact]
    public void ARefusalIsShownAsTheAnswerWithoutARetryOrTheSearch()
    {
        var list = RenderList(read: (_, _) => throw new ApiProblemException(new ApiProblem { Status = 403, Code = "FCMS3103", Title = "Forbidden", TraceId = "00-abc" }));

        list.WaitForAssertion(() => list.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("Your roles do not let you read this list."));
        list.Find("[role=alert] .fl-empty-state__text").TextContent.ShouldBe("Trace id: 00-abc");
        list.FindAll("[role=alert] button, [role=alert] a").ShouldBeEmpty();
        list.FindAll("table").ShouldBeEmpty();
        list.FindAll(".fl-toolbar").ShouldBeEmpty();
        list.FindAll(".fl-page-header__count").ShouldBeEmpty();
    }

    // Try again leaves with the alert: focus goes to the heading, and the status line says what the read brought.
    [Fact]
    public void AFailureThatIsNoAnswerOffersTheRetryWhichReadsAgain()
    {
        var failing = true;
        var list = RenderList(read: (_, _) => failing ? throw new HttpRequestException("offline") : Task.FromResult(new RecordPage<Row>([new("Ada")], 1)));
        list.WaitForAssertion(() => list.Find("table .fl-table__empty [role=alert] .fl-empty-state__title").TextContent.ShouldBe("The list could not be read."));
        list.FindAll("[role=alert] .fl-empty-state__text").ShouldBeEmpty();
        list.FindAll("input[type=search]").Count.ShouldBe(1);
        failing = false;

        list.Settle();
        Button(list, "Try again").Click();

        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeOfType<ElementReference>();
        announcer.Messages.ShouldBe(["1 found."]);
    }

    [Fact]
    public void AProblemWithoutACodeShowsTheListsOwnTextAndOneWithACodeTheServersTitleAndDetail()
    {
        Navigation.NavigateTo("users?page=2");
        var problem = new ApiProblem { Status = 502, Title = "Bad Gateway" };
        var list = RenderList(read: (_, _) => throw new ApiProblemException(problem));
        list.WaitForAssertion(() => list.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("The list could not be read."));
        list.FindAll("[role=alert] a").Single(link => link.TextContent == "Go to the first page").GetAttribute("href")!.ShouldEndWith("/users");

        problem = new ApiProblem { Status = 422, Code = "FCMS1712", Title = "The filter is too long", Detail = "At most 256 characters.", TraceId = "00-def" };
        list.Settle();
        Button(list, "Try again").Click();

        list.WaitForAssertion(() => list.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("The filter is too long"));
        list.Find("[role=alert] .fl-empty-state__text").InnerHtml.ShouldBe("At most 256 characters.<br>Trace id: 00-def");
    }

    // The first read ignores its cancellation and fails after the second has answered: its failure is not shown.
    [Fact]
    public void AnOvertakenReadThatFailsLateDoesNotReplaceTheNewerReadsRows()
    {
        var first = new TaskCompletionSource<RecordPage<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var list = RenderList(read: (query, _) => query.Search is null ? first.Task : Task.FromResult(new RecordPage<Row>([new("Grace")], 1)));

        Navigation.NavigateTo("users?q=grace");
        list.WaitForAssertion(() => Names(list).ShouldBe(["Grace"]));
        first.SetException(new HttpRequestException("offline"));

        list.WaitForAssertion(() => first.Task.IsFaulted.ShouldBeTrue());
        list.Render();
        list.FindAll("[role=alert]").ShouldBeEmpty();
        Names(list).ShouldBe(["Grace"]);
    }

    // The page's own count read, which OnCounted awaits, holds neither the rows nor the read that overtakes it meanwhile.
    [Fact]
    public void TheRowsShowWhileThePageCountsAndAReadThatOvertakesTheCountStaysLoading()
    {
        var counting = new TaskCompletionSource();
        var second = new TaskCompletionSource<RecordPage<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var counted = 0;
        var list = RenderList(
            read: (query, _) => query.Search is null ? Task.FromResult(new RecordPage<Row>([new("Ada")], 1)) : second.Task,
            configure: parameters => parameters.Add(list => list.OnCounted, async (RecordCount _) =>
            {
                await counting.Task;
                counted++;
            }));

        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        list.Find("table").HasAttribute("aria-busy").ShouldBeFalse();

        Navigation.NavigateTo("users?q=grace");
        list.WaitForAssertion(() => list.Find("table").GetAttribute("aria-busy").ShouldBe("true"));
        counting.SetResult();
        list.WaitForAssertion(() => counted.ShouldBe(1));
        list.Render();
        list.Find("table").GetAttribute("aria-busy").ShouldBe("true");

        second.SetResult(new([new("Grace")], 1));
        list.WaitForAssertion(() => Names(list).ShouldBe(["Grace"]));
        list.Find("table").HasAttribute("aria-busy").ShouldBeFalse();
    }

    [Fact]
    public void WhileThePagePastTheLastGivesWayToTheLastTheListStaysLoading()
    {
        Navigation.NavigateTo("users?page=9");
        var last = new TaskCompletionSource<RecordPage<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var list = RenderList(read: (query, _) => query.Page > 2 ? Task.FromResult(new RecordPage<Row>([], 30)) : last.Task);

        list.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/users?page=2"));
        list.Find("table").GetAttribute("aria-busy").ShouldBe("true");
        list.FindAll("nav.fl-pagination").ShouldBeEmpty();

        last.SetResult(new([new("Page 2")], 30));
        list.WaitForAssertion(() => Names(list).ShouldBe(["Page 2"]));
        list.Find("table").HasAttribute("aria-busy").ShouldBeFalse();
    }

    [Fact]
    public async Task ThePagesOwnFiltersAreReadFromTheAddressAndAChangeReadsTheFirstPageAgain()
    {
        Navigation.NavigateTo("users?status=failed&page=3&other=x");
        answer = query => new([new($"{query.Filter("status")}/{query.Filter("queue")} page {query.Page}")], 80);

        var list = RenderList(filters: ["status", "queue"]);

        list.WaitForAssertion(() => Names(list).ShouldBe(["failed/ page 3"]));
        reads.ShouldHaveSingleItem().Filters.ShouldBe(new Dictionary<string, string> { ["status"] = "failed" });
        list.Find(".fl-page-header__count").TextContent.ShouldBe("80 users match the filters");

        await list.InvokeAsync(() => list.Instance.SetFilter("queue", "mail out"));

        list.WaitForAssertion(() => Names(list).ShouldBe(["failed/mail out page 1"]));
        Navigation.Uri.ShouldEndWith("/users?status=failed&other=x&queue=mail%20out");
        announcer.Messages.ShouldBe(["80 found."]);

        await list.InvokeAsync(() => list.Instance.SetFilter("status", null));

        list.WaitForAssertion(() => Names(list).ShouldBe(["/mail out page 1"]));
        reads.Count.ShouldBe(3);
        OnRenderer(() => Should.Throw<ArgumentException>(() => list.Instance.SetFilter("other", "y")));
    }

    [Fact]
    public void AFilterThatFindsNothingSaysNothingMatchesAndAParameterThatIsNoFilterReadsNothingAgain()
    {
        Navigation.NavigateTo("users?status=failed");
        var list = RenderList(filters: ["status"]);
        list.WaitForAssertion(() => list.Find(".fl-table__empty .fl-empty-state__title").TextContent.ShouldBe("Nothing matches the filters."));
        list.FindAll(".fl-table__empty button").Select(button => button.TextContent.Trim()).ShouldBe(["Clear filters"]);

        Navigation.NavigateTo("users?status=failed&tab=2");

        list.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("tab=2"));
        list.Render();
        reads.Count.ShouldBe(1);
    }

    // A page at /users/{Id} is one instance for every id, so the list is rendered again at another path and reads afresh,
    // with the page and the filters of that address.
    [Fact]
    public void AListThatThePageRendersAtAnotherPathReadsThatPathsRecords()
    {
        Navigation.NavigateTo("users/a?page=2&status=failed");
        answer = query => new([new($"{new Uri(Navigation.Uri).AbsolutePath} {query.Filter("status")} page {query.Page}")], 60);
        var list = RenderList(filters: ["status"]);
        list.WaitForAssertion(() => Names(list).ShouldBe(["/users/a failed page 2"]));

        Navigation.NavigateTo("users/b");
        list.Render();

        list.WaitForAssertion(() => Names(list).ShouldBe(["/users/b  page 1"]));
        reads.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("q")]
    [InlineData("page")]
    public void AFilterCannotTakeTheQueryParameterOfTheSearchOrThePage(string name) =>
        Should.Throw<ArgumentException>(() => RenderList(filters: ["status", name])).Message.ShouldContain($"'{name}'");

    [Fact]
    public async Task AReloadReadsTheSamePageAgain()
    {
        answer = _ => new([new($"Read {reads.Count}")], 1);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Read 1"]));

        await list.InvokeAsync(() => list.Instance.ReloadAsync());

        list.WaitForAssertion(() => Names(list).ShouldBe(["Read 2"]));
    }

    [Fact]
    public async Task ARefreshReadsThePageInPlaceAndOneThatFailsKeepsTheRows()
    {
        answer = _ => new([new($"Read {reads.Count}")], 1);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Read 1"]));

        (await list.InvokeAsync(() => list.Instance.RefreshAsync())).ShouldBeTrue();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Read 2"]));

        answer = _ => throw new ApiProblemException(new ApiProblem { Status = 429, Code = "FCMS1001" });
        (await list.InvokeAsync(() => list.Instance.RefreshAsync())).ShouldBeFalse();

        Names(list).ShouldBe(["Read 2"]);
        list.FindAll("[role=alert]").ShouldBeEmpty();
    }

    // As after rows went: the page the address names is past the end, so the last page shows, as a read of the user's does.
    [Fact]
    public async Task ARefreshOfAPageNowPastTheEndShowsTheLastPage()
    {
        Navigation.NavigateTo("users?page=2");
        answer = query => query.Page == 2 ? new([new("Zed")], 30) : new([new("Ada")], 20);
        var list = RenderList();
        list.WaitForAssertion(() => Names(list).ShouldBe(["Zed"]));

        answer = query => query.Page == 2 ? new([], 20) : new([new("Ada")], 20);
        (await list.InvokeAsync(() => list.Instance.RefreshAsync())).ShouldBeFalse();

        list.WaitForAssertion(() => Names(list).ShouldBe(["Ada"]));
        Navigation.Uri.ShouldEndWith("/users");
        reads[^1].Page.ShouldBe(1);
    }

    // As while the router waits for the next page: the address is that page's, which the list never writes.
    [Fact]
    public async Task ARefreshThatAnswersOnceTheAddressIsAnotherPathsIsDropped()
    {
        Navigation.NavigateTo("users?page=3");
        var held = new TaskCompletionSource<RecordPage<Row>>();
        var list = RenderList((query, _) =>
        {
            reads.Add(query);
            return reads.Count == 1 ? Task.FromResult(new RecordPage<Row>([new("Zed")], 60)) : held.Task;
        });
        list.WaitForAssertion(() => Names(list).ShouldBe(["Zed"]));
        Task<bool> refresh = Task.FromResult(true);
        await list.InvokeAsync(() => { refresh = list.Instance.RefreshAsync(); });

        Navigation.NavigateTo("roles");
        held.SetResult(new([], 30));

        (await list.InvokeAsync(() => refresh)).ShouldBeFalse();
        Navigation.Uri.ShouldEndWith("/roles");
        Names(list).ShouldBe(["Zed"]);
        reads.Count.ShouldBe(2);
    }

    [Fact]
    public void AListThatIsNotSearchableHasNoSearchReadsNoneAndShowsThePagesFilters()
    {
        Navigation.NavigateTo("jobs?q=ada");

        var list = RenderList(searchable: false, filterContent: builder => builder.AddMarkupContent(0, "<div class=\"fl-toolbar__group\">Status</div>"));

        list.WaitForAssertion(() => reads.ShouldBe([new RecordQuery(null, 1, 25)]));
        list.FindAll("form[role=search]").ShouldBeEmpty();
        list.Find(".fl-toolbar").GetAttribute("aria-label").ShouldBe("Filters");
        list.Find(".fl-toolbar > .fl-toolbar__group").TextContent.ShouldBe("Status");
    }

    [Fact]
    public void AListWithNeitherSearchNorFiltersHasNoToolbarAndTheIntroductionAndActionsAreInTheHeader()
    {
        var list = RenderList(searchable: false, configure: parameters => parameters
            .Add(list => list.Introduction, "A key lets a client call the API.")
            .Add(list => list.Actions, builder => builder.AddMarkupContent(0, "<a class=\"fl-button\" href=\"api-keys/new\">New key</a>")));

        list.WaitForAssertion(() => reads.Count.ShouldBe(1));
        list.FindAll(".fl-toolbar").ShouldBeEmpty();
        list.Find(".fl-page-header__subtitle").TextContent.ShouldBe("A key lets a client call the API.");
        list.Find(".fl-page-header__actions a").TextContent.ShouldBe("New key");
    }

    // GET /api-keys answers every key: the list's search and pages are made over them in the browser.
    [Fact]
    public void AListWhoseApiAnswersEveryRecordSearchesAndPagesInTheBrowser()
    {
        Row[] all = [.. Enumerable.Range(1, 30).Select(number => new Row($"Key {number}"))];
        static bool Matches(Row row, string search) => row.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase);

        var second = BrowserPages.Of(all, new RecordQuery(null, 2, 25), Matches);
        second.Items.ShouldBe(all[25..]);
        second.Total.ShouldBe(30);
        BrowserPages.Of(all, new RecordQuery("key 1", 1, 25), Matches).Items.Select(row => row.Name)
            .ShouldBe(["Key 1", "Key 10", "Key 11", "Key 12", "Key 13", "Key 14", "Key 15", "Key 16", "Key 17", "Key 18", "Key 19"]);
        var past = BrowserPages.Of(all, new RecordQuery(null, int.MaxValue, 25), Matches);
        past.Items.ShouldBeEmpty();
        past.Total.ShouldBe(30);

        Navigation.NavigateTo("api-keys?q=key%202&page=4");
        var list = RenderList(read: (query, _) => Task.FromResult(BrowserPages.Of(all, query, Matches)));

        list.WaitForAssertion(() => Names(list).ShouldBe(["Key 2", "Key 20", "Key 21", "Key 22", "Key 23", "Key 24", "Key 25", "Key 26", "Key 27", "Key 28", "Key 29"]));
        Navigation.Uri.ShouldEndWith("/api-keys?q=key%202");
    }

    private IRenderedComponent<RecordList<Row>> RenderList(
        Func<RecordQuery, CancellationToken, Task<RecordPage<Row>>>? read = null,
        bool searchable = true,
        string[]? filters = null,
        RenderFragment? filterContent = null,
        Action<ComponentParameterCollectionBuilder<RecordList<Row>>>? configure = null) =>
        Render<RecordList<Row>>(parameters =>
        {
            parameters
                .Add(list => list.Label, "Users")
                .Add(list => list.CountLabel, "users")
                .Add(list => list.CountLabelOne, "user")
                .Add(list => list.EmptyText, "No users yet.")
                .Add(list => list.EmptyActions, builder => builder.AddMarkupContent(0, "<a class=\"fl-button\" href=\"users/new\">New user</a>"))
                .Add(list => list.Searchable, searchable)
                .Add(list => list.Filters, filters ?? [])
                .Add(list => list.FilterContent, filterContent)
                .Add(list => list.Columns, Columns)
                .Add(list => list.RowId, row => row.Name)
                .Add(list => list.Read, read ?? ((query, _) =>
                {
                    reads.Add(query);
                    return Task.FromResult(answer(query));
                }));
            configure?.Invoke(parameters);
        });

    private static List<string> Names(IRenderedComponent<RecordList<Row>> list) =>
        [.. list.FindAll("tr[data-fl-table-row] > th").Select(cell => cell.TextContent.Trim())];

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<RecordList<Row>> list, string text) =>
        list.FindAll("button").Single(button => button.TextContent.Trim() == text);

    public sealed record Row(string Name);

    private sealed class RecordingAnnouncer : IAnnouncer
    {
        public List<string> Messages { get; } = [];

        public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite) => Messages.Add(message);
    }
}
