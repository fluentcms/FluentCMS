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
    [InlineData(true, false, "(schema.read)")]
    [InlineData(true, true, "The server did not answer.")]
    [InlineData(false, false, "The server did not answer.")]
    public void ACallerWhoMayNotReadTheSchemaIsToldSo(bool refused, bool holds, string text)
    {
        Schema.Failure = refused ? Problem(403, "FCMS3103") : new HttpRequestException();
        if (holds)
        {
            Admin.Held.Add("schema.read");
        }

        var page = Render<WorkflowsSettingsPage>();

        page.WaitForAssertion(() => page.Find("[role=alert]").TextContent.ShouldContain("The settings could not be loaded"));
        page.Find("[role=alert]").TextContent.ShouldContain(text);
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
