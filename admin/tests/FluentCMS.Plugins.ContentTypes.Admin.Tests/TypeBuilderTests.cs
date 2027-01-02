using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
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
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut.Markup.ShouldContain("The type needs a display name.");
        Act(cut, () => cut.Find("#new-display-name").Input("Case studies"));
        cut.Find("#new-name").GetAttribute("value").ShouldBe("case-studies");
        Act(cut, () => cut.Find("#new-name").Input("case-study"));
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut = Open("types/new?part=fields", cut);

        Act(cut, () => Button(cut, "Start with Title and Slug").Click());
        AddField(cut, "Integer", "Budget in total");
        Review(cut, "Review and create").TextContent.ShouldContain("3 fields");
        Server.Writes.ShouldBeEmpty();
        Act(cut, () => Button(cut, "Create the type").Click());

        Until(() => Navigation.Uri.EndsWith("types/case-study", StringComparison.Ordinal));
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Method, sent.Path, (long)sent.Body!["version"]!).ShouldBe((HttpMethod.Post, "types", 1));
        var type = sent.Body["definitions"]!["collections"]!.AsArray().ShouldHaveSingleItem()!;
        ((string?)type["name"], (string?)type["displayName"]).ShouldBe(("case-study", "Case studies"));
        type["fields"]!.AsArray().Select(field => ((string?)field!["name"], (string?)field["type"], field["id"])).ShouldBe([("title", "text", null), ("slug", "slug", null), ("budgetInTotal", "integer", null)]);
        sent.Body["reuseNames"].ShouldBeNull();
        var toast = Toasts.Shown.Single(shown => shown.Title == "Case studies was created.");
        (toast.ActionLabel, toast.Duration > TimeSpan.Zero).ShouldBe(("Set which roles may use it", true));
    }

    // What the settings say in the second step is what the first shows, and it goes on with it.
    [Fact]
    public void AStepBackKeepsWhatTheSettingsSayMeanwhile()
    {
        Context.ManagesRoles = false;
        var cut = Open("types/new");
        Act(cut, () => cut.Find("#new-display-name").Input("Offices"));
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut = Open("types/new?part=fields", cut);
        Act(cut, () => Button(cut, "Start with Title and Slug").Click());
        Part(cut, "types/new?part=settings");
        Act(cut, () => cut.Find("#type-display-name").Input("Branches"));
        Act(cut, () => cut.Find("#type-name").Input("branch"));

        Part(cut, "types/new");

        (cut.Find("#new-display-name").GetAttribute("value"), cut.Find("#new-name").GetAttribute("value")).ShouldBe(("Branches", "branch"));
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut = Open("types/new?part=fields", cut);
        Review(cut, "Review and create");
        Act(cut, () => Button(cut, "Create the type").Click());
        Until(() => Navigation.Uri.EndsWith("types/branch", StringComparison.Ordinal));
        ((string?)Server.Writes.Single().Body!["definitions"]!["collections"]![0]!["displayName"]).ShouldBe("Branches");

        // The way to the roles is only offered to who may set them.
        Toasts.Shown[^1].ActionLabel.ShouldBeNull();
    }

    [Theory]
    [InlineData("new")]
    [InlineData("export")]
    public void ANameTheApiAndTheAdminUseIsNotTaken(string name)
    {
        var cut = Open("types/new");
        Act(cut, () => cut.Find("#new-display-name").Input("Anything"));
        Act(cut, () => cut.Find("#new-name").Input(name));

        Act(cut, () => Button(cut, "Add the fields").Click());

        cut.Markup.ShouldContain($"The API and the admin use “{name}” for themselves.");
        Navigation.Uri.ShouldEndWith("types/new");
    }

    // The server took them before, and a rule of the half alone does not stand in the way of another change.
    [Fact]
    public void WhatAFieldHadBeforeDoesNotStopTheChangeOfAnother()
    {
        Field("city")["display"]!["label"] = "";
        Field("city")["pattern"] = "(";
        var cut = Open("types/event");
        Rename(cut, "f-title", "Headline");

        Review(cut).TextContent.ShouldContain("Save 1 change to Events?");
    }

    [Fact]
    public void ANewTypeWithTheNameOfAnotherKindOpensByItsKind()
    {
        Server.Add("component", "office", "Office card");
        var cut = Open("types/new");
        Act(cut, () => cut.Find("#new-display-name").Input("Office"));
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut = Open("types/new?part=fields", cut);
        Act(cut, () => Button(cut, "Start with Title and Slug").Click());
        Review(cut, "Review and create");

        Act(cut, () => Button(cut, "Create the type").Click());

        Until(() => Navigation.Uri.EndsWith("types/office?kind=collection", StringComparison.Ordinal));
    }

    [Fact]
    public void ANameThatWasUsedBeforeIsTakenOnlyAfterItIsConfirmed()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1912", ["type"] = "office", ["message"] = "The name was used." });
        var cut = Open("types/new");
        Act(cut, () => cut.Find("#new-display-name").Input("Office"));
        Act(cut, () => Button(cut, "Add the fields").Click());
        cut = Open("types/new?part=fields", cut);
        Act(cut, () => Button(cut, "Start with Title and Slug").Click());

        Review(cut, "Review and create").TextContent.ShouldSatisfyAllConditions(
            text => text.ShouldContain("The name was used before: office"),
            text => text.ShouldContain("the grants of roles, the API keys, the webhook subscriptions"));
        Button(cut, "Create the type").HasAttribute("disabled").ShouldBeTrue();
        Act(cut, () => cut.Find("#reuse-name").Change(true));
        Act(cut, () => Button(cut, "Create the type").Click());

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
        cut.WaitForElement("#field-required");
        Act(cut, () => cut.Find("#field-required").Change(true));
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("2 changes not saved"));

        Review(cut).TextContent.ShouldSatisfyAllConditions(
            text => text.ShouldContain("city becomes town"),
            text => text.ShouldContain("Price is required"),
            text => text.ShouldContain("2 of the 3 entries have no value"));
        Server.Writes.ShouldBeEmpty();
        var plan = Server.Plans.ShouldHaveSingleItem();
        ((string?)plan["name"], (string?)plan["kind"]).ShouldBe(("event", "collection"));
        Act(cut, () => Button(cut, "Save 2 changes").Click());

        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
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
        Act(cut, () => Button(cut, "Keep editing").Click());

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

        Act(cut, () => Button(cut, "Save 1 change").Click());

        cut.WaitForAssertion(() => cut.Find("#plan .fl-alert--danger").TextContent.ShouldContain(answered ? "Another change is applied." : "The server did not answer."));
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Server.Refuse = null;
        Act(cut, () => Button(cut, "Try again").Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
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

        Act(cut, () => Button(cut, "Save 1 change").Click());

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
        Act(cut, () => Button(cut, "Save 1 change").Click());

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
            TakeTheirs(cut);
        }

        Act(cut, () => Button(cut, "Add my changes to the new version").Click());
        cut.WaitForAssertion(() => HasButton(cut, theirs ? "Save 1 change" : "Save 2 changes").ShouldBeTrue());
        Act(cut, () => Button(cut, theirs ? "Save 1 change" : "Save 2 changes").Click());

        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        _event.Fields.Select(field => (string?)field["display"]!["label"]).ShouldBe(["Headline", "Cost", label]);
    }

    [Fact]
    public void AConflictCanBeEndedByDroppingOnesOwnChanges()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        Review(cut);

        Act(cut, () => Button(cut, "Discard my changes").Click());

        cut.WaitForAssertion(() => cut.Find("#open-f-city").TextContent.ShouldStartWith("Place"));
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeTrue();
        Server.Writes.ShouldBeEmpty();
    }

    // What the user does at once gets the version someone else saved before, so what does not fit is asked then too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARetireAsksWhatStaysOfAFieldSomeoneElseChanged(bool theirs)
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["required"] = true);

        Retire(cut, "f-price");

        AsksWhatStays(cut).ShouldNotContain("Price is retired");
        if (theirs)
        {
            TakeTheirs(cut);
        }

        Act(cut, () => Button(cut, "Add my changes to the new version").Click());
        if (theirs)
        {
            cut.WaitForAssertion(() => cut.Find("#open-f-city").TextContent.ShouldStartWith("City"));
            Field("city")["required"]!.GetValue<bool>().ShouldBeTrue();
        }
        else
        {
            cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("Save 1 change to Events?"));
        }
    }

    // Closing the question changes nothing: the page stays on the version the changes were made on, and a save asks again.
    [Fact]
    public void ADeleteNamesTheChangesToAFieldSomeoneElseRetired()
    {
        Field("price")["retired"] = true;
        var cut = Open("types/event?part=fields");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["retired"] = true);
        Part(cut, "types/event?part=retired");
        Act(cut, () => Button(cut, "Delete for good… Price").Click());
        cut.WaitForAssertion(() => Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeFalse());
        Act(cut, () => Button(cut, "Delete for good").Click());

        AsksWhatStays(cut).ShouldSatisfyAllConditions(text => text.ShouldContain("These fields are retired or gone now: Town."), text => text.ShouldNotContain("Tomas Novak"));
        cut.InvokeAsync(() => cut.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == "plan").Instance.OpenChanged.InvokeAsync(false));
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Someone else changed this type too"));
        Part(cut, "types/event");
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Act(cut, () => Button(cut, "Review and save").Click());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());

        cut.WaitForAssertion(() => cut.FindAll("#open-f-city").ShouldBeEmpty());
        Server.Writes.ShouldHaveSingleItem().Method.ShouldBe(HttpMethod.Delete);
    }

    [Fact]
    public void AStoppedDeletionStartedAgainAsksWhatStaysToo()
    {
        Server.Deletions.Add(new JsonObject { ["typeId"] = "type-event", ["type"] = "event", ["kind"] = "collection", ["fieldId"] = "f-old", ["field"] = "old", ["state"] = "failed" });
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");

        Act(cut, () => Button(cut, "Start again old").Click());

        AsksWhatStays(cut).ShouldContain("City has the label Place");
    }

    // The type is found by its id, and what is not saved goes along to its new address.
    [Fact]
    public void ATypeRenamedMeanwhileKeepsTheChangesAndIsSaved()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => _event.Definition["name"] = "happening");
        Server.Refuse = request => request.Path == "types/plan" && (string?)request.Body!["name"] == "event" ? FakeTypes.Problem(404, "FCMS1904", "There is no such type.") : null;
        Review(cut).TextContent.ShouldContain("event becomes happening");

        Act(cut, () => Button(cut, "Add my changes to the new version").Click());
        Until(() => Navigation.Uri.EndsWith("types/happening", StringComparison.Ordinal));
        cut.Render(parameters => parameters.Add(page => page.Name, "happening"));
        cut.WaitForAssertion(() => HasButton(cut, "Save 1 change").ShouldBeTrue());
        Act(cut, () => Button(cut, "Save 1 change").Click());

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem().Path.ShouldBe("types/happening?kind=collection"));
        ((string?)Field("city")["display"]!["label"]).ShouldBe("Town");
    }

    // A page belongs to a name and a kind: a component may share the name of the collection that holds it.
    [Theory]
    [InlineData("types/event?kind=component")]
    [InlineData("types/event")]
    public void TheWayToATypeOfTheSameNameAsks(string way)
    {
        Server.Add("component", "event", "Event card", 0, FakeTypes.Field("title"));
        var place = FakeTypes.Field("place", "component");
        place["component"] = "event";
        _event.Definition["fields"]!.AsArray().Add(place);
        var cut = Open("types/event?kind=collection");
        Rename(cut, "f-city", "Town");
        Part(cut, "types/event?kind=collection&part=settings");
        LeaveAsked(cut).ShouldBeFalse();
        cut.FindAll("a.fl-link").Select(link => link.GetAttribute("href")).ShouldContain("types/event?kind=component");

        Part(cut, way);
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeTrue());
        Act(cut, () => Button(cut, "Stay").Click());
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeFalse());
        Navigation.Uri.ShouldEndWith("types/event?kind=collection&part=settings");
        Part(cut, "types/event?kind=collection");
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");

        Part(cut, way);
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeTrue());
        Act(cut, () => Button(cut, "Leave").Click());
        Until(() => Navigation.Uri.EndsWith(way, StringComparison.Ordinal));
        // The router renders the page for its new address.
        cut.Render(parameters => parameters.Add(page => page.Name, "event"));
        cut.WaitForAssertion(() => cut.FindAll("#open-f-city").ShouldBeEmpty());
    }

    // Someone adds a type of the same name in another kind, and the next read puts the kind into the addresses of the page.
    [Fact]
    public void AnAddressThatGetsAKindKeepsTheChanges()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Server.Add("component", "event", "Event card"));
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("a").Select(link => link.GetAttribute("href")).ShouldContain("types/event?kind=collection&part=settings"));

        Part(cut, "types/event?kind=collection&part=settings");

        Navigation.Uri.ShouldEndWith("types/event?kind=collection&part=settings");
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeFalse();
        Part(cut, "types/event?kind=collection");
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
    }

    // The toast lies over the open form. That of a new field which took the name goes with the undo, and it is asked before.
    [Fact]
    public void AnUndoAsksBeforeWhatIsTypedIsLost()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Act(cut, () => Button(cut, "Add a field").Click());
        cut.WaitForElement("#add-field button");
        cut.Settle();
        Act(cut, () => cut.FindAll("#add-field button").First(button => button.TextContent.Contains("Integer", StringComparison.Ordinal)).Click());
        cut.WaitForElement("#field-label");
        Act(cut, () => cut.Find("#field-label").Input("Price"));

        cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("What you typed in the open field is lost."));
        cut.Settle();
        Server.Writes.ShouldHaveSingleItem();
        Act(cut, () => cut.FindAll("#retire button").First(button => button.TextContent.Trim() == "Cancel").Click());
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Price");
    }

    // Cancel leaves the form with what was typed in it, and going on says what is lost.
    [Fact]
    public void TheFormStaysOpenWhileARetireAsks()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Act(cut, () => cut.FindAll("#field-drawer button").First(button => button.TextContent.Contains("Retire the field…", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("have not saved is lost with it"));
        cut.Settle();
        Act(cut, () => cut.FindAll("#retire button").First(button => button.TextContent.Trim() == "Cancel").Click());
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Town");

        Act(cut, () => cut.FindAll("#field-drawer button").First(button => button.TextContent.Contains("Retire the field…", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => HasButton(cut, "Retire the field").ShouldBeTrue());
        Act(cut, () => Button(cut, "Retire the field").Click());

        cut.WaitForAssertion(() => cut.FindAll("#open-f-city, #field-label").ShouldBeEmpty());
    }

    [Fact]
    public void WhatIsTypedInAnOpenFormAsksBeforeThePageIsLeft()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));

        cut.InvokeAsync(() => Navigation.NavigateTo("content"));

        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeTrue());
        cut.Find("#types-leave-dialog").TextContent.ShouldContain("those in the open field too");
        Navigation.Uri.ShouldEndWith("types/event?field=city");
    }

    [Theory]
    [InlineData("city", "City")]
    [InlineData("CITY", "City")]
    [InlineData("town", null)]
    [InlineData("", null)]
    public void AnAddressWithAFieldOpensItsForm(string field, string? label)
    {
        var cut = Open($"types/event?field={field}");

        cut.Find("#open-f-title").ShouldNotBeNull();
        cut.FindAll("#field-label").Select(input => input.GetAttribute("value")).ShouldBe(label is null ? [] : [label]);
        AsksFirst(cut).ShouldBeFalse();
        if (label is not null)
        {
            Act(cut, () => cut.FindAll("#field-drawer button").First(button => button.TextContent.Trim() == "Cancel").Click());
            cut.Settle();
            cut.FindAll("#field-label").ShouldBeEmpty();
            History.ShouldBe(["", "types/event"]);
        }
    }

    // The way to a field of a type that is only shown is the same.
    [Fact]
    public void AnAddressWithAFieldShowsOneThatCannotBeChanged()
    {
        Server.Types.Add(new StoredType("collection", new JsonObject { ["name"] = "article", ["displayName"] = "Article", ["fields"] = new JsonArray(FakeTypes.Field("body")) }) { Runtime = false });
        var cut = Open("types/article?field=body");
        cut.Find("#field-view").TextContent.ShouldContain("You can look at this field and not change it.");

        Act(cut, () => cut.Find("#field-view footer button, #field-view .fl-drawer__footer button").Click());
        cut.Settle();

        cut.Markup.ShouldNotContain("You can look at this field and not change it.");
        History.ShouldBe(["", "types/article"]);
    }

    // A type that refers to itself names its own field, whose form opens on the page that is there.
    [Fact]
    public void TheLinkToAUseLeadsToTheFormOfTheField()
    {
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("next", "relation"));
        _event.UsedBy.Add(new JsonObject { ["type"] = "event", ["kind"] = "collection", ["origin"] = "runtime", ["field"] = "next", ["fieldId"] = "f-next", ["retired"] = false });
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Part(cut, "types/event?part=settings");
        cut.FindAll(".fl-description-list a").Select(link => link.GetAttribute("href")).ShouldBe(["types/event?field=next"]);

        Part(cut, "types/event?field=next");
        LeaveAsked(cut).ShouldBeFalse();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Next");

        Go(cut, -1);
        cut.FindAll("#field-label").ShouldBeEmpty();
        Navigation.Uri.ShouldEndWith("types/event?part=settings");
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeFalse();
    }

    // An open form has an entry, which Back closes it by. Closing it goes back over that entry, so that the next Back leaves.
    [Fact]
    public void BackClosesTheFormAndClosingItLeavesNothingInTheHistory()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        History.ShouldBe(["", "types/event", "types/event?field=city"]);
        Go(cut, -1);
        cut.FindAll("#field-label").ShouldBeEmpty();
        Go(cut, 1);
        cut.Find("#field-label").GetAttribute("value").ShouldBe("City");

        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        cut.Settle();
        Left.ShouldBe(["", "types/event"]);

        Rename(cut, "f-price", "Cost", "cost");
        cut.Settle();
        Left.ShouldBe(["", "types/event"]);
        OpenField(cut, "f-price");
        History.ShouldBe(["", "types/event", "types/event?field=price"]);
        Go(cut, -1);
        cut.FindAll("#field-label").ShouldBeEmpty();
        cut.Find("#open-f-price").TextContent.ShouldStartWith("Cost");
        LeaveAsked(cut).ShouldBeFalse();

        Go(cut, -1);
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeTrue());
    }

    // The browser goes back a moment after it is asked to. A field opened by then keeps its form, and gets its entry after.
    [Fact]
    public void AFormOpenedWhileAnotherIsLeftStaysOpenAndHasItsEntry()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        var returns = new TaskCompletionSource();
        ((FakeNavigation)Navigation).Returns = returns.Task;
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        OpenField(cut, "f-price");
        Navigation.Uri.ShouldEndWith("types/event?field=city");

        cut.InvokeAsync(returns.SetResult);
        Until(() => Navigation.Uri.EndsWith("types/event?field=price", StringComparison.Ordinal));
        cut.Settle();

        cut.Find("#field-label").GetAttribute("value").ShouldBe("Price");
        Left.ShouldBe(["", "types/event", "types/event?field=price"]);
        Go(cut, -1);
        cut.FindAll("#field-label").ShouldBeEmpty();
        Left.ShouldBe(["", "types/event"]);
    }

    // Forward leads to the form of a field that was open, which shows over nothing else.
    [Theory]
    [InlineData("plan", "Review and save")]
    [InlineData("discard", "Discard")]
    [InlineData("add-field", "Add a field")]
    [InlineData("move-field", "Move to…")]
    [InlineData("rename-part", "Rename the group…")]
    [InlineData("export", "Export…")]
    public void ForwardToAFormClosesTheDialogThatIsOpen(string id, string button)
    {
        Field("title")["display"]!["group"] = "Main";
        var cut = Open("types/event");
        Rename(cut, "f-price", "Cost");
        OpenField(cut, "f-city");
        Go(cut, -1);
        Act(cut, () => Button(cut, button).Click());
        cut.WaitForAssertion(() => Dialog(cut, id).Open.ShouldBeTrue());
        cut.Settle();

        Go(cut, 1);

        cut.WaitForAssertion(() => cut.Find("#field-label").GetAttribute("value").ShouldBe("City"));
        cut.WaitForAssertion(() => Dialog(cut, id).Open.ShouldBeFalse());
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeFalse();
    }

    [Fact]
    public void ForwardOpensNoFormOverASaveOnItsWay()
    {
        var cut = Open("types/event");
        Rename(cut, "f-price", "Cost");
        OpenField(cut, "f-city");
        Go(cut, -1);
        Review(cut);
        Server.Holds = new TaskCompletionSource();
        Act(cut, () => Button(cut, "Save 1 change").Click());

        Go(cut, 1);

        cut.FindAll("#field-label").ShouldBeEmpty();
        Dialog(cut, "plan").Open.ShouldBeTrue();
        Left.ShouldBe(["", "types/event"]);
        Server.Holds.SetResult();
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        cut.Settle();
        cut.FindAll("#field-label").ShouldBeEmpty();

        Go(cut, 1);
        cut.Find("#field-label").GetAttribute("value").ShouldBe("City");
    }

    [Theory]
    [InlineData("retire", "types/event", "Retire the type")]
    [InlineData("delete-type", "types/event?part=retired", "Delete for good")]
    public void ForwardOpensNoFormOverARetireOrADeleteOnItsWay(string id, string path, string confirm)
    {
        Field("price")["retired"] = true;
        var cut = Open(path);
        Part(cut, path + (path.Contains('?') ? "&" : "?") + "field=city");
        cut.Find("#field-label").ShouldNotBeNull();
        Go(cut, -1);
        Act(cut, () => Button(cut, $"{confirm}…{(id == "retire" ? "" : " Price")}").Click());
        cut.WaitForAssertion(() => cut.FindAll($"#{id} button").ShouldContain(button => button.TextContent.Trim() == confirm && !button.HasAttribute("disabled")));
        cut.Settle();
        Server.Holds = new TaskCompletionSource();
        Act(cut, () => cut.FindAll($"#{id} button").First(button => button.TextContent.Trim() == confirm).Click());

        Go(cut, 1);

        cut.FindAll("#field-label").ShouldBeEmpty();
        Dialog(cut, id).Open.ShouldBeTrue();
        Navigation.Uri.ShouldEndWith(path);
        Server.Holds.SetResult();
        cut.WaitForAssertion(() => Dialog(cut, id).Open.ShouldBeFalse());
        cut.Settle();
        cut.FindAll("#field-label").ShouldBeEmpty();
    }

    // A restore that counts has no question yet. One that opened then would lie over the form.
    [Fact]
    public void ForwardOpensNoFormOverARestoreThatCounts()
    {
        Field("price")["retired"] = true;
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "fieldRestored", ["typeKind"] = "collection", ["type"] = "event", ["field"] = "price", ["effect"] = "shown", ["entries"] = 3, ["trashedPastRetention"] = 2 });
        var cut = Open("types/event?part=retired");
        Part(cut, "types/event?part=retired&field=city");
        cut.Find("#field-label").ShouldNotBeNull();
        Go(cut, -1);
        Server.HoldsPlan = new TaskCompletionSource();
        Act(cut, () => Button(cut, "Restore Price").Click());

        Go(cut, 1);

        cut.FindAll("#field-label").ShouldBeEmpty();
        Navigation.Uri.ShouldEndWith("types/event?part=retired");
        Server.HoldsPlan.SetResult();
        cut.WaitForAssertion(() => Dialog(cut, "retire").Open.ShouldBeTrue());
        cut.Settle();
        cut.FindAll("#field-label").ShouldBeEmpty();
    }

    // A click opens a form meanwhile, which Back closes as at any other time.
    [Fact]
    public void BackClosesAFormOpenedWhileARestoreCounts()
    {
        Field("price")["retired"] = true;
        var cut = Open("types/event?part=retired");
        Server.HoldsPlan = new TaskCompletionSource();
        Act(cut, () => Button(cut, "Restore Price").Click());
        Part(cut, "types/event");
        OpenField(cut, "f-city");
        cut.Settle();
        cut.Find("#field-label").ShouldNotBeNull();
        Left.Last().ShouldBe("types/event?field=city");

        Go(cut, -1);

        cut.FindAll("#field-label").ShouldBeEmpty();
        Left.Last().ShouldBe("types/event");
        Server.HoldsPlan.SetResult();
        Until(() => Toasts.Titles.ToList().Contains("Price was restored."));
        cut.Settle();
        cut.FindAll("#field-label").ShouldBeEmpty();
    }

    // The browser tells of the entry before one that the page was loaded at, as by a reload.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosingTheFormOfAnEntryWithoutAStateGoesBackOnlyWhenThePageIsBeforeIt(bool after)
    {
        var module = JSInterop.SetupModule(TypesInterop.ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<bool>("isAfter", call => (string?)call.Arguments[0] == "http://localhost/types/event").SetResult(after);
        Navigation.NavigateTo(after ? "types/event" : "content");
        var cut = Open("types/event?field=city");

        Act(cut, () => cut.FindAll("#field-drawer button").First(button => button.TextContent.Trim() == "Cancel").Click());

        Until(() => Navigation.Uri.EndsWith("types/event", StringComparison.Ordinal));
        cut.Settle();
        cut.FindAll("#field-label").ShouldBeEmpty();
        Left.ShouldBe(after ? ["", "types/event"] : ["", "content", "types/event"]);
        OpenField(cut, "f-price");
        Left.Last().ShouldBe("types/event?field=price");
    }

    // The plan may come after the question was closed.
    [Fact]
    public void ARetireClosedWhileItCountsStaysClosed()
    {
        var cut = Open("types/event");
        var plan = new TaskCompletionSource();
        Server.HoldsPlan = plan;
        AskToRetire(cut, "f-city");
        cut.WaitForAssertion(() => Dialog(cut, "retire").Open.ShouldBeTrue());
        Act(cut, () => cut.FindAll("#retire button").First(button => button.TextContent.Trim() == "Cancel").Click());
        Dialog(cut, "retire").Open.ShouldBeFalse();

        plan.SetResult();

        Until(() => Server.Plans.Any());
        cut.Settle();
        Dialog(cut, "retire").Open.ShouldBeFalse();
        Retire(cut, "f-city");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-city").ShouldBeEmpty());
    }

    // The count of a closed question ends after the next one is asked, and says nothing there.
    [Fact]
    public void AnotherFieldIsRetiredWhileTheCountOfAClosedQuestionGoesOn()
    {
        var cut = Open("types/event");
        var (first, second) = (new TaskCompletionSource(), new TaskCompletionSource());
        Server.HoldsPlan = first;
        AskToRetire(cut, "f-city");
        cut.WaitForAssertion(() => Dialog(cut, "retire").Open.ShouldBeTrue());
        Act(cut, () => cut.FindAll("#retire button").First(button => button.TextContent.Trim() == "Cancel").Click());
        Server.HoldsPlan = second;

        AskToRetire(cut, "f-price");

        cut.WaitForAssertion(() => Dialog(cut, "retire").Open.ShouldBeTrue());
        Dialog(cut, "retire").Title.ShouldBe("Retire the field Price?");
        first.SetResult();
        Until(() => Server.Plans.Count() == 1);
        cut.Settle();
        cut.Find("#retire").TextContent.ShouldContain("Counting the entries");
        second.SetResult();
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldNotContain("Counting the entries"));
        Act(cut, () => Button(cut, "Retire the field").Click());
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        cut.Find("#open-f-city").ShouldNotBeNull();
    }

    // The page moves the focus after a retire, and the next one can be on its way before that is done.
    [Fact]
    public void ARetireOnItsWayStaysBusyWhenTheLastOneIsDone()
    {
        var module = JSInterop.SetupModule(TypesInterop.ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        var focus = module.Setup<bool>("focus", _ => true);
        var cut = Open("types/event");
        Retire(cut, "f-city");
        Until(() => focus.Invocations.Count == 1);
        Server.Holds = new TaskCompletionSource();
        Retire(cut, "f-price");
        cut.Settle();
        IsSent().ShouldBeTrue();

        focus.SetResult(true);
        cut.Settle();

        IsSent().ShouldBeTrue();
        cut.InvokeAsync(() => Dialog(cut, "retire").OpenChanged.InvokeAsync(false));
        cut.Settle();
        Dialog(cut, "retire").Open.ShouldBeTrue();
        Server.Holds.SetResult();
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        cut.WaitForAssertion(() => Dialog(cut, "retire").Open.ShouldBeFalse());

        bool IsSent() => cut.FindAll("#retire button").First(button => button.TextContent.Trim() == "Cancel").HasAttribute("disabled");
    }

    // As Escape does, Back leaves a form with something typed in it open. The next one leaves the page, which is asked before.
    [Fact]
    public void BackLosesNothingThatIsTyped()
    {
        var cut = Open("content");
        cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));

        Go(cut, -1);
        Navigation.Uri.ShouldEndWith("types/event");
        LeaveAsked(cut).ShouldBeFalse();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Town");

        Go(cut, -1);
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeTrue());
        Act(cut, () => Button(cut, "Stay").Click());
        cut.WaitForAssertion(() => LeaveAsked(cut).ShouldBeFalse());
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Navigation.Uri.ShouldEndWith("types/event");
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
    }

    // The form from an address goes on over another version as one from a click does, and its address goes with the rename.
    [Fact]
    public void AFormFromAnAddressAsksWhatStaysOfAFieldSomeoneElseChanged()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Part(cut, "types/event?field=city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Server.ChangeElsewhere(() => Field("city")["display"]!["help"] = "Theirs");

        cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());
        Until(() => Toasts.Titles.ToList().Contains("Price was restored."));
        cut.Settle();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Town");
        Navigation.Uri.ShouldEndWith("types/event?field=city");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Act(cut, () => Button(cut, "Review and save").Click());

        AsksWhatStays(cut).ShouldContain("City");
    }

    [Fact]
    public void ALabelThatIsClearedIsAskedFor()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input(""));
        cut.Find("#field-label").GetAttribute("value").ShouldBeNullOrEmpty();

        Act(cut, () => Button(cut, "Done").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("The field needs a label."));
    }

    // What the half does not know, of the type and of a field of a plugin, goes back as it came.
    [Fact]
    public void WhatTheHalfDoesNotKnowIsSentUnchanged()
    {
        const string Rating = """{"name":"stars","type":"acme.rating","id":"f-stars","accept":["b/*","a"],"options":["x"],"scale":{"most":5,"half":true},"display":{"label":"Stars","acme":{"icon":"star"}}}""";
        _event.Definition["acme"] = JsonNode.Parse("""{"level":2}""");
        _event.Definition["fields"]!.AsArray().Add(JsonNode.Parse(Rating));
        var cut = Open("types/event");
        OpenField(cut, "f-stars");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeTrue();
        Rename(cut, "f-city", "Town");
        Review(cut);

        Act(cut, () => Button(cut, "Save 1 change").Click());

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem());
        var sent = Server.Writes.Single().Body!["definitions"]!["collections"]![0]!;
        sent["acme"]!.ToJsonString().ShouldBe("""{"level":2}""");
        sent["fields"]![3]!.ToJsonString().ShouldBe(Rating);
    }

    // By its state, a deletion waits, runs or has stopped, and the page says one of them.
    [Theory]
    [InlineData("waiting", "This type waits for its deletion", "This type is being deleted")]
    [InlineData("running", "3 entries are left", "waits for its deletion")]
    [InlineData("failed", "A deletion stopped", "the job goes on")]
    public void ADeletedTypeSaysHowFarItIs(string state, string said, string unsaid)
    {
        (_event.Retired, _event.Purging) = (true, true);
        Server.Deletions.Add(new JsonObject { ["typeId"] = "type-event", ["type"] = "event", ["kind"] = "collection", ["state"] = state });

        Open("types/event").Markup.ShouldSatisfyAllConditions(text => text.ShouldContain(said), text => text.ShouldNotContain(unsaid));
    }

    [Fact]
    public void AFieldIsRetiredRestoredAndDeletedForGood()
    {
        Server.PlannedChanges.Add(new JsonObject { ["kind"] = "fieldRetired", ["typeKind"] = "collection", ["type"] = "event", ["field"] = "price", ["fieldId"] = "f-price", ["effect"] = "hidden", ["entries"] = 2 });
        Server.Values["f-price"] = 2;
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Act(cut, () => cut.FindAll("#menu-f-price .fl-menu__item").First(item => item.TextContent.Contains("Retire")).Click());
        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("The values of 2 entries are kept"));
        Act(cut, () => Button(cut, "Retire the field").Click());
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());

        // The change that was not saved is still there, on the new version.
        cut.Find("#open-f-city").TextContent.ShouldStartWith("Town");
        Server.Writes.Single().Path.ShouldBe("types/event/fields/f-price/retire?kind=collection");

        cut = Open("types/event?part=retired");
        cut.WaitForAssertion(() => cut.Find("tbody tr").TextContent.ShouldContain("2 of 3 entries"));
        Server.PlannedChanges.Clear();
        Act(cut, () => Button(cut, "Restore Price").Click());
        Until(() => Toasts.Titles.ToList().Contains("Price was restored."));

        Server.ChangeElsewhere(() => Field("price")["retired"] = true);
        cut = Open("types/event?part=retired");
        Act(cut, () => Button(cut, "Delete for good… Price").Click());
        cut.WaitForAssertion(() => cut.Find("#delete-type").TextContent.ShouldContain("2 entries hold a value."));
        Act(cut, () => Button(cut, "Delete for good").Click());
        cut.WaitForAssertion(() => cut.Find("tbody tr").TextContent.ShouldContain("Waiting for deletion"));
        Server.Writes.Last().Path.ShouldBe("types/event/fields/f-price?kind=collection&version=4");
    }

    [Fact]
    public void AFieldAnotherOneNeedsIsNotRetired()
    {
        _event.Definition["fields"]!.AsArray().Add(new JsonObject { ["name"] = "slug", ["type"] = "slug", ["id"] = "f-slug", ["source"] = "title", ["settings"] = new JsonObject { ["source"] = "title" }, ["display"] = new JsonObject { ["label"] = "Slug" } });
        var cut = Open("types/event");

        Act(cut, () => cut.FindAll("#menu-f-title .fl-menu__item").First(item => item.TextContent.Contains("Retire")).Click());

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("Title cannot be retired yet"));
        cut.Find("#retire").TextContent.ShouldContain("Slug is made from it");
        Server.Writes.ShouldBeEmpty();
        Act(cut, () => cut.Find("#retire li button").Click());
        cut.WaitForElement("#field-label").GetAttribute("value").ShouldBe("Slug");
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
        Act(reader, () => reader.Find("#open-f-title").Click());
        reader.WaitForAssertion(() => reader.Markup.ShouldContain("You can look at this field and not change it."));

        static void Closed(IRenderedComponent<TypesPage> cut)
        {
            foreach (var action in new[] { "Add a field", "Review and save", "Retire the type…", "Retire the field…", "Restore", "Delete for good…" })
            {
                HasButton(cut, action).ShouldBeFalse(action);
            }
        }
    }

    // The fake server answers the address of the export and of the deletions as the plugin does, and not with a type.
    [Theory]
    [InlineData("export")]
    [InlineData("deletions")]
    public void ATypeInCodeWithTheNameOfAnEndpointOpensLikeAnyOther(string name)
    {
        Server.Types.Add(new StoredType("collection", new JsonObject { ["name"] = name, ["fields"] = new JsonArray(FakeTypes.Field("body")) }) { Runtime = false });
        Open("types").FindAll(".fl-table__title a").Select(link => link.GetAttribute("href")).ShouldContain($"types/{name}");

        var cut = Open($"types/{name}?field=body");

        cut.Find("h1").TextContent.ShouldBe(name, StringCompareShould.IgnoreCase);
        cut.Markup.ShouldContain("This type is defined in the host’s code");
        cut.Find("#field-view").TextContent.ShouldContain("You can look at this field and not change it.");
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

    // The job goes on by itself, so the page names the fields until it is read again.
    [Fact]
    public void AnIndexThatIsStillBuiltIsNamed()
    {
        _event.Building.Add("f-city");
        var cut = Open("types/event");
        cut.Markup.ShouldContain("Filters and sorting on City give the same entries");
        _event.Building.Clear();

        Act(cut, () => Button(cut, "Look again").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldNotContain("An index is being built"));
    }

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    public void AnIndexMoreThanATypeMayHaveCannotBeTurnedOn(int others, bool full)
    {
        // One of them is retired, and keeps its index.
        for (var i = 0; i < others; i++)
        {
            var field = FakeTypes.Field($"other{i}");
            field[i % 2 == 0 ? "unique" : "indexed"] = true;
            if (i == 0)
            {
                field["retired"] = true;
            }

            _event.Definition["fields"]!.AsArray().Add(field);
        }

        var cut = Open("types/event");
        OpenField(cut, "f-city");

        foreach (var input in (string[])["#field-unique", "#field-indexed"])
        {
            cut.Find(input).HasAttribute("disabled").ShouldBe(full, input);
        }
    }

    [Fact]
    public void ARefusalNamesItsCode()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1233", ["type"] = "event", ["field"] = "city", ["message"] = "The name is taken." });
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");

        Review(cut).QuerySelector("code")!.TextContent.ShouldBe("FCMS1233");
    }

    [Fact]
    public void AConflictOfASettingIsPutInTheWordsOfItsInput()
    {
        var cut = Open("types/event?part=settings");
        Act(cut, () => cut.Find("#type-title-field").Change("city"));
        Act(cut, () => cut.Find("#type-versions").Change("7"));
        cut.Settle();
        Server.ChangeElsewhere(() => (_event.Definition["titleField"], _event.Definition["maxVersions"]) = ("title", 5));

        Review(cut);

        cut.FindAll("#plan .fl-radio-group__description").Select(choice => choice.TextContent.Trim()).ShouldSatisfyAllConditions(
            choices => choices.ShouldContain(text => text.EndsWith("City", StringComparison.Ordinal)),
            choices => choices.ShouldContain(text => text.EndsWith("Title", StringComparison.Ordinal)),
            choices => choices.ShouldContain(text => text.EndsWith('7')));
    }

    // The retire is over with the deletion, and the toast that offers to undo it too.
    [Fact]
    public void AnUndoGoesWithTheDeletionOfWhatItWouldRestore()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        var undo = Toasts.Shown.FindIndex(toast => toast.ActionLabel == "Undo") + 1;
        Part(cut, "types/event?part=retired");

        Act(cut, () => Button(cut, "Delete for good… Price").Click());
        cut.WaitForAssertion(() => Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeFalse());
        Act(cut, () => Button(cut, "Delete for good").Click());

        cut.WaitForAssertion(() => Toasts.Dismissed.ShouldContain(undo));
    }

    [Fact]
    public void ARestoreOfWhatIsBeingDeletedIsNotTriedAgain()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Server.Refuse = request => request.Path == "types/plan" ? FakeTypes.Problem(409, "FCMS1231", "It is being deleted.") : null;

        cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());

        cut.WaitForAssertion(() => cut.Find("#retire").TextContent.ShouldContain("It is being deleted."));
        cut.Settle();
        cut.FindAll("#retire footer button, #retire .fl-dialog__footer button").Select(button => button.TextContent.Trim()).Distinct().ShouldBe(["Close"]);
    }

    // The version of the server goes under the open form, and what is typed stays unless its field is another one now.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnOpenFormGoesOnOverAnotherVersion(bool changedToo)
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Server.ChangeElsewhere(() => Field(changedToo ? "city" : "title")["display"]!["help"] = "Theirs");

        cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());
        Until(() => Toasts.Titles.ToList().Contains("Price was restored."));
        cut.Settle();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Town");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());

        if (changedToo)
        {
            Act(cut, () => Button(cut, "Review and save").Click());
            AsksWhatStays(cut).ShouldContain("City");
            Act(cut, () => Button(cut, "Add my changes to the new version").Click());
            cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("Save 1 change to Events?"));
        }
        else
        {
            Review(cut).TextContent.ShouldContain("Save 1 change to Events?");
        }

        Act(cut, () => Button(cut, "Save 1 change").Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        ((string?)Field("city")["display"]!["label"]).ShouldBe("Town");
        ((string?)Field("title")["display"]!["help"]).ShouldBe(changedToo ? null : "Theirs");
    }

    [Fact]
    public void WhatIsTypedAndTakenBackLeavesNothingToAsk()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Someone else changed this type too"));

        Act(cut, () => cut.Find("#field-label").Input("City"));

        cut.WaitForAssertion(() => cut.Markup.ShouldNotContain("Someone else changed this type too"));
        cut.WaitForAssertion(() => cut.Find("#field-label").GetAttribute("value").ShouldBe("Place"));
    }

    // Both sides chose the same or theirs, so there is nothing left to save.
    [Fact]
    public void TakingAllOfTheirsEndsTheQuestion()
    {
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        Review(cut);
        TakeTheirs(cut);
        var plans = Server.Plans.Count();

        Act(cut, () => Button(cut, "Add my changes to the new version").Click());

        cut.WaitForAssertion(() => cut.Find("#open-f-city").TextContent.ShouldStartWith("Place"));
        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());
        Button(cut, "Review and save").HasAttribute("disabled").ShouldBeTrue();
        Server.Plans.Count().ShouldBe(plans);
    }

    // The control that was pressed goes with its row, so another one takes the focus.
    [Fact]
    public void TheFocusGoesOnAfterARowIsRemoved()
    {
        Field("city")["visibleWhen"] = JsonNode.Parse("""{"and":[{"field":"title","equals":"x"},{"field":"price","isEmpty":true}]}""");
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        cut.WaitForElement("#field-visible-1");

        Act(cut, () => Button(cut, "Remove condition 2").Click());
        cut.WaitForAssertion(() => Focused().ShouldBe("field-visible"));
        Act(cut, () => Button(cut, "Remove condition 1").Click());

        // The button that adds a condition is in its place now.
        cut.WaitForAssertion(() => cut.Find("#field-visible").TextContent.ShouldContain("Set a condition"));
        Focused().ShouldBe("field-visible");
    }

    // Escape does not leave the input first, so what is typed counts with its first letter, and no more once it is taken back.
    [Theory]
    [InlineData("#field-help", "Where it is")]
    [InlineData("#field-pattern", "[a-z]+")]
    [InlineData("#field-max-length", "5")]
    [InlineData("#field-default", "Oslo")]
    [InlineData("#field-placeholder", "A city")]
    [InlineData("#field-visible input[type='text'], .admin-condition input", "x")]
    public void WhatIsTypedKeepsTheFormOpen(string input, string text)
    {
        Field("city")["visibleWhen"] = JsonNode.Parse("""{"field":"title","equals":"y"}""");
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-help").Click());
        AsksFirst(cut).ShouldBeFalse();
        var before = cut.Find(input).GetAttribute("value") ?? "";

        Act(cut, () => cut.Find(input).Input(text));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find(input).FocusOut());
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find(input).Input(before));
        AsksFirst(cut).ShouldBeFalse();
    }

    // What came in another order is the same field, though its JSON is not the same text.
    [Fact]
    public void ATextThatIsClearedAndTypedAgainIsNoChange()
    {
        Field("city")["display"] = new JsonObject { ["help"] = "Where", ["label"] = "City" };
        var cut = Open("types/event");
        OpenField(cut, "f-city");

        Act(cut, () => cut.Find("#field-help").Input(""));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find("#field-help").Input("Where"));
        AsksFirst(cut).ShouldBeFalse();
    }

    [Fact]
    public void AnOptionThatIsAddedAndRemovedIsNoChange()
    {
        _event.Definition["fields"]!.AsArray().Add(new JsonObject { ["name"] = "region", ["type"] = "select", ["id"] = "f-region", ["options"] = new JsonArray("Asia"), ["display"] = new JsonObject { ["label"] = "Region" } });
        var cut = Open("types/event");
        OpenField(cut, "f-region");

        Act(cut, () => Button(cut, "Add an option").Click());
        AsksFirst(cut).ShouldBeFalse();
        Act(cut, () => cut.FindAll("#field-options-list input")[1].Input("Europe"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => Button(cut, "Remove Europe").Click());
        AsksFirst(cut).ShouldBeFalse();
    }

    // A line of a condition counts from its field on, since Done asks for the rest of it and a Cancel loses it.
    [Fact]
    public void ALineOfAConditionThatIsNotCompleteKeepsTheFormOpen()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");

        Act(cut, () => cut.Find("#field-visible").Click());
        AsksFirst(cut).ShouldBeFalse();

        // A browser sends both for one choice, with nothing between them.
        cut.InvokeAsync(() =>
        {
            Act(cut, () => cut.Find("select#field-visible").Input("title"));
            Act(cut, () => cut.Find("select#field-visible").Change("title"));
        });
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find(".admin-condition input").Input("x"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => Button(cut, "Remove condition 1").Click());
        AsksFirst(cut).ShouldBeFalse();
    }

    [Theory]
    [InlineData("tab")]
    [InlineData("group")]
    public void APartWithoutANameIsNoChange(string part)
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");

        Act(cut, () => cut.Find($"#field-{part}").Change("new"));
        AsksFirst(cut).ShouldBeFalse();
        Act(cut, () => cut.Find($"#field-new-{part}").Input("More"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find($"#field-new-{part}").Input(""));
        AsksFirst(cut).ShouldBeFalse();
        Act(cut, () => cut.Find($"#field-{part}").Change("none"));
        AsksFirst(cut).ShouldBeFalse();
    }

    // What a Cancel dropped is nothing the next form has.
    [Fact]
    public void AFormOpenedAgainAfterACancelIsClean()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-help").Input("Where it is"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => Button(cut, "Cancel").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());

        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-help").Click());

        AsksFirst(cut).ShouldBeFalse();
        cut.Find("#field-help").GetAttribute("value").ShouldBeNullOrEmpty();
    }

    // The form goes with the right to change the type, and holds nothing up any more: a version that waited for it, or that
    // comes after it, is taken.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFormThatWentWithTheRightHoldsNothingUp(bool waited)
    {
        _event.Building.Add("f-title");
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        if (waited)
        {
            cut.InvokeAsync(() => Toasts.Shown[^1].OnAction.InvokeAsync());
            cut.WaitForAssertion(() => cut.Markup.ShouldContain("Someone else changed this type too"));
        }

        cut.InvokeAsync(() => Allow(false));
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        if (!waited)
        {
            Act(cut, () => Button(cut, "Look again").Click());
        }

        cut.WaitForAssertion(() => cut.Find("#open-f-city").TextContent.ShouldStartWith("Place"));
        cut.InvokeAsync(() => Allow(true));
        cut.WaitForAssertion(() => HasButton(cut, "Review and save").ShouldBeTrue());
        cut.Markup.ShouldNotContain("Someone else changed this type too");
        cut.FindAll("#field-label").ShouldBeEmpty();
        LeaveAsked(cut).ShouldBeFalse();
    }

    // The earlier changes go and do not come back with Done, and what is typed stays. A rename made here is one of the name the
    // field has now, so what names the field follows it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EarlierChangesThatAreLetGoDoNotComeBackWithTheOpenForm(bool changedToo)
    {
        _event.Definition["titleField"] = "city";
        Field("title")["visibleWhen"] = JsonNode.Parse("""{"field":"city","equals":"Oslo"}""");
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Rename(cut, "f-city", "Town", "town");
        Rename(cut, "f-title", "Headline");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-help").Input("Where it is"));
        cut.Settle();
        Act(cut, () => cut.Find("#field-name").Input("place"));
        Server.ChangeElsewhere(() => Field("title")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        if (changedToo)
        {
            // A third version changes the field of the form as well, so the page stays on the version the form was opened on.
            Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
            Act(cut, () => Button(cut, "Add my changes to the new version").Click());
            cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("Place"));
        }

        Act(cut, () => Button(cut, "Discard my changes").Click());

        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());
        cut.Settle();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("City");
        cut.Find("#field-name").GetAttribute("value").ShouldBe("place");
        cut.Find("#field-help").GetAttribute("value").ShouldBe("Where it is");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        if (changedToo)
        {
            Act(cut, () => Button(cut, "Review and save").Click());
            cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("changed Events meanwhile"));
            Act(cut, () => Button(cut, "Add my changes to the new version").Click());
            cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldSatisfyAllConditions(text => text.ShouldContain("to Events?"), text => text.ShouldNotContain("Counting the entries")));
        }
        else
        {
            Review(cut);
        }

        cut.Settle();
        Act(cut, () => cut.FindAll("#plan button").First(button => button.TextContent.Trim().StartsWith("Save ", StringComparison.Ordinal)).Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        var saved = Field("place");
        ((string?)saved["display"]!["label"], (string?)saved["display"]!["help"]).ShouldBe(("City", "Where it is"));
        ((string?)_event.Definition["titleField"], (string?)Field("title")["visibleWhen"]!["field"], (string?)Field("title")["display"]!["label"]).ShouldBe(("place", "place", "Theirs"));
    }

    // A new field is one of the changes that go, unless something is typed in its form.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewFieldThatIsLetGoIsKeptOnlyWithWhatIsTyped(bool typed)
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Rename(cut, "f-title", "Headline");
        AddField(cut, "Integer", "Seats");
        cut.Settle();
        OpenField(cut, cut.FindAll("[id^='open-new-']").ShouldHaveSingleItem().Id!["open-".Length..]);
        if (typed)
        {
            Act(cut, () => cut.Find("#field-help").Input("How many"));
        }

        Server.ChangeElsewhere(() => Field("title")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());

        cut.WaitForAssertion(() => cut.Find("#open-f-title").TextContent.ShouldStartWith("Theirs"));
        cut.Settle();
        cut.FindAll("[id^='open-new-']").ShouldBeEmpty();
        cut.FindAll("#field-label").Count.ShouldBe(typed ? 1 : 0);
        if (typed)
        {
            cut.Find("#field-label").GetAttribute("value").ShouldBe("Seats");
            Act(cut, () => Button(cut, "Done").Click());
            cut.WaitForAssertion(() => cut.FindAll("[id^='open-new-']").ShouldHaveSingleItem());
        }
    }

    // The box is never written anew under the user, whose next digit would then stand in another number.
    [Theory]
    [InlineData("1.05", "1.0", "1.07", 1.07)]
    [InlineData("0.05", "0.0", "0.07", 0.07)]
    [InlineData("1.5", "01.5", "01.50", 1.5)]
    [InlineData("10", "1.00", "1.001", 1.001)]
    public void ANumberStaysAsItIsTyped(string was, string typed, string then, double saved)
    {
        Field("price")["minimum"] = JsonNode.Parse(was);
        var cut = Open("types/event");
        OpenField(cut, "f-price");

        foreach (var text in (string[])[typed, then])
        {
            Act(cut, () => cut.Find("#field-minimum").Input(text));
            cut.Settle();
            cut.Find("#field-minimum").GetAttribute("value").ShouldBe(text);
        }

        if (was != "1.5")
        {
            Act(cut, () => Button(cut, "Done").Click());
            cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
            Review(cut);
            Act(cut, () => Button(cut, "Save 1 change").Click());
            Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
            Field("price")["minimum"]!.GetValue<decimal>().ShouldBe((decimal)saved);
        }
    }

    // The number a text started with is not what the box shows, so Done names the box and takes nothing.
    [Theory]
    [InlineData("#field-scale", "5", "5.5")]
    [InlineData("#field-scale", "999999999", "99999999999")]
    [InlineData("#field-minimum", "1", "1e3")]
    [InlineData("#field-minimum", "7", "70000000000000000000000000000000")]
    [InlineData("#field-minimum", "7", "0.70000000000000000000000000000007")]
    public void ATextThatIsNoNumberForItsInputIsNamed(string input, string start, string typed)
    {
        var cut = Open("types/event");
        OpenField(cut, "f-price");
        Act(cut, () => cut.Find(input).Input(start));
        cut.Settle();
        Act(cut, () => cut.Find(input).Input(typed));
        AsksFirst(cut).ShouldBeTrue();

        Act(cut, () => Button(cut, "Done").Click());
        cut.Settle();
        cut.Find(input).GetAttribute("value").ShouldBe(typed);
        cut.Find(input).GetAttribute("aria-invalid").ShouldBe("true");
        cut.Markup.ShouldContain($"“{typed}” does not fit here.");

        Act(cut, () => cut.Find(input).Input("2"));
        cut.Settle();
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Review(cut);
        Act(cut, () => Button(cut, "Save 1 change").Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        Field("price")[input["#field-".Length..]]!.ToJsonString().ShouldBe("2");
    }

    // Zeros that change nothing are not digits too many.
    [Fact]
    public void ANumberWithZerosToSpareIsTaken()
    {
        var cut = Open("types/event");
        OpenField(cut, "f-price");
        Act(cut, () => cut.Find("#field-minimum").Input("-007.50000000000000000000000000000000"));

        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Review(cut);
        Act(cut, () => Button(cut, "Save 1 change").Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        Field("price")["minimum"]!.GetValue<decimal>().ShouldBe(-7.5m);
    }

    // The value of an input tells nothing of a text such as "5e", so Done asks the browser, and the 5 before it is not taken.
    [Fact]
    public void ATextTheBrowserCannotReadIsNamed()
    {
        var unreadable = AskedForUnreadable();
        unreadable.SetResult(["field-minimum"]);
        var cut = Open("types/event");
        OpenField(cut, "f-price");
        Act(cut, () => cut.Find("#field-minimum").Input("5"));
        cut.Settle();

        Act(cut, () => Button(cut, "Done").Click());
        cut.Settle();
        cut.Find("#field-minimum").GetAttribute("aria-invalid").ShouldBe("true");
        cut.Markup.ShouldContain("This is not a number yet.");

        unreadable.SetResult([]);
        Act(cut, () => cut.Find("#field-minimum").Input("5"));
        cut.Settle();
        cut.Markup.ShouldNotContain("This is not a number yet.");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    [Theory]
    [InlineData("date", "This is not a whole date yet.")]
    [InlineData("dateTime", "This is not a whole date and time yet.")]
    public void ADefaultDateThatIsHalfFilledIsNamed(string type, string said)
    {
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("starts", type));
        var unreadable = AskedForUnreadable();
        unreadable.SetResult(["field-default"]);
        var cut = Open("types/event");
        OpenField(cut, "f-starts");

        Act(cut, () => Button(cut, "Done").Click());
        cut.Settle();
        cut.Find("#field-default").GetAttribute("aria-invalid").ShouldBe("true");
        cut.Markup.ShouldContain(said);

        unreadable.SetResult([]);
        Unreadable(cut, "#field-default", false);
        cut.Markup.ShouldNotContain(said);
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    // Without an answer of the browser, an input the user was in may show another text than the one it told of.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DoneTakesNoNumberTheBrowserCouldNotBeAskedAbout(bool fails)
    {
        var unreadable = AskedForUnreadable();
        if (fails)
        {
            unreadable.SetException(new JSException("The module is not there."));
        }

        var cut = Open("types/event");
        OpenField(cut, "f-price");
        Act(cut, () => cut.Find("#field-label").Input("Cost"));
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty(), TimeSpan.FromSeconds(10));

        OpenField(cut, "f-price");
        Act(cut, () => cut.Find("#field-minimum").FocusIn());
        Act(cut, () => cut.Find("#field-minimum").Input("5"));
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.Find("#field-minimum").GetAttribute("aria-invalid").ShouldBe("true"), TimeSpan.FromSeconds(10));
        cut.Markup.ShouldContain("could not be checked");
        cut.Find("#field-minimum").GetAttribute("value").ShouldBe("5");

        unreadable.SetResult([]);
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    // What the browser was not asked about is said of the text it was not asked about.
    [Theory]
    [InlineData("date", "2026-05-17")]
    [InlineData("dateTime", "2026-05-17T10:30")]
    public void ADateThatIsTypedAnewIsNotCalledUnchecked(string type, string typed)
    {
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("starts", type));
        AskedForUnreadable().SetException(new JSException("The module is not there."));
        var cut = Open("types/event");
        OpenField(cut, "f-starts");
        Act(cut, () => cut.Find("#field-default").FocusIn());
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("could not be checked"));
        cut.Settle();

        Act(cut, () => cut.Find("#field-default").Change(typed));
        cut.Settle();
        Act(cut, () => cut.Find("#field-default").FocusOut());
        cut.Settle();

        cut.Markup.ShouldNotContain("could not be checked");
    }

    // Another date is written over the half one, so nothing that is wrong is left in the input. Over the same one it stays.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHalfDateGoesWhenTheFieldGetsAnotherDate(bool another)
    {
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("starts", "date"));
        var cut = Open("types/event");
        Retire(cut, "f-city");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-city").ShouldBeEmpty());
        Rename(cut, "f-title", "Headline");
        OpenField(cut, "f-starts");
        if (another)
        {
            Act(cut, () => cut.Find("#field-default").Change("2026-05-17"));
            Act(cut, () => Button(cut, "Done").Click());
            cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
            OpenField(cut, "f-starts");
        }

        Unreadable(cut, "#field-default", true);
        AsksFirst(cut).ShouldBeTrue();
        Server.ChangeElsewhere(() => Field("title")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());
        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());

        AsksFirst(cut).ShouldBe(!another);
        cut.Find("#field-default").GetAttribute("value").ShouldBeNullOrEmpty();
    }

    // The user may be typing elsewhere by the time a slow module is there.
    [Fact]
    public async Task AModuleThatComesLateTakesNoFocus()
    {
        var module = JSInterop.SetupModule(TypesInterop.ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        var browser = new Imports(JSInterop.JSRuntime, failures: 0) { Ready = new TaskCompletionSource() };
        await using var interop = new TypesInterop(browser);

        await interop.FocusAsync("field-minimum").WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
        browser.Ready.SetResult();
        await interop.UnreadableAsync([]);
        module.Invocations.ShouldNotContain(call => call.Identifier == "focus");

        await interop.FocusAsync("field-minimum");
        module.Invocations.ShouldContain(call => call.Identifier == "focus");
    }

    // A browser may answer a second import of an address that failed with the first failure.
    [Fact]
    public async Task AModuleThatDidNotLoadIsAskedForAtAnotherAddress()
    {
        var browser = new Imports(JSInterop.JSRuntime, failures: 2);
        JSInterop.SetupModule($"{TypesInterop.ModulePath}?again=2").Setup<string[]?>("unreadable", _ => true).SetResult(["field-minimum"]);
        await using var interop = new TypesInterop(browser);

        (await interop.UnreadableAsync([])).ShouldBeNull();
        (await interop.UnreadableAsync([])).ShouldBeNull();
        (await interop.UnreadableAsync([])).ShouldBe(["field-minimum"]);
        (await interop.UnreadableAsync([])).ShouldBe(["field-minimum"]);
        browser.Imported.ShouldBe([TypesInterop.ModulePath, $"{TypesInterop.ModulePath}?again=1", $"{TypesInterop.ModulePath}?again=2"]);
    }

    [Theory]
    [InlineData("f-price", "#field-minimum")]
    [InlineData("f-starts", "#field-default")]
    public void ATextTheBrowserCannotReadKeepsTheFormOpen(string field, string input)
    {
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("starts", "date"));
        var cut = Open("types/event");
        OpenField(cut, field);
        AsksFirst(cut).ShouldBeFalse();

        Unreadable(cut, input, true);
        AsksFirst(cut).ShouldBeTrue();

        Unreadable(cut, input, false);
        AsksFirst(cut).ShouldBeFalse();
    }

    // The input is the same one over another state of the field, so what Done refuses is what it shows.
    [Theory]
    [InlineData("1e3", false)]
    [InlineData("1e3", true)]
    [InlineData("1e", false)]
    public void ARefusedTextStaysOverAnotherVersionOfTheField(string typed, bool changedBefore)
    {
        var cut = Open("types/event");
        Retire(cut, "f-city");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-city").ShouldBeEmpty());
        Rename(cut, "f-title", "Headline");
        Rename(cut, "f-price", "Cost");
        OpenField(cut, "f-price");
        if (typed == "1e3")
        {
            Act(cut, () => cut.Find("#field-minimum").Input("1"));
            cut.Settle();
        }

        if (changedBefore)
        {
            Act(cut, () => Button(cut, "Done").Click());
            cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
            OpenField(cut, "f-price");
        }

        if (typed == "1e")
        {
            Unreadable(cut, "#field-minimum", true);
        }
        else
        {
            Act(cut, () => cut.Find("#field-minimum").Input(typed));
        }

        var shown = cut.Find("#field-minimum").GetAttribute("value");
        Server.ChangeElsewhere(() => Field("title")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());
        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());
        cut.Settle();

        cut.Find("#field-label").GetAttribute("value").ShouldBe("Price");
        cut.Find("#field-minimum").GetAttribute("value").ShouldBe(shown);
        AsksFirst(cut).ShouldBeTrue();
        if (typed == "1e3")
        {
            shown.ShouldBe(typed);
            Act(cut, () => Button(cut, "Done").Click());
            cut.Settle();
            cut.Markup.ShouldContain($"“{typed}” does not fit here.");
            cut.Find("#field-minimum").GetAttribute("value").ShouldBe(typed);
        }
    }

    // The field of the form has no earlier change, or is new, and what is typed in it names one that a discard renames back.
    [Theory]
    [InlineData("title")]
    [InlineData("new")]
    [InlineData("added")]
    public void WhatIsTypedFollowsANameThatIsLetGo(string open)
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Rename(cut, "f-city", "Town", "town");
        if (open == "new")
        {
            AddField(cut, "Integer", "Seats");
            cut.Settle();
            OpenField(cut, cut.FindAll("[id^='open-new-']").ShouldHaveSingleItem().Id!["open-".Length..]);
        }
        else if (open == "added")
        {
            StartField(cut, "Integer", "Seats");
        }
        else
        {
            OpenField(cut, "f-title");
        }

        AddCondition(cut, "town", "Oslo");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());
        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());
        cut.Settle();

        cut.Find("select#field-visible option[selected]").GetAttribute("value").ShouldBe("city");
        cut.Find(".admin-condition input").GetAttribute("value").ShouldBe("Oslo");
    }

    // A field that was made and let go has no name to follow, so the line stays for the user to change, and Done says it.
    [Fact]
    public void AConditionOnAFieldThatIsGoneIsNamed()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        AddField(cut, "Integer", "Seats");
        Rename(cut, "f-city", "Town");
        OpenField(cut, "f-title");
        AddCondition(cut, "seats", "4");
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Act(cut, () => Button(cut, "Discard my changes").Click());
        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());

        Act(cut, () => Button(cut, "Done").Click());
        cut.Settle();
        cut.Find("#field-drawer").TextContent.ShouldContain("“seats” is not another field of this type.");
        Act(cut, () => Button(cut, "Remove condition 1").Click());
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    // The label shown for a field without one is made of its name, and typing it out is no label of its own.
    [Fact]
    public void ALabelThatIsTypedBackToTheNameIsNoChange()
    {
        Field("city").Remove("display");
        var cut = Open("types/event");
        OpenField(cut, "f-city");

        Act(cut, () => cut.Find("#field-label").Input("Citys"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find("#field-label").Input("City"));
        AsksFirst(cut).ShouldBeFalse();
    }

    [Fact]
    public void KindsOfFilesInAnotherOrderAreNoChange()
    {
        var cover = FakeTypes.Field("cover", "media");
        cover["accept"] = new JsonArray("text/csv", "video/*", "image/*");
        _event.Definition["fields"]!.AsArray().Add(cover);
        var cut = Open("types/event");
        OpenField(cut, "f-cover");

        Act(cut, () => cut.Find("#field-accept-other").Input("text/csv, text/x"));
        AsksFirst(cut).ShouldBeTrue();
        Act(cut, () => cut.Find("#field-accept-other").Input("text/csv"));
        AsksFirst(cut).ShouldBeFalse();
    }

    // The host says what a type of a plugin stores and which rules it can have.
    [Fact]
    public void AFieldOfAPluginOffersWhatTheHostSaysOfItsType()
    {
        Server.PluginFieldTypes.AddRange(
        [
            PluginType("acme.color", "column", "string", unique: true, indexed: true, length: true),
            PluginType("acme.shape", "json", null, unique: false, indexed: true, length: false),
            PluginType("acme.flag", "column", "boolean", unique: false, indexed: false, length: false),
        ]);
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("color", "acme.color"));
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("shape", "acme.shape"));
        _event.Definition["fields"]!.AsArray().Add(FakeTypes.Field("flag", "acme.flag"));
        var cut = Open("types/event");

        OpenField(cut, "f-shape");
        cut.FindAll("#field-unique, #field-indexed, #field-max-length").ShouldBeEmpty();
        Act(cut, () => Button(cut, "Cancel").Click());
        OpenField(cut, "f-color");
        cut.FindAll("#field-unique, #field-indexed, #field-max-length").Count.ShouldBe(3);

        Act(cut, () => cut.Find("#field-visible").Click());
        cut.Settle();
        Act(cut, () => cut.Find("select#field-visible").Change("flag"));
        cut.Settle();
        Act(cut, () => cut.FindAll(".admin-condition select")[2].Change("true"));
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Review(cut);
        Act(cut, () => Button(cut, "Save 1 change").Click());
        Until(() => Toasts.Titles.ToList().Contains("Events was saved."));
        Field("color")["visibleWhen"]!["equals"]!.GetValue<bool>().ShouldBeTrue();

        static JsonObject PluginType(string name, string storage, string? kind, bool unique, bool indexed, bool length) => new()
        {
            ["name"] = name, ["supportsMultiple"] = false, ["acceptsAnySetting"] = false, ["settings"] = new JsonArray(),
            ["storage"] = storage, ["valueKind"] = kind, ["supportsUnique"] = unique, ["supportsIndexed"] = indexed, ["supportsLength"] = length,
        };
    }

    // The dialog that asks goes with the right to change the type, and what waits is asked once the right is back.
    [Fact]
    public void AVersionReadWithoutTheRightToChangeItAsksNothing()
    {
        _event.Building.Add("f-price");
        var cut = Open("types/event");
        Rename(cut, "f-city", "Town");
        cut.InvokeAsync(() => Allow(false));
        cut.WaitForAssertion(() => HasButton(cut, "Review and save").ShouldBeFalse());
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");
        var reads = Server.Requests.Count;

        Act(cut, () => Button(cut, "Look again").Click());
        Until(() => Server.Requests.ToList().Skip(reads).Any(request => request.Path.StartsWith("types/event", StringComparison.Ordinal)));
        cut.Settle();

        cut.InvokeAsync(() => Allow(true));
        AsksWhatStays(cut).ShouldContain("Place");
    }

    // A third version, read while the dialog asks about the second, is one more the open form is not on.
    [Fact]
    public void AnAnswerDoesNotReplaceWhatIsTypedInTheOpenForm()
    {
        var cut = Open("types/event");
        Retire(cut, "f-price");
        cut.WaitForAssertion(() => cut.FindAll("#open-f-price").ShouldBeEmpty());
        Rename(cut, "f-title", "Headline");
        OpenField(cut, "f-city");
        Act(cut, () => cut.Find("#field-label").Input("Town"));
        Server.ChangeElsewhere(() => Field("title")["display"]!["label"] = "Theirs");
        cut.InvokeAsync(() => Toasts.Shown.Last(toast => toast.ActionLabel == "Undo").OnAction.InvokeAsync());
        AsksWhatStays(cut);
        Server.ChangeElsewhere(() => Field("city")["display"]!["label"] = "Place");

        Act(cut, () => Button(cut, "Add my changes to the new version").Click());
        cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("Place"));
        Act(cut, () => Button(cut, "Add my changes to the new version").Click());

        cut.WaitForAssertion(() => Dialog(cut, "plan").Open.ShouldBeFalse());
        cut.Settle();
        cut.Find("#field-label").GetAttribute("value").ShouldBe("Town");
        Act(cut, () => Button(cut, "Done").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
        Act(cut, () => Button(cut, "Review and save").Click());
        AsksWhatStays(cut).ShouldSatisfyAllConditions(text => text.ShouldContain("Town"), text => text.ShouldContain("Place"));
    }

    [Fact]
    public void ADeletionOfAFieldIsLookedAtAgain()
    {
        Field("price")["retired"] = true;
        var cut = Open("types/event?part=retired");
        HasButton(cut, "Look again").ShouldBeFalse();
        Act(cut, () => Button(cut, "Delete for good… Price").Click());
        cut.WaitForAssertion(() => Button(cut, "Delete for good").HasAttribute("disabled").ShouldBeFalse());
        Act(cut, () => Button(cut, "Delete for good").Click());
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Waiting for deletion"));
        Server.Deletions.Clear();

        Act(cut, () => Button(cut, "Look again").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldNotContain("Waiting for deletion"));
        HasButton(cut, "Look again").ShouldBeFalse();
    }

    [Fact]
    public void TheFocusGoesOnAfterAnOptionIsRemoved()
    {
        _event.Definition["fields"]!.AsArray().Add(new JsonObject { ["name"] = "region", ["type"] = "select", ["id"] = "f-region", ["options"] = new JsonArray("Asia", "Europe"), ["display"] = new JsonObject { ["label"] = "Region" } });
        var cut = Open("types/event");
        OpenField(cut, "f-region");
        var first = cut.FindAll("#field-options-list input")[0].Id;

        Act(cut, () => Button(cut, "Remove Europe").Click());
        cut.WaitForAssertion(() => Focused().ShouldBe(first));
        Act(cut, () => Button(cut, "Remove Asia").Click());

        // The button that adds an option has the id of the group now.
        cut.WaitForAssertion(() => Focused().ShouldBe("field-options"));
        cut.Find("#field-options").TextContent.ShouldContain("Add an option");
    }

    private Task Allow(bool manage)
    {
        _ = manage ? Context.Permissions.Add("types.manage") : Context.Permissions.Remove("types.manage");
        return Context.ReadSitesAsync();
    }

    private JSRuntimeInvocationHandler<string[]?> AskedForUnreadable()
    {
        var module = JSInterop.SetupModule("./_content/FluentCMS.Plugins.ContentTypes.Admin/types.js");
        module.Mode = JSRuntimeMode.Loose;
        return module.Setup<string[]?>("unreadable", _ => true);
    }

    // What types.js tells when an input starts or stops to show a text the browser cannot read.
    private static void Unreadable(IRenderedComponent<TypesPage> cut, string input, bool shown)
    {
        cut.Settle();
        Act(cut, () => cut.Find(input).TriggerEvent("ontypesunreadable", new ChangeEventArgs { Value = shown ? "true" : "false" }));
        cut.Settle();
    }

    private static bool AsksFirst(IRenderedComponent<TypesPage> cut)
    {
        cut.Settle();
        return cut.FindComponents<FlDrawer>().Single(drawer => drawer.Find("dialog").Id == "field-drawer").Instance.RequireAction;
    }

    private static FlDialog Dialog(IRenderedComponent<TypesPage> cut, string id) =>
        cut.FindComponents<FlDialog>().Single(dialog => dialog.Find("dialog").Id == id).Instance;

    private string? Focused() => JSInterop.Invocations.LastOrDefault(call => call.Identifier == "focus") is { Arguments: [string id, ..] } ? id : null;

    private static void Retire(IRenderedComponent<TypesPage> cut, string id)
    {
        AskToRetire(cut, id);
        cut.WaitForAssertion(() => HasButton(cut, "Retire the field").ShouldBeTrue());
        Act(cut, () => Button(cut, "Retire the field").Click());
    }

    private static void AskToRetire(IRenderedComponent<TypesPage> cut, string id)
    {
        cut.Settle();
        Act(cut, () => cut.FindAll($"#menu-{id} .fl-menu__item").First(item => item.TextContent.Contains("Retire", StringComparison.Ordinal)).Click());
    }

    // bUnit repeats a wait only when the page renders, which an address or a toast does not make it do.
    private static void Until(Func<bool> holds) => SpinWait.SpinUntil(holds, TimeSpan.FromSeconds(10)).ShouldBeTrue();

    private static void TakeTheirs(IRenderedComponent<TypesPage> cut)
    {
        Act(cut, () => cut.FindAll("#plan input[type='radio']")[1].Change("theirs"));
        cut.WaitForAssertion(() => cut.FindAll("#plan input[type='radio']")[1].HasAttribute("checked").ShouldBeTrue());
    }

    private static bool LeaveAsked(IRenderedComponent<TypesPage> cut) => Dialog(cut, "types-leave-dialog").Open;

    private static string AsksWhatStays(IRenderedComponent<TypesPage> cut)
    {
        cut.WaitForAssertion(() => cut.Find("#plan").TextContent.ShouldContain("Someone else changed Events meanwhile"));
        cut.Settle();
        return cut.Find("#plan").TextContent;
    }

    private IEnumerable<string> History => ((FakeNavigation)Navigation).History;

    // The history without the entries Forward leads to.
    private IEnumerable<string> Left => History.Take(((FakeNavigation)Navigation).At + 1);

    private void Go(IRenderedComponent<TypesPage> cut, int by)
    {
        cut.InvokeAsync(() => ((FakeNavigation)Navigation).Go(by));
        cut.Settle();
    }

    // Another part of the same page, whose changes stay.
    private void Part(IRenderedComponent<TypesPage> cut, string path)
    {
        cut.InvokeAsync(() => Navigation.NavigateTo(path));
        cut.Settle();
    }

    private JsonObject Field(string name) => _event.Fields.Single(field => (string)field["name"]! == name);

    private IRenderedComponent<TypesPage> Open(string path, IRenderedComponent<TypesPage> cut)
    {
        cut.WaitForAssertion(() => Navigation.Uri.ShouldEndWith(path));
        cut.Settle();
        return cut;
    }

    private static void AddCondition(IRenderedComponent<TypesPage> cut, string field, string value)
    {
        cut.Settle();
        Act(cut, () => cut.Find("#field-visible").Click());
        cut.Settle();
        Act(cut, () => cut.Find("select#field-visible").Change(field));
        cut.Settle();
        Act(cut, () => cut.Find(".admin-condition input").Input(value));
        cut.Settle();
    }

    private static void AddField(IRenderedComponent<TypesPage> cut, string type, string label)
    {
        StartField(cut, type, label);
        Act(cut, () => Button(cut, "Add the field").Click());
        cut.WaitForAssertion(() => cut.FindAll("#field-label").ShouldBeEmpty());
    }

    private static void StartField(IRenderedComponent<TypesPage> cut, string type, string label)
    {
        Act(cut, () => Button(cut, "Add a field").Click());
        cut.WaitForElement("#add-field button.admin-palette__item, #add-field button");
        cut.Settle();
        Act(cut, () => cut.FindAll("#add-field button").First(button => button.TextContent.Contains(type, StringComparison.Ordinal)).Click());
        cut.WaitForElement("#field-label");
        cut.Settle();
        Act(cut, () => cut.Find("#field-label").Input(label));
    }

    private sealed class Imports(IJSRuntime browser, int failures) : IJSRuntime
    {
        public List<object?> Imported { get; } = [];

        public TaskCompletionSource? Ready { get; init; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, default, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            Imported.Add(args![0]);
            await (Ready?.Task ?? Task.CompletedTask);
            return Imported.Count <= failures ? throw new JSException("Failed to fetch.") : await browser.InvokeAsync<TValue>(identifier, cancellationToken, args);
        }
    }
}
