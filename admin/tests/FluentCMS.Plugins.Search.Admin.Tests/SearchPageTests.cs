using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Search.Admin.Tests;

// The page of the half: the types with a searchable field, each with its rebuild, and a rebuild of every type, whose job a
// caller who may read jobs follows from the toast; the refusals of the server named by their code as an alert.
public sealed class SearchPageTests : SearchTestContext
{
    [Fact]
    public void OnlyTheTypesWithASearchableFieldAreListedWithTheirSearchableFields()
    {
        var cut = Render<SearchPage>();

        cut.WaitForAssertion(() => Rows(cut).ShouldBe([("Article", "Title, Body text"), ("Product page", "Product name")]));
        cut.Find("h1").TextContent.ShouldBe("Search index");
        cut.Find(".fl-card__header .fl-badge").TextContent.ShouldBe("2 of 3 types");
    }

    // The app's own text for a type reaches the page through the schema, as the sidebar names the type.
    [Fact]
    public void ATypeIsNamedByTheAppsText()
    {
        Schema.AppTexts["article"] = "Story";

        var cut = Render<SearchPage>();

        cut.WaitForAssertion(() => Rows(cut).ShouldBe([("Story", "Title, Body text"), ("Product page", "Product name")]));
    }

    [Fact]
    public async Task ARebuildOfOneTypeIsStartedAndACallerWhoMayReadJobsFollowsItsJobFromTheToast()
    {
        Admin.ForInstance.Add("jobs.manage");
        var cut = Render<SearchPage>();
        cut.WaitForAssertion(() => Rows(cut).Count.ShouldBe(2));

        RebuildButton(cut, "Product page").Click();

        cut.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem());
        var sent = Server.Requests.Single();
        (sent.Method, sent.Path, sent.NoLocale).ShouldBe((HttpMethod.Post, "search/rebuild", true));
        sent.Body!.ToJsonString().ShouldBe("""{"type":"product"}""");
        var toast = Toasts.Shown.Single();
        (toast.Title, toast.Text, toast.Tone, toast.ActionLabel, toast.Duration)
            .ShouldBe(("The rebuild of Product page has started.", null, FlTone.Success, "Follow the job", null));

        await cut.InvokeAsync(() => toast.OnAction.InvokeAsync());
        Services.GetRequiredService<NavigationManager>().Uri.ShouldEndWith($"/jobs/{RebuildJob:D}");
    }

    [Fact]
    public void ACallerWhoMayNotReadJobsIsToldThatTheRebuildOfEveryTypeRunsInTheBackground()
    {
        var cut = Render<SearchPage>();
        cut.WaitForAssertion(() => Rows(cut).Count.ShouldBe(2));

        cut.Settle();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Rebuild every type").Click();

        cut.WaitForAssertion(() => Toasts.Shown.ShouldHaveSingleItem());
        Server.Requests.Single().Body!.ToJsonString().ShouldBe("""{"type":null}""");
        var toast = Toasts.Shown.Single();
        (toast.Title, toast.Text, toast.ActionLabel, toast.Duration).ShouldBe((
            "The rebuild of every searchable type has started.",
            "It runs in the background, and search answers from the index as it is until it ends.",
            null,
            null));
        cut.FindAll("[role=alert]").ShouldBeEmpty();
    }

    [Fact]
    public void WhileARebuildStartsItsButtonIsBusyAndTheOthersAreOff()
    {
        Server.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Render<SearchPage>();
        cut.WaitForAssertion(() => Rows(cut).Count.ShouldBe(2));

        RebuildButton(cut, "Article").Click();

        cut.WaitForAssertion(() => RebuildButton(cut, "Article").GetAttribute("aria-busy").ShouldBe("true"));
        RebuildButton(cut, "Product page").HasAttribute("disabled").ShouldBeTrue();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Rebuild every type").HasAttribute("disabled").ShouldBeTrue();
        Server.Hold.SetResult();
        cut.WaitForAssertion(() => RebuildButton(cut, "Product page").HasAttribute("disabled").ShouldBeFalse());
    }

    [Theory]
    [InlineData(403, "FCMS2001", "Not started: you may not rebuild the index of this site.")]
    [InlineData(400, "FCMS1700", "Not started: Article has no searchable field, so it has nothing to index.")]
    [InlineData(422, "FCMS1701", "Not started: Article is no longer a content type.")]
    [InlineData(503, "", "Not started: the server did not answer. Try again.")]
    public void ARefusedRebuildSaysWhyInAnAlert(int status, string code, string message)
    {
        Admin.ForInstance.Add("jobs.manage");
        Server.Refuse = _ => Problem(status, code);
        var cut = Render<SearchPage>();
        cut.WaitForAssertion(() => Rows(cut).Count.ShouldBe(2));

        RebuildButton(cut, "Article").Click();

        cut.WaitForAssertion(() => cut.Find(".fl-alert[role=alert]").TextContent.Trim().ShouldBe(message));
        Toasts.Shown.ShouldBeEmpty();
    }

    [Fact]
    public void WhileTheTypesLoadItSaysSo()
    {
        Schema.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Render<SearchPage>();

        cut.Find("[role=status]").TextContent.Trim().ShouldBe("Loading the content types…");
        Schema.Hold.SetResult();
        cut.WaitForAssertion(() => Rows(cut).Count.ShouldBe(2));
    }

    [Fact]
    public void WithoutTheTypesEveryTypeIsStillRebuilt()
    {
        Schema.Fails = true;
        var cut = Render<SearchPage>();

        cut.WaitForAssertion(() => cut.Find("[role=alert]").TextContent.Trim().ShouldBe("The content types could not be read; the rebuild covers every type."));
        cut.FindAll(".fl-card__header .fl-badge").ShouldBeEmpty();
        cut.Settle();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Rebuild every type").Click();

        cut.WaitForAssertion(() => Toasts.Shown.Single().Title.ShouldBe("The rebuild of every searchable type has started."));
    }

    [Fact]
    public void WithNoSearchableTypeItSaysHowOneIsMade()
    {
        Schema.NoneSearchable = true;
        var cut = Render<SearchPage>();

        cut.WaitForAssertion(() => cut.Find(".fl-empty-state__title").TextContent.ShouldBe("No content type has a searchable field."));
        cut.Find(".fl-empty-state__text").TextContent.ShouldBe("A field is made searchable in the schema.");
    }

    private static List<(string Type, string Fields)> Rows(IRenderedComponent<SearchPage> cut) =>
        [.. cut.FindAll("tbody tr").Where(row => row.QuerySelector("th") is not null)
            .Select(row => (row.QuerySelector("th")!.TextContent.Trim(), row.QuerySelectorAll("td")[0].TextContent.Trim()))];

    private static IElement RebuildButton(IRenderedComponent<SearchPage> cut, string type)
    {
        cut.Settle();
        return cut.FindAll("tbody tr").Single(row => row.QuerySelector("th")?.TextContent.Trim() == type).QuerySelector("button")!;
    }
}
