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
        cut.Find("#types-search").Input("eve");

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
    public void AReadThatFailsSaysSoAndIsTriedAgain()
    {
        Server.Refuse = _ => throw new HttpRequestException("down");
        var cut = Open("types");
        cut.Markup.ShouldContain("The server did not answer");

        Server.Refuse = null;
        Button(cut, "Try again").Click();

        cut.WaitForAssertion(() => Rows(cut).Length.ShouldBe(3));
    }

    [Fact]
    public void ARetireSaysWhatItHidesAndIsSavedAtOnce()
    {
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "typeRetired", ["typeKind"] = "collection", ["type"] = "event", ["effect"] = "hidden", ["entries"] = 3 });
        var cut = Open("types");

        Button(cut, "Retire the type…").Click();
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Its 3 entries are kept"));
        Server.Writes.ShouldBeEmpty();
        Server.Plans.Single()["retired"]!.GetValue<bool>().ShouldBeTrue();
        Button(cut, "Retire the type").Click();

        cut.WaitForAssertion(() => Rows(cut).Length.ShouldBe(2));
        Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/event/retire?kind=collection");
        Toasts.Titles.ShouldContain("Events was retired.");
    }

    [Fact]
    public void ATypeThatIsInUseIsNotRetired()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1222", ["type"] = "quote", ["message"] = "The field event.sections names it." });
        var cut = Open("types?show=block");

        Button(cut, "Retire the type…").Click();

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("The field event.sections names it."));
        cut.Find("#retire").TextContent.ShouldContain("Quote cannot be retired yet");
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

        Button(cut, "Restore Events").Click();
        if (past > 0)
        {
            cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("2 entries in its trash are older"));
            Server.Writes.ShouldBeEmpty();
            Button(cut, "Restore").Click();
        }

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Events was restored."));
        Server.Types[0].Retired.ShouldBeFalse();
    }

    [Fact]
    public void ATypeWithEntriesIsDeletedOnlyAfterItsNameIsTyped()
    {
        Server.Types[0].Retired = true;
        var cut = Open("types?show=retired");

        Button(cut, "Delete for good… Events").Click();
        cut.WaitForElement("#delete-type-name");
        cut.Find("#delete-type").TextContent.ShouldContain("with its 3 entries");
        Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeTrue();
        cut.Find("#delete-type-name").Input("events");
        Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeTrue();
        cut.Find("#delete-type-name").Input("event");
        Button(cut, "Delete for good").Click();

        cut.WaitForAssertion(() => Rows(cut).ShouldHaveSingleItem().ShouldContain("Being deleted"));
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Method, sent.Path).ShouldBe((HttpMethod.Delete, "types/event?kind=collection&version=1&confirm=event"));
        cut.Find("tbody a[href^='jobs/']").TextContent.ShouldStartWith("Open the job");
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
        Button(cut, "Start again event").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("The deletion of event started again."));
        Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/event?kind=collection&version=1&confirm=event");
    }

    [Fact]
    public void AnExportNamesWhatTheFileHoldsAndIsGivenToTheBrowser()
    {
        var cut = Open("types");

        Button(cut, "Export…").Click();
        cut.WaitForAssertion(() => cut.Find("#export").TextContent.ShouldContain("content-types.json"));
        Button(cut, "Download the file").Click();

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
