using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Testing;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.AiAssist.Admin.Tests;

// The usage page (spec 5.5): the calls of the site, newest first, each with the name its principal had, the totals of the
// filter as tiles and by principal and action, and the filters and pages it reads them by.
public sealed class AiUsagePageTests : AiTestContext
{
    private static readonly Guid Ada = Guid.Parse("0193a1b2-0000-7000-8000-0000000000a1");
    private static readonly Guid Key = Guid.Parse("0193a1b2-0000-7000-8000-0000000000b2");

    [Fact]
    public void ThePageNeedsTheRightToReadTheUsage() =>
        typeof(AiUsagePage).GetCustomAttribute<AdminPageAttribute>()!.Permission.ShouldBe("ai.usage.read");

    [Fact]
    public void TheUsageIsListedWithTheNamesOfItsPrincipalsAndTheTotalsOfTheFilter()
    {
        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10), Row(Key, "", "altText", 100, 20, type: "", field: "", kind: "apiKey", succeeded: false)]);

        var page = Render<AiUsagePage>();

        page.WaitForAssertion(() => page.FindAll(".fl-stat-tile__value").Select(tile => tile.TextContent).ShouldBe(["2", "130", "30"]));
        page.FindAll(".fl-stat-tile__note").Select(note => note.TextContent).ShouldBe(["All days", "All days", "All days"]);
        page.Find("h1").TextContent.ShouldBe("AI usage");
        var tables = page.FindAll("table");
        var calls = tables[1].QuerySelectorAll("tbody tr").Select(row => row.QuerySelectorAll("th, td").Select(cell => cell.TextContent).ToArray()).ToList();
        // Written by the runtime as the page writes it: for en the space before AM is a narrow no-break one on Linux.
        var at = new DateTime(2026, 11, 20, 9, 30, 0, DateTimeKind.Utc).ToString("g", CultureInfo.CurrentCulture);
        calls[0].ShouldBe([$"{at} UTC", "Ada", "Rewrite", "article.title", "m", "30", "10", "1,200 ms", "Succeeded"]);
        calls[1][1].ShouldBe($"API key {Key:D}");
        calls[1][2].ShouldBe("Suggest alt text of an image");
        calls[1][3].ShouldBe("An asset of the media library");
        calls[1][8].ShouldBe("Failed");
        tables[0].QuerySelectorAll("tbody th .fl-table__title").Select(cell => cell.TextContent).ShouldBe(["Ada", $"API key {Key:D}"]);
        page.FindAll(".admin-ai-usage__truncated").ShouldBeEmpty();
        Server.Requests.ShouldHaveSingleItem().Path.ShouldBe("ai/usage?page=1&pageSize=50");
    }

    // The server answers at most 100 groups, those that used the most tokens, and says when the filter matched more.
    [Fact]
    public void GroupsCutByTheServerAreNotedInTheirCard()
    {
        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10), Row(Key, "", "altText", 100, 20, kind: "apiKey")], groupsTruncated: true);

        var page = Render<AiUsagePage>();

        page.WaitForAssertion(() => page.Find(".admin-ai-usage__truncated").TextContent.ShouldBe(
            "The table shows the 2 principals and actions that used the most tokens, and the filter matches more. Narrow it by principal, action or days to see them all."));
        page.Find(".admin-ai-usage__truncated").Closest(".fl-card")!.QuerySelector(".fl-card__title")!.TextContent.ShouldBe("By principal and action");

        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10)]);
        page.FindAll("select")[0].Change(Ada.ToString("D"));

        page.WaitForAssertion(() => page.FindAll(".admin-ai-usage__truncated").ShouldBeEmpty());
    }

    [Fact]
    public void TheFiltersAndThePagesAreSentAsTheServerReadsThem()
    {
        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10)], total: 120);
        var page = Render<AiUsagePage>();
        page.WaitForAssertion(() => page.FindAll("table").Count.ShouldBe(2));
        page.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Clear filters");

        page.FindAll("select")[0].Change(Ada.ToString("D"));
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(2));
        page.FindAll("select")[1].Change("translate");
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(3));
        page.FindAll("input[type=date]")[0].Change("2026-11-01");
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(4));
        var first = new DateOnly(2026, 11, 1).ToString("d", CultureInfo.CurrentCulture);
        page.WaitForAssertion(() => page.Find(".fl-stat-tile__note").TextContent.ShouldBe($"From {first}"));
        page.FindAll("input[type=date]")[1].Change("2026-11-19");
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(5));
        page.WaitForAssertion(() => page.Find(".fl-stat-tile__note").TextContent.ShouldBe($"{first} to {new DateOnly(2026, 11, 19).ToString("d", CultureInfo.CurrentCulture)}"));
        page.Settle();
        page.Find(".fl-pagination [aria-label='Page 2']").Click();
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(6));

        Server.Requests[4].Path.ShouldBe($"ai/usage?principalId={Ada:D}&action=translate&from=2026-11-01T00%3A00%3A00Z&to=2026-11-20T00%3A00%3A00Z&page=1&pageSize=50");
        Server.Requests[5].Path.ShouldEndWith("&page=2&pageSize=50");
        page.FindAll("select")[0].QuerySelectorAll("option").Select(option => option.TextContent).ShouldContain("Ada");

        page.Settle();
        page.FindAll("button").First(button => button.TextContent.Trim() == "Clear filters").Click();
        page.WaitForAssertion(() => Server.Requests.Count.ShouldBe(7));
        Server.Requests[6].Path.ShouldBe("ai/usage?page=1&pageSize=50");
    }

    // The days of the note follow the filter at once, so the totals of the filter before are not shown under them.
    [Fact]
    public void WhileANewFilterIsReadTheTilesShowNoTotalsAndAPageOfTheSameFilterKeepsThem()
    {
        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10), Row(Key, "", "altText", 100, 20, kind: "apiKey")], total: 120);
        var page = Render<AiUsagePage>();
        page.WaitForAssertion(() => page.FindAll(".fl-stat-tile__value").Select(tile => tile.TextContent).ShouldBe(["120", "130", "30"]));
        Server.HoldUsage = new TaskCompletionSource();

        page.Settle();
        page.Find(".fl-pagination [aria-label='Page 2']").Click();
        page.FindAll(".fl-stat-tile__value").Select(tile => tile.TextContent).ShouldBe(["120", "130", "30"]);
        Server.Usage = FakeAiServer.UsageOf([Row(Ada, "Ada", "rewrite", 30, 10)]);
        page.FindAll("input[type=date]")[0].Change("2026-11-01");

        page.WaitForAssertion(() => page.FindAll(".fl-stat-tile__note").Select(note => note.TextContent).ShouldAllBe(note => note == "Reading the usage…"));
        page.Find(".fl-stat-tile-group").GetAttribute("aria-busy").ShouldBe("true");
        Server.HoldUsage.SetResult();
        page.WaitForAssertion(() => page.FindAll(".fl-stat-tile__value").Select(tile => tile.TextContent).ShouldBe(["1", "30", "10"]));
        page.Find(".fl-stat-tile__note").TextContent.ShouldBe($"From {new DateOnly(2026, 11, 1).ToString("d", CultureInfo.CurrentCulture)}");
    }

    [Fact]
    public void ARefusedReadShowsItsReasonAndCanBeTriedAgain()
    {
        Server.UsageRefusal = new ApiProblem { Status = 403, Code = "FCMS2001", Title = "Forbidden", TraceId = "4bf92f35" };
        var page = Render<AiUsagePage>();
        page.WaitForAssertion(() => page.Find("[role=alert] .fl-empty-state__title").TextContent.ShouldBe("Forbidden"));
        page.Find("[role=alert] .fl-empty-state__text").TextContent.ShouldBe("Trace id: 4bf92f35");
        page.FindAll(".fl-stat-tile").ShouldBeEmpty();

        Server.UsageRefusal = null;
        page.Settle();
        page.FindAll("button").Single(button => button.TextContent.Trim() == "Try again").Click();

        page.WaitForAssertion(() => page.Find(".fl-empty-state__title").TextContent.ShouldBe("No AI call matches."));
    }

    private static JsonObject Row(Guid principal, string name, string action, long prompt, long completion, string type = "article", string field = "title", string kind = "adminUser", bool succeeded = true) => new()
    {
        ["id"] = Guid.CreateVersion7(),
        ["principalKind"] = kind,
        ["principalId"] = principal,
        ["principalName"] = name,
        ["action"] = action,
        ["type"] = type,
        ["field"] = field,
        ["provider"] = "openAi",
        ["model"] = "m",
        ["promptTokens"] = prompt,
        ["completionTokens"] = completion,
        ["durationMs"] = 1200,
        ["succeeded"] = succeeded,
        ["createdAt"] = "2026-11-20T09:30:00Z",
    };
}
