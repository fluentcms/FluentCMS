using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// The list of the types: what it shows of each, what a caller without a permission does not get, the retired types with
// restore, delete for good and the deletions that stopped, and the export.
public sealed class TypesPageTests : ContentTypesTestContext
{
    public TypesPageTests()
    {
        Server.Add("collection", "event", "Events", entries: 3, FakeTypes.Field("title"));
        Server.Add("block", "quote", "Quote", fields: FakeTypes.Field("text")).UsedBy.Add(Use("event", "sections"));
        Server.Types.Add(new StoredType("collection", new JsonObject { ["name"] = "article", ["displayName"] = "Article", ["fields"] = new JsonArray(FakeTypes.Field("title")) }) { Runtime = false });
    }

    [Fact]
    public void TheListShowsEachTypeWithWhereItIsDefinedAndWhatUsesIt()
    {
        var cut = Open("types");

        var rows = Rows(cut);
        rows.Length.ShouldBe(3);
        rows[0].ShouldSatisfyAllConditions(row => row.ShouldContain("Article"), row => row.ShouldContain("Code"), row => row.ShouldContain("Not counted"));
        rows[1].ShouldSatisfyAllConditions(row => row.ShouldContain("Events"), row => row.ShouldContain("Here"), row => row.ShouldContain("3 entries"));
        rows[2].ShouldSatisfyAllConditions(row => row.ShouldContain("Quote"), row => row.ShouldContain("Block"), row => row.ShouldContain("In 1 type"));
        HasButton(cut, "Actions for Article").ShouldBeFalse();
        HasButton(cut, "Actions for Events").ShouldBeTrue();
    }

    [Fact]
    public void TheListIsNarrowedByKindAndByName()
    {
        Rows(Open("types?show=block")).ShouldHaveSingleItem().ShouldContain("Quote");

        var cut = Open("types");
        Act(cut, () => cut.Find("#types-search").Input("eve"));

        cut.WaitForAssertion(() => Rows(cut).ShouldHaveSingleItem().ShouldContain("Events"));
    }

    [Fact]
    public void AReaderGetsNoActionAndNoPageToWriteOn()
    {
        Context.Permissions.RemoveWhere(permission => permission != "types.read");
        Server.Types[0].Retired = true;

        var cut = Open("types");
        foreach (var action in new[] { "New type", "Export and import", "Actions for Events", "Actions for Quote" })
        {
            HasButton(cut, action).ShouldBeFalse(action);
        }

        HasButton(cut, "Export…").ShouldBeTrue();
        Open("types/new").Markup.ShouldContain("You cannot open this page");
        Open("types/import").Markup.ShouldContain("You cannot open this page");
        var retired = Open("types?show=retired");
        (HasButton(retired, "Restore Events"), HasButton(retired, "Delete for good… Events")).ShouldBe((false, false));

        // The deletions need a permission of their own, which the server asks for too.
        Server.Requests.ShouldNotContain(request => request.Path == "types/deletions");
    }

    [Theory]
    [InlineData("types.manage", true, false)]
    [InlineData("types.delete", false, true)]
    public void RestoreAndDeleteEachNeedTheirPermission(string held, bool restores, bool deletes)
    {
        Context.Permissions.IntersectWith(["types.read", held]);
        Server.Types[0].Retired = true;

        var cut = Open("types?show=retired");

        (HasButton(cut, "Restore Events"), HasButton(cut, "Delete for good… Events")).ShouldBe((restores, deletes));
    }

    [Fact]
    public void ADeletionOfATypeIsLookedAtAgain()
    {
        Server.Types[0].Retired = true;
        HasButton(Open("types?show=retired"), "Look again").ShouldBeFalse();
        Server.Types[0].Purging = true;
        var cut = Open("types?show=retired");
        cut.Markup.ShouldContain("Events");
        Server.Types.RemoveAt(0);

        Act(cut, () => Button(cut, "Look again").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldNotContain("Events"));
        HasButton(cut, "Look again").ShouldBeFalse();
    }

    [Fact]
    public void AReadThatFailsSaysSoAndIsTriedAgain()
    {
        Server.Refuse = _ => throw new HttpRequestException("down");
        var cut = Open("types");
        cut.Markup.ShouldContain("The server did not answer");

        Server.Refuse = null;
        Act(cut, () => Button(cut, "Try again").Click());

        cut.WaitForAssertion(() => Rows(cut).Length.ShouldBe(3));
    }

    [Fact]
    public void ARetireSaysWhatItHidesAndIsSavedAtOnce()
    {
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "typeRetired", ["typeKind"] = "collection", ["type"] = "event", ["effect"] = "hidden", ["entries"] = 3 });
        var cut = Open("types");

        Act(cut, () => Button(cut, "Retire the type…").Click());
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Its 3 entries are kept"));
        Server.Writes.ShouldBeEmpty();
        Server.Plans.Single()["retired"]!.GetValue<bool>().ShouldBeTrue();
        Act(cut, () => Button(cut, "Retire the type").Click());

        cut.WaitForAssertion(() => Rows(cut).Length.ShouldBe(2));
        Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/event/retire?kind=collection");
        Toasts.Titles.ShouldContain("Events was retired.");
    }

    [Fact]
    public void ATypeThatIsInUseIsNotRetired()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1222", ["type"] = "quote", ["message"] = "The field event.sections names it." });
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1200", ["type"] = "quote", ["message"] = "Something else is wrong." });
        var cut = Open("types?show=block");

        Act(cut, () => Button(cut, "Retire the type…").Click());

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Quote cannot be retired yet"));
        cut.Find("#retire").TextContent.ShouldSatisfyAllConditions(
            text => text.ShouldContain("Retire that field first, or choose another one in it."),
            text => text.ShouldContain("Something else is wrong."),
            text => text.ShouldNotContain("The field event.sections names it."));
        cut.Find("#retire a").GetAttribute("href").ShouldBe("types/event?field=sections");
        HasButton(cut, "Retire the type").ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void ARestoreAsksWhenTheTrashWouldLoseEntries(int past)
    {
        Server.Types[0].Retired = true;
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "typeRestored", ["typeKind"] = "collection", ["type"] = "event", ["effect"] = "shown", ["entries"] = 3, ["trashedPastRetention"] = past });
        var cut = Open("types?show=retired");

        Act(cut, () => Button(cut, "Restore Events").Click());
        if (past > 0)
        {
            cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("2 entries in its trash are older"));
            Server.Writes.ShouldBeEmpty();
            Act(cut, () => Button(cut, "Restore").Click());
        }

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Events was restored."));
        Server.Types[0].Retired.ShouldBeFalse();
    }

    [Fact]
    public void ATypeWithEntriesIsDeletedOnlyAfterItsNameIsTyped()
    {
        Server.Types[0].Retired = true;
        var cut = Open("types?show=retired");

        Act(cut, () => Button(cut, "Delete for good… Events").Click());
        cut.WaitForElement("#delete-type-name");
        cut.Find("#delete-type").TextContent.ShouldContain("with its 3 entries");
        Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeTrue();
        Act(cut, () => cut.Find("#delete-type-name").Input("events"));
        Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeTrue();
        Act(cut, () => cut.Find("#delete-type-name").Input("event"));
        Act(cut, () => Button(cut, "Delete for good").Click());

        cut.WaitForAssertion(() => Rows(cut).ShouldHaveSingleItem().ShouldContain("Waiting for deletion"));
        Toasts.Shown[^1].Text!.ShouldContain("in about a minute");
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Method, sent.Path).ShouldBe((HttpMethod.Delete, "types/event?kind=collection&version=1&confirm=event"));
        cut.Find("tbody a[href^='jobs/']").TextContent.ShouldStartWith("Open the job");
    }

    // A block has no entries of its own: it is taken out of those that hold it, and the server asks for its name all the same.
    [Theory]
    [InlineData(1, "1 entry holds this block. It is taken out of it")]
    [InlineData(4, "4 entries hold this block. It is taken out of them")]
    public void ABlockIsTakenOutOfTheEntriesThatHoldIt(int holders, string text)
    {
        (Server.Types[1].Retired, Server.Types[1].Entries) = (true, holders);
        Server.Types[1].UsedBy.Clear();
        var cut = Open("types?show=retired");
        Rows(cut).ShouldHaveSingleItem().ShouldSatisfyAllConditions(row => row.ShouldContain("Not counted"), row => row.ShouldNotContain("No entry"));

        Act(cut, () => Button(cut, "Delete for good… Quote").Click());
        cut.WaitForElement("#delete-type-name");
        Act(cut, () => cut.Find("#delete-type-name").Input("quote"));
        cut.Find("#delete-type").TextContent.ShouldSatisfyAllConditions(said => said.ShouldContain(text), said => said.ShouldNotContain("Versions"), said => said.ShouldNotContain("The type is deleted with"));
        Act(cut, () => Button(cut, "Delete for good").Click());

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/quote?kind=block&version=1&confirm=quote"));
        Open("types/quote").Markup.ShouldContain(holders == 1 ? "In 1 entry" : "In 4 entries");
    }

    // Entries made after the count move no version, so the server asks for a name the dialog had no field for.
    [Fact]
    public void ANameThatIsMissingIsAskedForAfterAnotherCount()
    {
        (Server.Types[0].Retired, Server.Types[0].Entries) = (true, 0);
        var cut = Open("types?show=retired");
        Act(cut, () => Button(cut, "Delete for good… Events").Click());
        cut.WaitForAssertion(() => Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeFalse());
        Server.Types[0].Entries = 2;

        Act(cut, () => Button(cut, "Delete for good").Click());

        cut.WaitForElement("#delete-type-name");
        cut.Find("#delete-type").TextContent.ShouldContain("Entries came in meanwhile");
    }

    // The server refuses it as long as a field names the type, a retired one too.
    [Fact]
    public void ATypeARetiredFieldNamesIsNotDeletedYet()
    {
        Server.Types[1].Retired = true;
        var cut = Open("types?show=retired");

        Act(cut, () => Button(cut, "Delete for good… Quote").Click());

        cut.WaitForAssertion(() => cut.Find("#delete-type").TextContent.ShouldContain("Events, in its field Sections"));
        cut.Settle();
        cut.Find("#delete-type a").GetAttribute("href").ShouldBe("types/event?field=sections");
        HasButton(cut, "Delete for good").ShouldBeFalse();
    }

    [Fact]
    public void ACountThatFailsIsTriedAgain()
    {
        Server.Types[0].Retired = true;
        Server.Refuse = request => request.Path.Contains("/entries", StringComparison.Ordinal) ? throw new HttpRequestException("down") : null;
        var cut = Open("types?show=retired");
        Act(cut, () => Button(cut, "Delete for good… Events").Click());
        cut.WaitForAssertion(() => cut.Find("#delete-type").TextContent.ShouldContain("The entries could not be counted"));
        cut.Find("#delete-type").TextContent.ShouldNotContain("Counting the entries");

        Server.Refuse = null;
        Act(cut, () => Button(cut, "Try again").Click());

        cut.WaitForElement("#delete-type-name");
    }

    [Fact]
    public void ARetireThatCannotBeCheckedIsNoRefusal()
    {
        Server.Refuse = request => request.Path == "types/plan" ? throw new HttpRequestException("down") : null;
        var cut = Open("types");
        Act(cut, () => Button(cut, "Retire the type…").Click());
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("The changes could not be checked"));
        cut.Find("#retire").TextContent.ShouldNotContain("cannot be retired");
        cut.FindAll("#retire .admin-text").ShouldBeEmpty();

        Server.Refuse = null;
        Act(cut, () => Button(cut, "Try again").Click());

        cut.WaitForAssertion(() => HasButton(cut, "Retire the type").ShouldBeTrue());
    }

    [Fact]
    public void ARefusedRestoreSaysThatItIsOne()
    {
        Server.Types[0].Retired = true;
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1222", ["type"] = "event", ["message"] = "It names a retired block." });
        var cut = Open("types?show=retired");

        Act(cut, () => Button(cut, "Restore Events").Click());

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Events cannot be restored yet"));
        cut.Find("#retire").TextContent.ShouldContain("It names a retired block.");
    }

    // Reading the field types needs schema.read, which a caller may lack beside types.read.
    [Fact]
    public void WithoutTheFieldTypesOnlyTheBuilderLacksSomething()
    {
        Server.Refuse = request => request.Path == "schema/field-types" ? FakeTypes.Problem(403, "FCMS1101", "Not allowed.") : null;

        Rows(Open("types")).Length.ShouldBe(3);
        Open("types/event").Markup.ShouldContain("schema.read");
        Context.Permissions.IntersectWith(["types.read"]);
        Open("types/event").Markup.ShouldNotContain("schema.read");
    }

    [Fact]
    public void TypesThatShareANameAreToldApart()
    {
        Server.Add("component", "event", "Event card");

        Open("types").FindAll(".fl-table__title a").Select(link => link.GetAttribute("href")).ShouldBe(["types/article", "types/event?kind=component", "types/event?kind=collection", "types/quote?kind=block"]);
        var cut = Open("types/event");

        cut.Markup.ShouldContain("Several types have the name “event”");
        cut.FindAll(".fl-empty-state a").Select(link => link.GetAttribute("href")).ShouldBe(["types/event?kind=collection", "types/event?kind=component"]);
    }

    // The names of the two pages can only be those of types in code, whose address then says the kind.
    [Fact]
    public void ATypeInCodeWithTheNameOfAPageOpens()
    {
        Server.Types.Add(new StoredType("collection", new JsonObject { ["name"] = "new", ["displayName"] = "New", ["fields"] = new JsonArray(FakeTypes.Field("title")) }) { Runtime = false });

        Open("types").FindAll(".fl-table__title a").Select(link => link.GetAttribute("href")).ShouldContain("types/new?kind=collection");
        Open("types/new?kind=collection").Find("h1").TextContent.ShouldBe("New");
        Open("types/new").Find("h1").TextContent.ShouldBe("New type");
    }

    [Fact]
    public void ADeletionThatStoppedSaysWhyAndIsStartedAgain()
    {
        (Server.Types[0].Retired, Server.Types[0].Purging) = (true, true);
        var job = Guid.NewGuid();
        Server.Deletions.Add(new JsonObject { ["typeId"] = "type-event", ["type"] = "event", ["kind"] = "collection", ["state"] = "failed", ["jobId"] = job, ["error"] = "A hook refused it." });
        Server.Deletions.Add(new JsonObject { ["typeId"] = "type-old", ["type"] = "old", ["kind"] = "collection", ["state"] = "done" });
        var cut = Open("types?show=retired");

        var alert = cut.Find(".fl-alert--danger");
        alert.TextContent.ShouldSatisfyAllConditions(text => text.ShouldContain("A deletion stopped"), text => text.ShouldContain("“event”"), text => text.ShouldContain("A hook refused it."));
        alert.QuerySelector("a")!.GetAttribute("href").ShouldBe($"jobs/{job:D}");
        Rows(cut).ShouldHaveSingleItem().ShouldContain("Stopped");
        Act(cut, () => Button(cut, "Start again event").Click());

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The deletion of event started again."));
        Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/event?kind=collection&version=1&confirm=event");
    }

    [Fact]
    public void ADeletionThatHasEndedMeanwhileIsNoFailureWhenItIsStartedAgain()
    {
        Server.Deletions.Add(new JsonObject { ["typeId"] = "type-event", ["type"] = "event", ["kind"] = "collection", ["fieldId"] = "f-old", ["field"] = "old", ["state"] = "failed" });
        var cut = Open("types?show=retired");
        Server.Deletions[0]!["state"] = "done";
        Server.Refuse = request => request.Method == HttpMethod.Delete ? FakeTypes.Problem(404, "FCMS1905", "There is no such field.") : null;

        Act(cut, () => Button(cut, "Start again old").Click());

        cut.WaitForAssertion(() => cut.FindAll(".fl-alert--danger").ShouldBeEmpty());
        Server.Writes.ShouldHaveSingleItem().Method.ShouldBe(HttpMethod.Delete);
        Toasts.Titles.ShouldBeEmpty();
    }

    [Fact]
    public void AnExportNamesWhatTheFileHoldsAndIsGivenToTheBrowser()
    {
        var cut = Open("types");

        Act(cut, () => Button(cut, "Export…").Click());
        cut.WaitForAssertion(() => cut.Find("#export").TextContent.ShouldContain("content-types.json"));
        Act(cut, () => Button(cut, "Download the file").Click());

        cut.WaitForAssertion(() => Server.Requests.ShouldContain(request => request.Path == "types/export"));
    }

    private static JsonObject Use(string type, string field) =>
        new() { ["type"] = type, ["kind"] = "collection", ["origin"] = "runtime", ["field"] = field, ["fieldId"] = $"f-{field}", ["retired"] = false };

    private static string[] Rows(IRenderedComponent<TypesPage> cut)
    {
        cut.Settle();
        return [.. cut.FindAll("tbody tr").Select(row => row.TextContent)];
    }
}
