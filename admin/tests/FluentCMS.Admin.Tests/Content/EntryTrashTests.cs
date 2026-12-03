using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The trash of an entry (admin/design/entry.html#trash-dialog, entry-states.html#in-the-trash): "Move to trash" for a caller
// who may delete, behind a question that names the days; the page of an entry in the trash, shown only when a lookup found
// it, and "Restore".
public sealed class EntryTrashTests : ContentFormTestContext
{
    private static readonly DateTimeOffset MovedOn = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    public EntryTrashTests()
    {
        var article = Type("article", fields: Field("title"));
        article["trashRetentionDays"] = 30;
        Management.SetTypes(MainSite, article, Type("settings", "singleton", fields: Field("siteName")));
    }

    [Fact]
    public void MoveToTrashAsksWithTheDaysThenDeletesAndGoesBackToTheList()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        Controls(app)[^1].ShouldBe("Move to trash");
        MenuItem(app, "Move to trash").Click();
        var dialog = Dialog(app, "Move this entry to the trash?");
        dialog.Instance.Open.ShouldBeTrue();
        dialog.Find("#trash-dialog-text").TextContent.ShouldContain("30 days");
        dialog.Find(".fl-button--danger").TextContent.Trim().ShouldBe("Move to trash");
        Content.Writes.ShouldBeEmpty();
        Answer(app, "Move this entry to the trash?", "Move to trash");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/content/article"));
        var delete = Content.Writes.ShouldHaveSingleItem();
        (delete.Method, delete.Path).ShouldBe((HttpMethod.Delete, $"content/article/{id:D}"));
        Content.InTrash(id).ShouldBeTrue();
        Toasts(app).ShouldContain("Hello was moved to the trash.");
    }

    // A server that does not say how long the type keeps its trash gets no sentence on days, rather than "0 days".
    [Fact]
    public void TheQuestionLeavesOutTheDaysTheServerDoesNotSend()
    {
        Management.Schemas[MainSite]["types"]![0]!.AsObject().Remove("trashRetentionDays");
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        MenuItem(app, "Move to trash").Click();

        var text = Dialog(app, "Move this entry to the trash?").Find("#trash-dialog-text").TextContent;
        text.ShouldBe(Text("Content.Form.Trash.Text"));
        text.ShouldNotContain("days");
    }

    [Fact]
    public void MoveToTrashNeedsTheDeleteAccessAndIsNeverOnASingleton()
    {
        Management.Access[MainSite]["types"]!["article"]!["delete"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.Add("settings", new JsonObject { ["siteName"] = "Site" });

        var article = Load($"content/article/{id:D}");
        Controls(article).ShouldNotContain("Move to trash");
        Navigation.NavigateTo("content/settings");
        article.WaitForAssertion(() => article.Find("main h1").TextContent.ShouldNotBe("Hello"));

        Controls(article).ShouldNotContain("Move to trash");
    }

    [Fact]
    public void AnEntryFoundInTheTrashSaysWhenItGoesAndRestoreShowsItAgain()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.MoveToTrash(id, MovedOn);

        var app = Load($"content/article/{id:D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        app.Find("header .fl-breadcrumb [aria-current=page]").TextContent.Trim().ShouldBe(Text("Content.Form.Heading"));
        var text = app.Find("#entry-state").TextContent;
        text.ShouldContain("Hello");
        text.ShouldContain("Nov 19, 2026");
        text.ShouldContain("Dec 19, 2026");
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));
        var restore = Content.Writes.ShouldHaveSingleItem();
        (restore.Method, restore.Path).ShouldBe((HttpMethod.Post, $"content/article/trash/{id:D}/restore"));
        Content.InTrash(id).ShouldBeFalse();
        Toasts(app).ShouldContain("Restored from the trash.");
    }

    // A refused restore, as for a caller who may only purge (403) or an entry whose slug was taken meanwhile (409), stays on the
    // page with the server's words, and the entry stays in the trash.
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "FCMS1000", "Forbidden", "The caller may not restore this entry.")]
    [InlineData(HttpStatusCode.Conflict, "FCMS3105", "Conflict", "Another entry has the slug hello.")]
    public void ARefusedRestoreStaysOnThePageWithTheServersWords(HttpStatusCode status, string code, string title, string detail)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.MoveToTrash(id, MovedOn);
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        Content.NextWrite = _ => ServerProblem(status, code, title, detail);

        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldContain(detail));
        app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldContain(title);
        app.Find("main h1").TextContent.ShouldBe("This entry is in the trash");
        Content.InTrash(id).ShouldBeTrue();
        Toasts(app).ShouldNotContain("Restored from the trash.");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public void ATrashThatCannotBeReadKeepsEntryNotFoundAndSaysNothingOfTheEntry(HttpStatusCode refused)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Secret title" });
        Content.MoveToTrash(id, MovedOn);
        Content.TrashRefused = refused;

        var app = Load($"content/article/{id:D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Entry not found"));
        app.Markup.ShouldNotContain("Secret title");
        app.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Restore");
        Content.Reads.ShouldContain(read => read.Contains("/trash?", StringComparison.Ordinal));
    }

    // A lookup that ends after the form went to another entry shows nothing there.
    [Fact]
    public void ALookupThatEndsAfterTheFormMovedOnIsDropped()
    {
        var first = Content.Add("article", new JsonObject { ["title"] = "First" });
        var second = Content.Add("article", new JsonObject { ["title"] = "Second" });
        Content.MoveToTrash(first, MovedOn);
        Content.MoveToTrash(second, MovedOn);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains("/trash?", StringComparison.Ordinal) && path.Contains(first.ToString("D"), StringComparison.Ordinal) ? held.Task : null;

        Start();
        Navigation.NavigateTo($"content/article/{first:D}");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Management.Count("content/article/trash").ShouldBe(1));
        Navigation.NavigateTo($"content/article/{second:D}");
        app.WaitForAssertion(() => app.Find("#entry-state").TextContent.ShouldContain("Second"));
        held.SetResult();

        // The held lookup answers; the form is rendered again once its load has ended.
        app.WaitForAssertion(() => Content.Reads.Count(read => read.Contains("/trash?", StringComparison.Ordinal) && read.Contains(first.ToString("D"), StringComparison.Ordinal)).ShouldBe(1));
        SpinWait.SpinUntil(() => false, TimeSpan.FromMilliseconds(200));
        var form = app.FindComponent<ContentForm>();
        form.Render();
        app.Find("#entry-state").TextContent.ShouldContain("Second");
        app.Find("#entry-state").TextContent.ShouldNotContain("First");
    }

    [Fact]
    public void AnEntryNeitherReadNorInTheTrashIsNotFound()
    {
        var app = Load($"content/article/{Guid.CreateVersion7():D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Entry not found"));
        app.FindAll("button").ShouldNotContain(button => button.TextContent.Trim() == "Restore");
    }

    // The trash has no fallback: an entry only in French is found once the content locale and German missed it, and is
    // restored in French.
    [Fact]
    public void TheLookupsGoToTheContentLocaleFirstThenEachOtherLocale()
    {
        Management.AddLocale(MainSite, "de", 1);
        Management.AddLocale(MainSite, "fr", 2);
        Management.Schemas[MainSite]["types"]![0]!["localized"] = true;
        var id = Content.Add("article", new JsonObject { ["title"] = "Bonjour" }, locale: "fr");
        Content.MoveToTrash(id, MovedOn);

        var app = Load($"content/article/{id:D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        Content.ReadLocales.Where(read => read.Read.Contains("/trash?", StringComparison.Ordinal)).Select(read => read.Locale).ShouldBe(["en", "de", "fr"]);
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Locale.ShouldBe("fr"));
    }
}
