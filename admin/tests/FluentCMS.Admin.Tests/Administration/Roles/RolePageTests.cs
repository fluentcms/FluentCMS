using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Roles;

// The editor of a role (spec 4.15; admin/design/roles-role.html): the grid and the check lists as a view over the grants, the
// limits, the refusals by code and the conflict that reads the role again.
public sealed class RolePageTests : RolesTestContext
{
    // Each case the view keeps as read: a cell with two grants, a cell under a pattern that also has a grant of its own, a
    // pattern outside the grid and a grant the catalogue does not list. Saved unchanged, the role sends what it was read with.
    [Fact]
    public void EachGrantOfAStoredRoleIsShownAndAnUnchangedSaveSendsEqualGrants()
    {
        var read = RoleOf(Desk)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{Desk:D}");
        app.WaitForAssertion(() => Box(app, "content.article.update"));

        Box(app, "content.article.update").TextContent.ShouldContain("2 grants");
        Box(app, "content.article.update").QuerySelectorAll("input").ShouldBeEmpty();
        Tick(app, "content.article.read").HasAttribute("checked").ShouldBeTrue();
        Tick(app, "content.*.read").HasAttribute("checked").ShouldBeTrue();
        Tick(app, "content.tag.read").HasAttribute("checked").ShouldBeFalse();
        Described(app, "content.tag.read").ShouldBe("Given by content.*.read");
        Described(app, "users.manage").ShouldBe("Given by *.manage");
        Described(app, "media.upload").ShouldBe("Given by media.* (limited)");
        app.Find("main [role=note]").TextContent.ShouldContain("*.manage, media.*");
        GrantsShown(app).ShouldBe(["content.article.update", "content.article.update", "content.*.read", "content.article.read", "*.manage", "media.*", "legacy.export"]);
        app.Find("main [data-grant='legacy.export']").TextContent.ShouldContain("Not in the catalogue of this instance.");
        app.Find("main [data-grant='media.*']").TextContent.ShouldContain("Resources: Press kit");

        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    // Every kind of grant the editor holds, in a role of every site: a plain grant, a pattern outside the grid, two grants of one
    // permission, a grant with every limit, a grant of a plugin that is not loaded and one the caller does not hold. Saved
    // unchanged, after a box ticked and cleared again, the role sends what it was read with; a tick and a clear change their
    // grant only.
    [Fact]
    public void EveryKindOfGrantSurvivesASaveAndATickChangesItsGrantOnly()
    {
        var everything = new Guid("0193a1b2-0000-7000-8000-0000000000b9");
        Roles.Add(Role(everything, null, "Everything", builtIn: false,
            Grant("content.article.read"),
            Grant("content.*"),
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.update", new JsonObject
            {
                ["sites"] = new JsonArray(MainSite.ToString("D")),
                ["locales"] = new JsonArray("en"),
                ["fields"] = new JsonArray("title"),
                ["rowRule"] = "own-entries",
                ["resources"] = new JsonArray(PressKit),
            }),
            Grant("comments.moderate"),
            Grant("users.manage"),
            Grant("media.upload")));
        var read = RoleOf(everything)["grants"]!.DeepClone().AsArray();
        var app = Open($"roles/{everything:D}");
        app.WaitForAssertion(() => Box(app, "content.article.update"));

        Box(app, "content.article.update").TextContent.ShouldContain("2 grants");
        Box(app, "users.manage").TextContent.ShouldContain("Not among your permissions");
        Tick(app, "users.manage").HasAttribute("disabled").ShouldBeFalse();
        app.Find("main [role=note]").TextContent.ShouldContain("content.*");
        GrantsShown(app).ShouldBe(["content.article.read", "content.*", "content.article.update", "content.article.update", "comments.moderate", "users.manage", "media.upload"]);
        app.FindAll("main [data-limited]").Select(item => item.GetAttribute("data-limited")).ShouldBe(["content.article.update", "content.article.update"]);

        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());

        Tick(app, "content.tag.read").Change(true);
        Tick(app, "content.tag.read").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], Sent(read)).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());

        Tick(app, "content.tag.read").Change(true);
        Tick(app, "users.manage").Change(false);
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(3));
        JsonArray expected = [.. Sent(read).Where(grant => (string)grant!["permission"]! != "users.manage").Select(grant => grant!.DeepClone()), new JsonObject { ["permission"] = "content.tag.read" }];
        JsonNode.DeepEquals(LastWrite(HttpMethod.Put)["grants"], expected).ShouldBeTrue(LastWrite(HttpMethod.Put)["grants"]!.ToJsonString());
    }

    // The field of "All grants" takes a typed pattern, and refuses an unlimited grant the role has already.
    [Fact]
    public void ATypedPatternIsAddedUnderAllGrants()
    {
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));
        var field = app.FindComponents<FlCombobox<string>>().Single();

        field.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync("schema.read"));
        AddForm(app).Submit();
        app.WaitForAssertion(() => app.Find("main").TextContent.ShouldContain("The role already grants schema.read."));

        field.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync("content.*"));
        AddForm(app).Submit();
        app.WaitForAssertion(() => GrantsShown(app).ShouldBe(["schema.read", "users.manage", "content.*"]));
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.AsArray().Select(grant => (string)grant!["permission"]!).ShouldBe(["schema.read", "users.manage", "content.*"]);
    }

    // A tick adds a grant of exactly its name beside the pattern that gives it; clearing a box takes its one grant away and
    // leaves the pattern.
    [Fact]
    public void ATickAddsOrTakesAwayTheGrantOfItsNameOnly()
    {
        var app = Open($"roles/{Desk:D}");
        app.WaitForAssertion(() => Box(app, "content.tag.read"));

        Tick(app, "content.tag.read").Change(true);
        Tick(app, "content.article.read").Change(false);
        Tick(app, "settings.media.manage").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.AsArray().Select(grant => (string)grant!["permission"]!).ShouldBe(
            ["content.article.update", "content.article.update", "content.*.read", "*.manage", "media.*", "legacy.export", "content.tag.read", "settings.media.manage"]);
    }

    // "Change" of one grant of a box with several turns the same drawer to that grant's limits.
    [Fact]
    public void TheGrantsOfABoxWithSeveralAreChangedOneByOneInTheDrawer()
    {
        var app = Open($"roles/{Desk:D}");
        app.WaitForAssertion(() => Box(app, "content.article.update"));

        app.Settle();
        Box(app, "content.article.update").QuerySelector("button")!.Click();

        var drawer = app.Find("dialog#role-drawer");
        drawer.TextContent.ShouldContain("Grants of content.article.update");
        drawer.TextContent.ShouldContain("Locales: fr");
        drawer.TextContent.ShouldContain("Fields: title");
        Button(app, "Add a grant of this permission").Click();
        app.WaitForAssertion(() => app.Find("dialog#role-drawer").TextContent.ShouldContain("Limits of content.article.update"));
        app.Settle();
        Button(app, "Done").Click();
        Box(app, "content.article.update").TextContent.ShouldContain("3 grants");

        Box(app, "content.article.update").QuerySelector("button")!.Click();
        Button(app, "Remove grant 3").Click();
        Button(app, "Remove grant 2").Click();
        Button(app, "Change the limits of grant 1").Click();

        app.Find("dialog#role-drawer").TextContent.ShouldContain("Limits of content.article.update");
        Button(app, "Remove the limits").Click();
        Tick(app, "content.article.update").HasAttribute("checked").ShouldBeTrue();
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]![0]!.ToJsonString().ShouldBe("""{"permission":"content.article.update"}""");
    }

    [Fact]
    public void ALimitIsSetInTheDrawerListedInTheLimitsCardAndSent()
    {
        RoleOf(Reviewers)["grants"]![0]!["permission"] = "content.article.read";
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));
        app.Find("main").TextContent.ShouldContain("No grant of this role is limited.");

        app.Settle();
        Button(app, "Limits of content.article.read").Click();
        app.Find("dialog#role-drawer input[type=checkbox]").Change(true);
        Button(app, "Done").Click();

        app.Find("main [data-limited='content.article.read']").TextContent.ShouldContain("Locales: en");
        Box(app, "content.article.read").TextContent.ShouldContain("Limited");
        Save(app);
        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]![0]!.ToJsonString().ShouldBe("""{"permission":"content.article.read","constraints":{"locales":["en"]}}""");
    }

    // Only the member the user changed is written: one the editor does not know, and the resources, go back as read.
    [Fact]
    public void AMemberTheEditorDoesNotKnowAndTheResourcesAreKeptThroughAnEditOfAnotherLimit()
    {
        RoleOf(Reviewers)["grants"]![0]!["permission"] = "content.article.read";
        RoleOf(Reviewers)["grants"]![0]!["constraints"] = new JsonObject { ["tenants"] = new JsonArray("north"), ["resources"] = new JsonArray(PressKit) };
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        app.Settle();
        app.Find("main [data-limited='content.article.read'] button").Click();
        app.Find("dialog#role-drawer").TextContent.ShouldContain("kept as they are");
        app.Find("dialog#role-drawer input[type=checkbox]").Change(true);
        Button(app, "Done").Click();
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        var sent = LastWrite(HttpMethod.Put)["grants"]![0]!["constraints"]!;
        JsonNode.DeepEquals(sent["tenants"], new JsonArray("north")).ShouldBeTrue(sent.ToJsonString());
        JsonNode.DeepEquals(sent["resources"], new JsonArray(PressKit)).ShouldBeTrue(sent.ToJsonString());
        JsonNode.DeepEquals(sent["locales"], new JsonArray("en")).ShouldBeTrue(sent.ToJsonString());
    }

    // A refusal of a locale limit, FCMS3053 among them where the server tells a grant apart that the page did not, opens the
    // grant's limits with the refusal on that field.
    [Theory]
    [InlineData("FCMS2311")]
    [InlineData("FCMS3053")]
    public void AGrantRefusedOnItsLimitsOpensThemInTheDrawer(string code)
    {
        RoleOf(Reviewers)["grants"]![0]!["permission"] = "content.article.read";
        RoleOf(Reviewers)["grants"]![0]!["constraints"] = new JsonObject { ["locales"] = new JsonArray("en") };
        Refuse = (method, _) => method == HttpMethod.Put ? Problem(HttpStatusCode.BadRequest, code, "grants[0].constraints.locales") : null;
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "content.article.read"));

        Save(app);

        app.WaitForAssertion(() => app.Find("dialog#role-drawer").TextContent.ShouldContain("Limits of content.article.read"));
        var error = app.Find("dialog#role-drawer .fl-field__error");
        error.TextContent.Trim().ShouldBe("The server refused this limit.");
        var field = error.Closest(".fl-field")!;
        field.TextContent.ShouldContain("Locales");
        field.QuerySelectorAll("input[type=checkbox]").ShouldAllBe(box => box.GetAttribute("aria-invalid") == "true");
    }

    // A locale limit outside content stored before FCMS3053 is marked invalid with its reason on its box, under "All grants" and
    // above the tabs. It gives nothing, so dropping it widens the role: a save is not sent until the editor removes the grant or
    // keeps it without the limit, and a change of the description alone leaves it as it was (#3997, 13 Dec 2026).
    [Fact]
    public void AnOldLocaleLimitOutsideContentKeepsTheRoleFromBeingSavedUntilTheEditorChooses()
    {
        const string Reason = "Only content permissions take a locale limit, so this grant gives nothing while it has one, and the role cannot be saved with it. Remove the grant, or keep it without the limit.";
        RoleOf(Reviewers)["grants"]![0]!["constraints"] = new JsonObject { ["locales"] = new JsonArray("en") };
        RoleOf(Reviewers)["grants"]!.AsArray().Add(Grant("media.read", new JsonObject { ["locales"] = new JsonArray("fr"), ["resources"] = new JsonArray(PressKit) }));
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        Described(app, "schema.read").ShouldContain(Reason);
        Tick(app, "schema.read").GetAttribute("aria-invalid").ShouldBe("true");
        Tick(app, "users.manage").HasAttribute("aria-invalid").ShouldBeFalse();
        app.Find("main [data-grant='media.read']").TextContent.ShouldContain(Reason);
        app.Find("main .fl-card__intro").TextContent.ShouldContain("The locale limit on schema.read, media.read gives nothing");

        Field(app, "Description").Change("Reads the schema");
        Save(app);
        app.WaitForAssertion(() => Alert(app).ShouldContain("the grant schema.read has a locale limit"));
        Writes.ShouldBeEmpty();
        app.Find("dialog#role-drawer [data-outside-content='schema.read']").TextContent.ShouldContain("Without the limit, holders of this role get schema.read.");
        app.Find("dialog#role-drawer .fl-field__error").TextContent.Trim().ShouldBe(Reason);

        app.Settle();
        Button(app, "Keep it without the locale limit").Click();
        Save(app);
        app.WaitForAssertion(() => app.Find("dialog#role-drawer [data-outside-content='media.read']"));
        Writes.ShouldBeEmpty();
        app.Settle();
        Button(app, "Remove the grant").Click();
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["description"]!.GetValue<string>().ShouldBe("Reads the schema");
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"schema.read"},{"permission":"users.manage"}]""");
        app.WaitForAssertion(() => app.FindAll("main .fl-card__intro").ShouldAllBe(intro => !intro.TextContent.Contains("locale limit", StringComparison.Ordinal)));
    }

    // Kept without its limit, a grant the role already holds without one is not sent twice.
    [Fact]
    public void AnOldLocaleLimitKeptWithoutItsLimitBesideTheSameGrantIsSentOnce()
    {
        RoleOf(Reviewers)["grants"]!.AsArray().Add(Grant("schema.read", new JsonObject { ["locales"] = new JsonArray("en") }));
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        Save(app);
        app.WaitForAssertion(() => Button(app, "Keep it without the locale limit"));
        app.Settle();
        Button(app, "Keep it without the locale limit").Click();
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"schema.read"},{"permission":"users.manage"}]""");
    }

    // "Remove the limits" is not offered for such a grant, and unticking its last locale drops the limit as "Keep it without the
    // locale limit" does: beside the same grant without a limit, it is sent once.
    [Fact]
    public void UntickingTheLastLocaleOfAnOldLimitOutsideContentKeepsTheGrantWithoutIt()
    {
        RoleOf(Reviewers)["grants"]!.AsArray().Add(Grant("schema.read", new JsonObject { ["locales"] = new JsonArray("en") }));
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        Save(app);
        app.WaitForAssertion(() => Button(app, "Keep it without the locale limit"));
        app.FindAll("dialog#role-drawer button").ShouldAllBe(button => button.TextContent.Trim() != "Remove the limits");
        app.Settle();
        app.FindAll("dialog#role-drawer input[type=checkbox]").Single(box => box.HasAttribute("checked")).Change(false);
        app.WaitForAssertion(() => app.FindAll("dialog#role-drawer [data-outside-content]").ShouldBeEmpty());
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"schema.read"},{"permission":"users.manage"}]""");
    }

    [Fact]
    public void AGrantTheCallerDoesNotHoldIsMarked()
    {
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "users.manage"));

        Box(app, "users.manage").TextContent.ShouldContain("Not among your permissions");
        Box(app, "schema.read").TextContent.ShouldNotContain("Not among your permissions");
        app.Find("main [data-grant='users.manage']").TextContent.ShouldContain("Not among your permissions");
    }

    [Theory]
    [InlineData("PUT", "FCMS3043", "A built-in role cannot be deleted, and of Super Admin only whether its holders sign in with a second factor can be changed.")]
    [InlineData("PUT", "FCMS3052", "This change would leave no active Super Admin, so it was refused.")]
    [InlineData("DELETE", "FCMS3044", "Not deleted: this role is still held by users, by API keys that are not revoked or by member groups. Take it from them first.")]
    public void ARefusalIsShownByItsCode(string method, string code, string shown)
    {
        Refuse = (sent, _) => sent.Method == method ? Problem(HttpStatusCode.Conflict, code, "id") : null;
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        if (method == "PUT")
        {
            Save(app);
        }
        else
        {
            app.Settle();
            Button(app, "Delete the role…").Click();
            app.Find("dialog#role-delete-dialog").TextContent.ShouldContain("The role Reviewers of Main is deleted, with its 2 grants.");
            app.FindAll("dialog#role-delete-dialog button").Single(button => button.TextContent.Trim() == "Delete the role").Click();
        }

        app.WaitForAssertion(() => Alert(app).ShouldBe(shown));
        Navigation.Uri.ShouldEndWith($"/roles/{Reviewers:D}");
    }

    [Fact]
    public void ARefusalAboveTheCallersReachShowsTheServersDetail()
    {
        Refuse = (method, _) => method == HttpMethod.Put ? ServerProblem(HttpStatusCode.Forbidden, "FCMS3103", "Forbidden", "The role grants more than the caller holds.") : null;
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        Save(app);

        app.WaitForAssertion(() => Alert(app).ShouldStartWith("Reviewers grants more than your roles hold"));
        Alert(app).ShouldEndWith("The role grants more than the caller holds.");
    }

    [Fact]
    public void AGrantTheServerRefusesIsMarkedInItsBox()
    {
        Refuse = (method, _) => method == HttpMethod.Put ? Problem(HttpStatusCode.BadRequest, "FCMS3042", "grants[1].constraints.fields") : null;
        var app = Open($"roles/{Desk:D}");
        app.WaitForAssertion(() => Box(app, "content.article.update"));

        Save(app);

        app.WaitForAssertion(() => app.Find("main .fl-card [role=alert]").TextContent.ShouldBe("The role was not saved: the server refused the grants marked."));
        Box(app, "content.article.update").QuerySelector("button")!.GetAttribute("aria-invalid").ShouldBe("true");
        Box(app, "content.article.read").QuerySelector("[aria-invalid]").ShouldBeNull();
    }

    // A role has no ETag: another change saved meanwhile is refused with FCMS3045, and the role is read again with what the
    // user changed put back on it.
    [Fact]
    public void AConcurrentChangeReadsTheRoleAgainWithoutDroppingWhatTheUserChanged()
    {
        var refusals = 1;
        Refuse = (method, _) => method == HttpMethod.Put && refusals-- > 0 ? Problem(HttpStatusCode.Conflict, "FCMS3045", "id") : null;
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));

        Field(app, "Name").Change("Mine");
        Tick(app, "roles.manage").Change(true);
        RoleOf(Reviewers)["description"] = "Theirs";
        Save(app);

        app.WaitForAssertion(() => Alert(app).ShouldBe(
            "Someone saved a change of this role while you edited it. The role was read again, with your changes kept on it: check it and save again."));
        Field(app, "Name").GetAttribute("value").ShouldBe("Mine");
        Field(app, "Description").GetAttribute("value").ShouldBe("Theirs");
        Tick(app, "roles.manage").HasAttribute("checked").ShouldBeTrue();

        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(2));
        var sent = LastWrite(HttpMethod.Put);
        ((string)sent["name"]!, (string)sent["description"]!).ShouldBe(("Mine", "Theirs"));
        sent["grants"]!.AsArray().Select(grant => (string)grant!["permission"]!).ShouldBe(["schema.read", "users.manage", "roles.manage"]);
    }

    [Fact]
    public void ANewRoleIsCreatedInTheShellsSiteAndOpened()
    {
        var app = Open("roles/new");
        app.WaitForAssertion(() => Field(app, "Name"));
        app.Find("main .fl-page-header__meta").TextContent.ShouldBe("Not saved yet");

        Save(app);
        app.WaitForAssertion(() => Field(app, "Name").GetAttribute("aria-invalid").ShouldBe("true"));
        Writes.ShouldBeEmpty();

        Field(app, "Name").Change("Translators");
        Tick(app, "content.*.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("roles/0193a1b2-0000-7000-8000-000000000001"));
        var sent = LastWrite(HttpMethod.Post);
        sent["siteId"]!.GetValue<string>().ShouldBe(MainSite.ToString("D"));
        sent["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.*.read"}]""");
    }

    [Fact]
    public void SuperAdminShowsEveryPermissionAndHasNoDelete()
    {
        var app = Open($"roles/{SuperAdmin:D}");
        app.WaitForAssertion(() => Field(app, "Name"));

        Field(app, "Name").HasAttribute("readonly").ShouldBeTrue();
        Field(app, "Description").HasAttribute("readonly").ShouldBeTrue();
        app.FindAll("main [data-box]").ShouldBeEmpty();
        app.Find("main code").TextContent.ShouldBe("*");
        app.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Delete the role…");
    }

    [Fact]
    public void ThePublicRoleIsEditedUnderItsNoticeAndKeepsItsName()
    {
        var app = Open($"roles/{SeededPublic:D}");
        app.WaitForAssertion(() => Field(app, "Name"));

        app.Find("main [role=note]").TextContent.ShouldContain("Public role of every site");
        Field(app, "Name").HasAttribute("readonly").ShouldBeTrue();
        app.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Delete the role…");
        Tick(app, "content.article.read").Change(true);
        Save(app);

        app.WaitForAssertion(() => Writes.Count.ShouldBe(1));
        LastWrite(HttpMethod.Put)["grants"]!.ToJsonString().ShouldBe("""[{"permission":"content.article.read"}]""");
    }

    [Fact]
    public void ARoleOfEverySiteIsNotManagedByACallerWhoManagesTheRolesOfASite()
    {
        var app = Open($"roles/{SeededPublic:D}", inSite: ["roles.manage"], forInstance: []);

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Role not managed here"));
    }

    [Fact]
    public void ARoleThatDoesNotExistIsNotFound()
    {
        var app = Open("roles/0193a1b2-0000-7000-8000-0000000000ff");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Role not found"));
    }

    [Fact]
    public void AChangedRoleAsksBeforeItIsLeft()
    {
        var app = Open($"roles/{Reviewers:D}");
        app.WaitForAssertion(() => Box(app, "schema.read"));
        var role = Navigation.Uri;
        Tick(app, "roles.manage").Change(true);

        Navigation.NavigateTo("roles");

        app.WaitForAssertion(() => OnRenderer(() => LeaveDialog(app).Instance.Open).ShouldBeTrue());
        app.Settle();
        LeaveDialog(app).FindAll("button").Single(button => button.TextContent.Trim() == "Keep editing").Click();
        app.WaitForAssertion(() => OnRenderer(() => LeaveDialog(app).Instance.Open).ShouldBeFalse());
        Navigation.Uri.ShouldBe(role);

        Navigation.NavigateTo("roles");
        app.WaitForAssertion(() => OnRenderer(() => LeaveDialog(app).Instance.Open).ShouldBeTrue());
        app.Settle();
        LeaveDialog(app).FindAll("button").Single(button => button.TextContent.Trim() == "Leave").Click();
        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/roles"));
    }

    private static IElement AddForm(IRenderedComponent<AdminApp> app) =>
        app.FindAll("main form").Single(form => form.QuerySelector("[role=combobox]") is not null);

    private IRenderedComponent<FlDialog> LeaveDialog(IRenderedComponent<AdminApp> app) =>
        OnRenderer(() => app.FindComponents<FlDialog>().Single(dialog => dialog.Instance.Title == "Leave with unsaved changes?"));
}
