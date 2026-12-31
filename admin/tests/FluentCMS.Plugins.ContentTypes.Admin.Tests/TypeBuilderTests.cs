using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// One type: a new one made in two steps, the plan before a save, what a refusal and a version that moved leave of the changes,
// the fields retired, restored and deleted, and the types a caller can only look at.
public sealed class TypeBuilderTests : ContentTypesTestContext
{
    private readonly StoredType _event;

    public TypeBuilderTests()
    {
        _event = Server.Add("collection", "event", "Events", entries: 3, FakeTypes.Field("title"), FakeTypes.Field("price", "decimal"), FakeTypes.Field("city"));
    }

    [Fact]
    public void ANewTypeIsMadeWithItsFieldsInOneRequest()
    {
        var cut = Open("types/new");
        Button(cut, "Add the fields").Click();
        cut.Markup.ShouldContain("The type needs a display name.");
        cut.Find("#new-display-name").Input("Case studies");
        cut.Find("#new-name").GetAttribute("value").ShouldBe("case-studies");
        cut.Find("#new-name").Input("case-study");
        Button(cut, "Add the fields").Click();
        cut = Open("types/new?part=fields", cut);

        Button(cut, "Start with Title and Slug").Click();
        AddField(cut, "Integer", "Budget in total");
        Review(cut, "Review and create").TextContent.ShouldContain("3 fields");
        Server.Writes.ShouldBeEmpty();
        Button(cut, "Create the type").Click();

        cut.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("types/case-study"));
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Method, sent.Path, (long)sent.Body!["version"]!).ShouldBe((HttpMethod.Post, "types", 1));
        var type = sent.Body["definitions"]!["collections"]!.AsArray().ShouldHaveSingleItem()!;
        ((string?)type["name"], (string?)type["displayName"]).ShouldBe(("case-study", "Case studies"));
        type["fields"]!.AsArray().Select(field => ((string?)field!["name"], (string?)field["type"], field["id"])).ShouldBe([("title", "text", null), ("slug", "slug", null), ("budgetInTotal", "integer", null)]);
        sent.Body["reuseNames"].ShouldBeNull();
        Toasts.Titles.ShouldContain("Case studies was created.");
    }

    [Fact]
    public void ANameThatWasUsedBeforeIsTakenOnlyAfterItIsConfirmed()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1912", ["type"] = "office", ["message"] = "The name was used." });
        var cut = Open("types/new");
        cut.Find("#new-display-name").Input("Office");
        Button(cut, "Add the fields").Click();
        cut = Open("types/new?part=fields", cut);
        Button(cut, "Start with Title and Slug").Click();

        Review(cut, "Review and create").TextContent.ShouldSatisfyAllConditions(
            text => text.ShouldContain("The name was used before: office"),
            text => text.ShouldContain("the grants of roles, the API keys, the webhook subscriptions"));
        Button(cut, "Create the type").HasAttribute("disabled").ShouldBeTrue();
        cut.Find("#reuse-name").Change(true);
        Button(cut, "Create the type").Click();

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem().Body!["reuseNames"]!.AsArray().Select(name => (string?)name).ShouldBe(["office"]));
    }

    // Nothing is sent before the plan is confirmed, and the page goes on from what the server answers.
    [Fact]
    public void ARenameShowsItsPlanAndIsSavedAfterIt()
    {
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "fieldRenamed", ["typeKind"] = "collection", ["type"] = "event", ["field"] = "town", ["fieldId"] = "f-city", ["formerName"] = "city", ["effect"] = "none" });
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "fieldChanged", ["typeKind"] = "collection", ["type"] = "event", ["field"] = "price", ["fieldId"] = "f-price", ["property"] = "required", ["effect"] = "atNextSave", ["entries"] = 2 });
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town", "town");
        OpenField(cut, "f-price");
        cut.WaitForElement("#field-required").Change(true);
        Button(cut, "Done").Click();
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("2 changes not saved"));

        Review(cut).TextContent.ShouldSatisfyAllConditions(
            text => text.ShouldContain("city becomes town"),
            text => text.ShouldContain("Price is required"),
            text => text.ShouldContain("2 of the 3 entries have no value"));
        Server.Writes.ShouldBeEmpty();
        var plan = Server.Plans.ShouldHaveSingleItem();
        ((string?)plan["name"], (string?)plan["kind"]).ShouldBe(("event", "collection"));
        Button(cut, "Save 2 changes").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Events was saved."));
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Method, sent.Path).ShouldBe((HttpMethod.Patch, "types/event?kind=collection"));
        var fields = sent.Body!["definitions"]!["collections"]![0]!["fields"]!.AsArray();
        fields.Select(field => ((string?)field!["id"], (string?)field["name"])).ShouldBe([("f-title", "title"), ("f-price", "price"), ("f-city", "town")]);
        fields[1]!["required"]!.GetValue<bool>().ShouldBeTrue();
        cut.WaitForAssertion(() => Button(cut, "Review and save").HasAttribute("disabled").ShouldBeTrue());
    }

    [Fact]
    public void AChangeThePlanRefusesCannotBeSavedAndStays()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1233", ["type"] = "event", ["field"] = "city", ["message"] = "The name is taken." });
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");

        Review(cut).TextContent.ShouldSatisfyAllConditions(text => text.ShouldContain("This change cannot be saved yet"), text => text.ShouldContain("The name is taken."));
        (HasButton(cut, "Save 1 change") && !Button(cut, "Save 1 change").HasAttribute("disabled")).ShouldBeFalse();
        Button(cut, "Keep editing").Click();

        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Server.Writes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASaveThatFailsKeepsTheChangesAndSaysWhy(bool answered)
    {
        Server.Refuse = request => request.Method != HttpMethod.Patch ? null : answered ? FakeTypes.Problem(409, "FCMS1229", "Another change is applied.") : throw new HttpRequestException("down");
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Review(cut);

        Button(cut, "Save 1 change").Click();

        cut.WaitForAssertion(() => cut.Find("#plan .fl-alert--danger").TextContent.ShouldContain(answered ? "Another change is applied." : "The server did not answer."));
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Server.Refuse = null;
        Button(cut, "Try again").Click();
        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Events was saved."));
    }

    // The form reads a condition into lines and writes it back as it was; one it has no lines for stays as it is too.
    [Theory]
    [InlineData("""{"field":"title","equals":"x"}""")]
    [InlineData("""{"or":[{"field":"title","in":["a","b"]},{"not":{"field":"title","isEmpty":true}}]}""")]
    [InlineData("""{"and":[{"or":[{"field":"title","equals":"x"},{"field":"price","equals":2.5}]},{"field":"title","isEmpty":true}]}""")]
    public void AConditionStaysAsItIsWhenItsFieldIsChanged(string condition)
    {
        Field("city")["visibleWhen"] = JsonNode.Parse(condition);
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Review(cut);

        Button(cut, "Save 1 change").Click();

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem());
        Field("city")["visibleWhen"]!.ToJsonString().ShouldBe(condition);
    }

    // Another type was saved meanwhile: this one is as it was, so the plan is simply made for the new version.
    [Fact]
    public void AVersionMovedByAnotherTypeIsTakenWithoutAWord()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => { });

        Review(cut).TextContent.ShouldContain("Save 1 change to Events?");
        Button(cut, "Save 1 change").Click();

        cut.WaitForAssertion(() => ((long)Server.Writes.ShouldHaveSingleItem().Body!["version"]!).ShouldBe(2));
    }

    [Theory]
    [InlineData(false, "Town")]
    [InlineData(true, "Place")]
    public void AConflictNamesWhoSavedAndLetsTheUserChoose(bool theirs, string label)
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Rename(cut, "f-title", "Headline");
        Server.ChangeElsewhere(() =>
        {
            Field("city")["display"]!["label"] = "Place";
            Field("price")["display"]!["label"] = "Cost";
        });

        Review(cut).TextContent.ShouldSatisfyAllConditions(text => text.ShouldContain("Tomas Novak changed Events meanwhile"), text => text.ShouldContain("Price has the label Cost"));
        Server.Writes.ShouldBeEmpty();
        if (theirs)
        {
            cut.FindAll("#plan input[type='radio']")[1].Change("theirs");
        }

        Button(cut, "Add my changes to the new version").Click();
        cut.WaitForAssertion(() => HasButton(cut, theirs ? "Save 1 change" : "Save 2 changes").ShouldBeTrue());
        Button(cut, theirs ? "Save 1 change" : "Save 2 changes").Click();

        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Events was saved."));
        _event.Fields.Select(field => (string?)field["display"]!["label"]).ShouldBe(["Headline", "Cost", label]);
    }

    [Fact]
    public void AConflictCanBeEndedByDroppingOnesOwnChanges()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        Review(cut);

        Button(cut, "Discard my changes").Click();

        cut.WaitForAssertion(() => cut.Find("#open-f-city").TextContent.ShouldStartWith("Place"));
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeTrue();
        Server.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void AFieldIsRetiredRestoredAndDeletedForGood()
    {
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "fieldRetired", ["typeKind"] = "collection", ["type"] = "event", ["field"] = "price", ["fieldId"] = "f-price", ["effect"] = "hidden", ["entries"] = 2 });
        Server.Values["f-price"] = 2;
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        cut.FindAll("#menu-f-price .fl-menu__item").First(item => item.TextContent.Contains("Retire")).Click();
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("The values of 2 entries are kept"));
        Button(cut, "Retire the field").Click();
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());

        // The change that was not saved is still there, on the new version.
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Server.Writes.Single().Path.ShouldBe("types/event/fields/f-price/retire?kind=collection");

        cut = Open("types/event?part=retired");
        cut.WaitForAssertion(() => cut.Find("tbody tr").TextContent.ShouldContain("2 of 3 entries"));
        Server.PlannedChanges.Clear();
        Button(cut, "Restore Price").Click();
        cut.WaitForAssertion(() => Toasts.Titles.ShouldContain("Price was restored."));

        Server.ChangeElsewhere(() => Field("price")["retired"] = true);
        cut = Open("types/event?part=retired");
        Button(cut, "Delete for good… Price").Click();
        cut.WaitForAssertion(() => cut.Find("#delete-type").TextContent.ShouldContain("2 entries hold a value."));
        Button(cut, "Delete for good").Click();
        cut.WaitForAssertion(() => cut.Find("tbody tr").TextContent.ShouldContain("Being deleted"));
        Server.Writes.Last().Path.ShouldBe("types/event/fields/f-price?kind=collection&version=4");
    }

    [Fact]
    public void AFieldAnotherOneNeedsIsNotRetired()
    {
        _event.Definition["fields"]!.AsArray().Add(new JsonObject { ["name"] = "slug", ["type"] = "slug", ["id"] = "f-slug", ["source"] = "title", ["settings"] = new JsonObject { ["source"] = "title" }, ["display"] = new JsonObject { ["label"] = "Slug" } });
        var cut = Open("types/event");

        cut.FindAll("#menu-f-title .fl-menu__item").First(item => item.TextContent.Contains("Retire")).Click();

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Title cannot be retired yet"));
        cut.Find("#retire").TextContent.ShouldContain("Slug");
        Server.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void ATypeInCodeAndATypeForAReaderAreOnlyShown()
    {
        Server.Types.Add(new StoredType("collection", new JsonObject { ["name"] = "article", ["displayName"] = "Article", ["fields"] = new JsonArray(FakeTypes.Field("body")) }) { Runtime = false });
        var code = Open("types/article");
        code.Markup.ShouldContain("This type is defined in the host’s code");
        Closed(code);

        Context.Permissions.RemoveWhere(permission => permission != "types.read");
        var reader = Open("types/event");
        reader.Markup.ShouldContain("Changing them needs the permission to manage content types.");
        Closed(reader);
        reader.Find("#open-f-title").Click();
        reader.WaitForAssertion(() => reader.Markup.ShouldContain("You can look at this field and not change it."));

        static void Closed(IRenderedComponent<TypesPage> cut)
        {
            foreach (var action in new[] { "Add a field", "Review and save", "Retire the type…", "Retire the field…", "Restore", "Delete for good…" })
            {
                HasButton(cut, action).ShouldBeFalse(action);
            }
        }
    }

    // The values stand in entries, so what they are stored by does not change.
    [Theory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    public void WhatAnEntryFixesIsShownAndOff(int entries, bool isFixed)
    {
        _event.Entries = entries;

        var cut = Open("types/event?part=settings");

        cut.Find("#type-name").HasAttribute("readonly").ShouldBe(isFixed);
        cut.Markup.Contains("Fixed since the first entry.", StringComparison.Ordinal).ShouldBe(isFixed);
    }

    [Fact]
    public void ATypeThatIsGoneSaysSo() => Open("types/nothing").Markup.ShouldContain("Back to the content types");

    private JsonObject Field(string name) => _event.Fields.Single(field => (string)field["name"]! == name);

    private IRenderedComponent<TypesPage> Open(string path, IRenderedComponent<TypesPage> cut)
    {
        cut.WaitForAssertion(() => Navigation.Uri.ShouldEndWith(path));
        cut.Settle();
        return cut;
    }

    private static void AddField(IRenderedComponent<TypesPage> cut, string type, string label)
    {
        Button(cut, "Add a field").Click();
        cut.WaitForElement("#add-field button.admin-palette__item, #add-field button");
        cut.FindAll("#add-field button").First(button => button.TextContent.Contains(type, StringComparison.Ordinal)).Click();
        cut.WaitForElement("#field-label").Input(label);
        Button(cut, "Add the field").Click();
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }
}
