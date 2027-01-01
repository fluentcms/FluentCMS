using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Workflows.Admin.Tests;

public sealed class WorkflowsSettingsPageTests : WorkflowsTestContext
{
    private const string Site = "settings/workflows";
    private const string Defaults = "settings/workflows/defaults";

    public WorkflowsSettingsPageTests()
    {
        Server.Answers["GET workflows/definitions"] = _ => $$"""
            { "items": [
              { "name": "editorial", "displayName": "Editorial review", {{Stages}}, "transitions": [{{Submit}}, {{Approve}}, {{Reject}}], "onEdit": "draft", "agentDraftStage": "review", "types": ["article"] },
              { "name": "legal", "displayName": "Legal review", {{Stages}}, "transitions": [{{Submit}}], "onEdit": "draft", "agentDraftStage": null, "types": [] }
            ] }
            """;
        Server.Answers["GET " + Site] = _ => Read("default", """{ "types": { "page": "editorial" }, "email": false }""");
        Server.Answers["GET " + Defaults] = _ => Read("default", """{ "types": { "page": "editorial" }, "email": false }""");
    }

    [Fact]
    public void AnInheritedValueIsNamedAndAGlobalTypeTakesIt()
    {
        var page = Show();

        page.FindAll("select").Select(select => select.QuerySelector("option")!.TextContent)
            .ShouldBe(["As the instance: Editorial review", "As the instance: Editorial review", "As the instance: no workflow", "As the instance: Off"]);
        page.FindAll("select").Select(select => select.HasAttribute("disabled")).ShouldBe([false, false, true, false]);
        page.Markup.ShouldContain("Used by Article and Page in this site.");
    }

    [Fact]
    public void ASaveKeepsWhatThePageDoesNotShow()
    {
        Server.Answers["GET " + Site] = _ => Read("site", """{ "types": { "article": "legal", "gone": "editorial", "tag": "legal" }, "email": true }""", version: 7);
        Server.Answers["PUT " + Site] = _ => Read("site", "{}", version: 8);
        var page = Show();

        page.FindAll("select")[1].Change("none");
        page.Find(".fl-alert__title").TextContent.ShouldBe("Page changes with this save");
        Save(page);

        page.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem().Title.ShouldBe("The settings are saved."));
        JsonNode.DeepEquals(Server.Body("PUT " + Site), JsonNode.Parse("""{ "types": { "gone": "editorial", "tag": "legal", "article": "legal", "page": "none" }, "email": true }""")).ShouldBeTrue();
        Server.Requests.Single(request => request.Method == HttpMethod.Put).IfMatch.ShouldBe("7");
    }

    [Fact]
    public void ASaveOverTheChangeOfAnotherKeepsTheChoicesAndOffersToReload()
    {
        Server.Answers["PUT " + Site] = _ => throw Problem(412, "FCMS2100");
        var page = Show();

        page.FindAll("select")[0].Change("legal");
        Save(page);

        page.WaitForAssertion(() => page.Markup.ShouldContain("They were changed by somebody else since you opened them."));
        page.FindAll("button").ShouldContain(button => button.TextContent.Trim() == "Reload");
        page.FindAll("select")[0].QuerySelector("option[selected]")!.GetAttribute("value").ShouldBe("legal");
    }

    [Fact]
    public void AWorkflowTheHostDoesNotHaveIsToldAtItsType()
    {
        Server.Answers["GET " + Site] = _ => Read("site", """{ "types": { "article": "press" } }""", version: 2);

        var page = Show();

        page.Find(".fl-alert__title").TextContent.ShouldBe("A type names a workflow this host does not have");
        page.Find(".fl-field__error").TextContent.ShouldContain("Choose a workflow of this host, or no workflow.");
        page.FindAll("select")[0].TextContent.ShouldContain("press (not a workflow of this host)");
    }

    [Fact]
    public void AHostWithNoWorkflowSaysSoWhenNoSettingNamesOne()
    {
        Server.Answers["GET workflows/definitions"] = _ => """{ "items": [] }""";
        Server.Answers["GET " + Site] = _ => Read("site", """{ "types": { "article": "none" } }""", version: 2);
        Server.Answers["GET " + Defaults] = _ => Read("default", "{}");

        var page = Render<WorkflowsSettingsPage>();

        page.WaitForAssertion(() => page.Find("h2").TextContent.ShouldBe("This host defines no workflow"));
        page.FindAll("select").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASettingLeftOnAHostWithNoWorkflowIsToldAndCanBeCleared(bool own)
    {
        var left = Read(own ? "site" : "default", """{ "types": { "article": "press" } }""", version: 2);
        Server.Answers["GET workflows/definitions"] = _ => """{ "items": [] }""";
        Server.Answers["GET " + Site] = _ => left;
        Server.Answers["GET " + Defaults] = _ => own ? Read("default", "{}") : left;
        Server.Answers["PUT " + Site] = _ => Read("site", "{}", version: 3);

        var page = Show();
        page.Find(".fl-alert__title").TextContent.ShouldBe("A type names a workflow this host does not have");
        page.FindAll("select")[0].Change("none");
        page.FindAll("select").ShouldNotBeEmpty();
        Save(page);

        page.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem().Title.ShouldBe("The settings are saved."));
        ((string)Server.Body("PUT " + Site)!["types"]!["article"]!).ShouldBe("none");
    }

    // A caller who manages the site alone cannot read the defaults, so what a type inherits is not named.
    [Fact]
    public void ACallerOfTheSiteAloneReadsNoDefaults()
    {
        Admin.Instance = false;
        Server.Answers["GET " + Site] = _ => Read("site", "{}", version: 2);

        var page = Show();

        Server.Calls("GET " + Defaults).ShouldBeEmpty();
        page.FindAll("select option:first-child").Select(option => option.TextContent).ShouldAllBe(text => text == "As the instance");
        page.FindAll("nav.fl-tabs").ShouldBeEmpty();
    }

    // The page lists the types, and settings.workflows.manage does not let a caller read them.
    [Theory]
    [InlineData("FCMS3103", "(schema.read)")]
    [InlineData("FCMS3004", "The server did not answer.")]
    [InlineData(null, "The server did not answer.")]
    public void ACallerWhoMayNotReadTheSchemaIsToldSo(string? code, string text)
    {
        Schema.Failure = code is null ? new HttpRequestException() : Problem(403, code);

        var page = Render<WorkflowsSettingsPage>();

        page.WaitForAssertion(() => page.Find("[role=alert]").TextContent.ShouldContain("The settings could not be loaded"));
        page.Find("[role=alert]").TextContent.ShouldContain(text);
    }

    // Without schema.read either, since each refusal is of the call that failed.
    [Theory]
    [InlineData("GET workflows/definitions")]
    [InlineData("GET " + Site)]
    [InlineData("GET " + Defaults)]
    public void ARefusedReadOfTheSettingsNamesTheirPermission(string call)
    {
        Server.Answers[call] = _ => throw Problem(403, "FCMS3103");

        var page = Render<WorkflowsSettingsPage>();

        page.WaitForAssertion(() => page.Find("[role=alert]").TextContent.ShouldContain("(settings.workflows.manage)"));
        page.Find("[role=alert]").TextContent.ShouldNotContain("schema.read");
    }

    [Fact]
    public async Task LeavingAsksWhileAChangeIsNotSaved()
    {
        Server.Answers["PUT " + Site] = _ => Read("site", "{}", version: 1);
        var page = Show();
        Unsaved.Count.ShouldBe(0);

        await page.InvokeAsync(() => page.FindAll("select")[0].Change("legal"));
        Unsaved.Asks.ShouldBeTrue();
        await page.InvokeAsync(() => page.FindAll("select")[0].Change(""));
        Unsaved.Count.ShouldBe(0);

        await page.InvokeAsync(() => page.FindAll("select")[0].Change("legal"));
        await page.InvokeAsync(() => Save(page));
        page.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem().Title.ShouldBe("The settings are saved."));
        page.WaitForAssertion(() => Unsaved.Count.ShouldBe(0));
    }

    [Fact]
    public async Task ASettingsPageThatIsGoneIsNotAskedAbout()
    {
        var page = Show();
        await page.InvokeAsync(() => page.FindAll("select")[0].Change("legal"));
        Unsaved.Asks.ShouldBeTrue();

        await DisposeComponentsAsync();

        Unsaved.Count.ShouldBe(0);
    }

    private IRenderedComponent<WorkflowsSettingsPage> Show()
    {
        var page = Render<WorkflowsSettingsPage>();
        page.WaitForState(() => page.FindAll("select").Count > 0);
        page.Settle();
        return page;
    }

    private static void Save(IRenderedComponent<WorkflowsSettingsPage> page) =>
        page.FindAll("footer .fl-button--primary").First(button => button.TextContent.Trim() == "Save").Click();

    private static string Read(string source, string value, int version = 0) =>
        $$"""{ "area": "workflows", "siteId": null, "source": "{{source}}", "version": {{version}}, "value": {{value}}, "secretsSet": [], "secretsInherited": [], "schema": {} }""";
}
