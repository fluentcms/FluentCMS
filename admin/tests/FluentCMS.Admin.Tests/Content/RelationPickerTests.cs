using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Pickers;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The relation picker as a service, drawn once by the shell: what it answers, the search and the filters it sends, "Load more",
// its states and the relation filter of the content list.
public sealed class RelationPickerTests : RelationTesting
{
    private static readonly CancellationToken Token = Xunit.TestContext.Current.CancellationToken;

    private IRelationPicker Pickers => Services.GetRequiredService<IRelationPicker>();

    [Fact]
    public async Task ThePickerAnswersTheChosenEntriesAndCancelAnswersNothing()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var grace = Content.Add("author", new JsonObject { ["name"] = "Grace Hopper" });
        StartShell();
        (await App.InvokeAsync(() => Pickers.PickAsync(new RelationPickerRequest { Type = "secret" }, Token))).ShouldBeNull();

        var picking = Open(new RelationPickerRequest { Type = "author", Selected = [ada] });
        App.WaitForAssertion(() => Rows().ShouldBe(["Ada Lovelace", "Grace Hopper"]));
        Picker.QuerySelector("h2")!.TextContent.ShouldBe(Text("Content.Relation.PickerTitleOne", "Author"));
        Picker.QuerySelector("input:checked")!.GetAttribute("aria-label").ShouldBe(Text("Content.Relation.ChooseRow", "Ada Lovelace"));
        Choose("Grace Hopper");
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();
        var chosen = await picking.WaitAsync(TimeSpan.FromSeconds(10), Token);
        chosen.ShouldNotBeNull().Single().Id.ShouldBe(grace);

        picking = Open(new RelationPickerRequest { Type = "author" });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(2));
        Choose("Ada Lovelace");
        App.Settle();
        Button(Footer, Text("Content.Relation.Cancel")).Click();
        (await picking.WaitAsync(TimeSpan.FromSeconds(10), Token)).ShouldBeNull();
    }

    [Fact]
    public void TheSearchIsAContainsFilterOnTheLabelAndTheStatusIsSent()
    {
        Content.Add("tag", new JsonObject { ["name"] = "dotnet" });
        Content.Add("tag", new JsonObject { ["name"] = "headless" });
        StartShell();
        Open(new RelationPickerRequest { Type = "tag", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(2));
        Content.Reads.Last().ShouldContain("fields=id,status,name,updatedAt");
        Content.Reads.Last().ShouldContain("pageSize=25");

        Search("net");
        App.WaitForAssertion(() => Rows().ShouldBe(["dotnet"]));
        Content.Reads.Last().ShouldContain("filter[name][contains]=net");
        Content.Reads.Last().ShouldNotContain("q=");

        App.Settle();
        Button(App.Find("#relation-picker-status-menu"), Text("Content.Status.published")).Click();
        App.WaitForAssertion(() => Content.Reads.Last().ShouldContain("filter[status][eq]=published"));
        Content.Reads.Last().ShouldContain("filter[name][contains]=net");
    }

    // A target with a searchable field, in a site with a search index, searches with q, as the content list does.
    [Fact]
    public void TheSearchOfASearchableTargetInASiteWithAnIndexSendsQ()
    {
        var name = Field("name", required: true);
        name["searchable"] = true;
        Management.SetTypes(MainSite, Type("tag", fields: name));
        Content.Add("tag", new JsonObject { ["name"] = "dotnet" });
        StartShell();
        Open(new RelationPickerRequest { Type = "tag", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));

        Search("net");

        App.WaitForAssertion(() => Content.Reads.Last().ShouldContain("q=net"));
        Content.Reads.Last().ShouldNotContain("filter[name]");
    }

    [Fact]
    public async Task TheSearchBoxIsEmptiedAtEachOpening()
    {
        Content.Add("tag", new JsonObject { ["name"] = "dotnet" });
        StartShell();
        var picking = Open(new RelationPickerRequest { Type = "tag" });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));
        App.Find("dialog#relation-picker input[type='search']").Input("not sent");
        App.Settle();
        Button(Footer, Text("Content.Relation.Cancel")).Click();
        (await picking.WaitAsync(TimeSpan.FromSeconds(10), Token)).ShouldBeNull();

        _ = Open(new RelationPickerRequest { Type = "tag" });

        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));
        App.Find("dialog#relation-picker input[type='search']").GetAttribute("value").ShouldBeNullOrEmpty();
    }

    [Fact]
    public async Task ASchemaThatCannotBeReadOpensNoPicker()
    {
        StartShell();
        Services.GetRequiredService<SiteMetadata>().ForgetSchema();
        Management.Answer = (method, path) => path == "schema" ? ServerProblem(HttpStatusCode.InternalServerError, "FCMS0001", "Failed", "Failed") : null;

        (await App.InvokeAsync(() => Pickers.PickAsync(new RelationPickerRequest { Type = "tag" }, Token))).ShouldBeNull();
    }

    [Fact]
    public void LoadMoreReadsTheNextPageByTheCursorOfTheLast()
    {
        for (var n = 1; n <= 30; n++)
        {
            Content.Add("tag", new JsonObject { ["name"] = $"tag {n:D2}" });
        }

        StartShell();
        Open(new RelationPickerRequest { Type = "tag", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(25));

        App.Settle();
        Button(Picker, Text("Content.Relation.LoadMore")).Click();

        App.WaitForAssertion(() => Rows().Count.ShouldBe(30));
        Content.Reads.Last().ShouldContain("cursor=25");
        Picker.QuerySelectorAll("button").ShouldNotContain(button => button.TextContent.Trim() == Text("Content.Relation.LoadMore"));
    }

    [Fact]
    public async Task ALoadMoreThatFailsKeepsTheRowsAndTheChoiceAndIsPressedAgain()
    {
        var ids = new List<Guid>();
        for (var n = 1; n <= 30; n++)
        {
            ids.Add(Content.Add("tag", new JsonObject { ["name"] = $"tag {n:D2}" }));
        }

        StartShell();
        var picking = Open(new RelationPickerRequest { Type = "tag" });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(25));
        Choose("tag 03");
        Management.Answer = (method, path) => path == "content/tag" ? ServerProblem(HttpStatusCode.InternalServerError, "FCMS0001", "Failed", "Failed") : null;
        App.Settle();
        Button(Picker, Text("Content.Relation.LoadMore")).Click();

        App.WaitForAssertion(() => Picker.QuerySelector("[role='alert']")!.TextContent.ShouldContain(Text("Content.List.Failed")));
        Rows().Count.ShouldBe(25);
        Button(Footer, Text("Content.Relation.Choose")).HasAttribute("disabled").ShouldBeFalse();
        Management.Answer = null;
        App.Settle();
        Button(Picker, Text("Content.Relation.LoadMore")).Click();
        App.WaitForAssertion(() => Rows().Count.ShouldBe(30));
        Picker.QuerySelector("[role='alert']").ShouldBeNull();
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();

        var chosen = await picking.WaitAsync(TimeSpan.FromSeconds(10), Token);
        chosen.ShouldNotBeNull().Single().Id.ShouldBe(ids[2]);
    }

    // A relation to one entry pages as one to many does, so an entry past the first page can be chosen without a search.
    [Fact]
    public async Task ARelationToOneEntryLoadsMoreAndChoosesAnEntryPastTheFirstPage()
    {
        var ids = new List<Guid>();
        for (var n = 1; n <= 30; n++)
        {
            ids.Add(Content.Add("tag", new JsonObject { ["name"] = $"tag {n:D2}" }));
        }

        StartShell();
        var picking = Open(new RelationPickerRequest { Type = "tag" });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(25));

        App.Settle();
        Button(Picker, Text("Content.Relation.LoadMore")).Click();
        App.WaitForAssertion(() => Rows().Count.ShouldBe(30));
        Choose("tag 30");
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();

        var chosen = await picking.WaitAsync(TimeSpan.FromSeconds(10), Token);
        chosen.ShouldNotBeNull().Single().Id.ShouldBe(ids[^1]);
    }

    [Fact]
    public void TheStatesOfThePicker()
    {
        var hold = new TaskCompletionSource();
        StartShell();
        Management.HoldPath = path => path.Contains("/content/author", StringComparison.Ordinal) ? hold.Task : null;

        Open(new RelationPickerRequest { Type = "author" });
        App.WaitForAssertion(() => Picker.QuerySelector("[role='status']")!.TextContent.ShouldBe(Text("Content.Relation.Loading")));
        Button(Footer, Text("Content.Relation.Choose")).HasAttribute("disabled").ShouldBeTrue();
        hold.SetResult();
        App.WaitForAssertion(() => Picker.QuerySelector(".fl-empty-state__title")!.TextContent.ShouldBe(Text("Content.List.Empty")));
        Button(Footer, Text("Content.Relation.Choose")).HasAttribute("disabled").ShouldBeTrue();

        Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        Search("zzz");
        App.WaitForAssertion(() => Picker.QuerySelector(".fl-empty-state__title")!.TextContent.ShouldBe(Text("Content.List.NoMatch")));
        Button(Footer, Text("Content.Relation.Choose")).HasAttribute("disabled").ShouldBeFalse();
        App.Settle();
        Button(Picker, Text("Content.Filter.Clear")).Click();
        App.WaitForAssertion(() => Rows().ShouldBe(["Ada Lovelace"]));

        Management.Answer = (method, path) => path == "content/author" ? ServerProblem(HttpStatusCode.InternalServerError, "FCMS0001", "Failed", "Failed") : null;
        Search("ada");
        App.WaitForAssertion(() => Picker.QuerySelector("[role='alert'] .fl-empty-state__title")!.TextContent.ShouldBe(Text("Content.List.Failed")));
        Button(Footer, Text("Content.Relation.Choose")).HasAttribute("disabled").ShouldBeTrue();
        Management.Answer = null;
        App.Settle();
        Button(Picker, Text("Content.List.TryAgain")).Click();
        App.WaitForAssertion(() => Rows().ShouldBe(["Ada Lovelace"]));
    }

    [Fact]
    public void TheRelationFilterOfTheListTakesThePicker()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
        Content.Add("article", new JsonObject { ["title"] = "Notes" });
        StartShell("content/article");
        var navigation = Services.GetRequiredService<NavigationManager>();
        App.WaitForAssertion(() => App.FindAll("main .fl-toolbar").ShouldNotBeEmpty());

        App.Settle();
        Button(App.Find("main .fl-toolbar"), Text("Content.Filter.Add")).Click();
        App.Find("#filter-dialog select").Change("author");
        App.WaitForAssertion(() => Button(App.Find("#filter-dialog"), Text("Content.Relation.ChooseEntry")));
        App.Settle();
        Button(App.Find("#filter-dialog"), Text("Content.Relation.ChooseEntry")).Click();
        App.WaitForAssertion(() => Rows().ShouldBe(["Ada Lovelace"]));
        Choose("Ada Lovelace");
        App.Settle();
        Button(Footer, Text("Content.Relation.Choose")).Click();
        App.WaitForAssertion(() => App.Find("#filter-dialog").TextContent.ShouldContain("Ada Lovelace"));
        App.Settle();
        Button(App.Find("#filter-dialog"), Text("Content.Filter.Apply")).Click();

        App.WaitForAssertion(() => Uri.UnescapeDataString(navigation.Uri).ShouldContain($"filter[author][eq]={ada:D}"));
    }

    // A picker cannot open itself, so a relation filter inside it finds the target's entries by their label in a combobox.
    [Fact]
    public void ARelationFilterInsideThePickerChoosesItsEntriesInACombobox()
    {
        var ada = Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        Content.Add("author", new JsonObject { ["name"] = "Grace Hopper" });
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
        Content.Add("article", new JsonObject { ["title"] = "Notes", ["author"] = ada.ToString("D") });
        StartShell();
        Open(new RelationPickerRequest { Type = "article", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));

        App.Settle();
        Button(Picker.QuerySelector(".fl-toolbar")!, Text("Content.Filter.Add")).Click();
        App.Find("#relation-picker-filter-dialog select").Change("author");
        App.WaitForAssertion(() => App.Find("#relation-picker-filter-dialog input[role='combobox']").Input("Ada"));
        var dialog = App.Find("#relation-picker-filter-dialog");
        dialog.TextContent.ShouldContain(Text("Content.Filter.EntriesHelp", "Author", "25"));
        dialog.QuerySelectorAll("button").ShouldNotContain(button => button.TextContent.Trim() == Text("Content.Relation.ChooseEntry"));
        App.WaitForAssertion(() => Content.Reads.Last().ShouldContain("filter[name][contains]=Ada"));
        App.WaitForAssertion(() => App.Find("#relation-picker-filter-dialog [role='option']").TextContent.ShouldContain("Ada Lovelace"));
        App.Settle();
        App.Find("#relation-picker-filter-dialog [role='option']").Click();
        Button(App.Find("#relation-picker-filter-dialog"), Text("Content.Filter.Apply")).Click();

        App.WaitForAssertion(() => Uri.UnescapeDataString(Content.Reads.Last()).ShouldContain($"filter[author][eq]={ada:D}"));
        App.WaitForAssertion(() => Picker.QuerySelector(".fl-toolbar")!.TextContent.ShouldContain("Ada Lovelace"));
    }

    // A failed search says so in the combobox, not that no entry matches.
    [Fact]
    public void AFailedSearchOfARelationFilterSaysItFailed()
    {
        Content.Add("author", new JsonObject { ["name"] = "Ada Lovelace" });
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
        Content.Add("article", new JsonObject { ["title"] = "Notes" });
        var respond = Management.Respond!;
        Management.Respond = (request, path, body) => request.RequestUri!.Query.Contains("contains", StringComparison.Ordinal)
            ? Problem(HttpStatusCode.InternalServerError, "FCMS0500")
            : respond(request, path, body);
        var log = new ToolbarLog();
        Services.AddSingleton<ILogger<ListToolbar>>(log);
        StartShell();
        Open(new RelationPickerRequest { Type = "article", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));

        App.Settle();
        Button(Picker.QuerySelector(".fl-toolbar")!, Text("Content.Filter.Add")).Click();
        App.Find("#relation-picker-filter-dialog select").Change("author");
        App.WaitForAssertion(() => App.Find("#relation-picker-filter-dialog input[role='combobox']").Input("Ada"));

        App.WaitForAssertion(() => App.Find("#relation-picker-filter-dialog").TextContent.ShouldContain(Text("Shell.Library.ComboboxSearchFailed")));
        App.FindAll("#relation-picker-filter-dialog [role='option']").ShouldBeEmpty();
        App.WaitForAssertion(() => log.Events.ShouldContain("RelationSearchFailed"));
    }

    [Fact]
    public void ARelationFilterInsideThePickerToATypeTheUserMayNotReadTakesIds()
    {
        var author = Field("author", "relation");
        author["relation"] = new JsonObject { ["target"] = "author" };
        Management.SetTypes(MainSite, Type("article", fields: [Field("title"), author]), Type("author", fields: Field("name", required: true)));
        Management.Access[MainSite]["types"]!.AsObject().Remove("author");
        Content.Add("article", new JsonObject { ["title"] = "Notes" });
        StartShell();
        Open(new RelationPickerRequest { Type = "article", Multiple = true });
        App.WaitForAssertion(() => Rows().Count.ShouldBe(1));

        App.Settle();
        Button(Picker.QuerySelector(".fl-toolbar")!, Text("Content.Filter.Add")).Click();
        App.Find("#relation-picker-filter-dialog select").Change("author");

        App.WaitForAssertion(() => App.FindAll("#relation-picker-filter-dialog input[role='combobox']").ShouldBeEmpty());
        App.Find("#relation-picker-filter-dialog").TextContent.ShouldContain(Text("Content.Filter.IdHelp"));
    }

    private Task<IReadOnlyList<ContentEntry>?> Open(RelationPickerRequest request)
    {
        Task<IReadOnlyList<ContentEntry>?> picking = null!;
        App.InvokeAsync(() => { picking = Pickers.PickAsync(request, Token); }).GetAwaiter().GetResult();
        return picking;
    }

    private sealed class ToolbarLog : ILogger<ListToolbar>
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string?> _events = new();

        public IReadOnlyCollection<string?> Events => [.. _events];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _events.Enqueue(eventId.Name);
    }
}
