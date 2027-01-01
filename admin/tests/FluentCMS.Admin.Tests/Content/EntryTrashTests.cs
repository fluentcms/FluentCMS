using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Testing;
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
        OnRenderer(() => dialog.Instance.Open).ShouldBeTrue();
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
        var text = app.Find("#entry-state").TextContent;
        text.ShouldContain("Hello");
        text.ShouldContain("Nov 19, 2026");
        text.ShouldContain("Dec 19, 2026");
        app.Settle();
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Hello"));
        var restore = Content.Writes.ShouldHaveSingleItem();
        (restore.Method, restore.Path).ShouldBe((HttpMethod.Post, $"content/article/trash/{id:D}/restore"));
        Content.InTrash(id).ShouldBeFalse();
        Toasts(app).ShouldContain("Restored from the trash.");
    }

    [Fact]
    public void WithoutTheRestoreAccessTheEntryInTheTrashShowsItsFactsAlone()
    {
        Management.Access[MainSite]["types"]!["article"]!["restore"] = false;
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.MoveToTrash(id, MovedOn);

        var app = Load($"content/article/{id:D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        var text = app.Find("#entry-state").TextContent;
        text.ShouldContain("Hello");
        text.ShouldContain("Dec 19, 2026");
        text.ShouldNotContain(Text("Content.Form.InTrash.Hint"));
        app.FindAll("#entry-state button").ShouldNotContain(button => button.TextContent.Trim() == "Restore");
    }

    // The lookup is allowed to a user who may only purge, so the server may refuse the restore: Restore is then not offered
    // again, and focus goes to the heading. A conflict, such as a slug taken meanwhile, keeps it with its focus.
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "FCMS1403", false)]
    [InlineData(HttpStatusCode.Conflict, "FCMS2409", true)]
    public void ARefusedRestoreStaysOnThePageWithTheServersWords(HttpStatusCode status, string code, bool offeredAgain)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        Content.MoveToTrash(id, MovedOn);
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        Content.NextWrite = _ => ServerProblem(status, code, "Not restored", "The server says no.");

        app.Settle();
        var heading = Reference(app.FindComponent<EntryInTrash>().Instance, "heading").ShouldNotBeNull();
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page .fl-alert--danger").TextContent.ShouldContain("The server says no."));
        app.Find("main h1").TextContent.ShouldBe("This entry is in the trash");
        app.FindAll("#entry-state button").Any(button => button.TextContent.Trim() == "Restore").ShouldBe(offeredAgain);
        if (offeredAgain)
        {
            app.Settle();
            Focused().ShouldNotBe(heading);
        }
        else
        {
            app.WaitForAssertion(() => Focused().ShouldBe(heading));
        }

        Content.InTrash(id).ShouldBeTrue();
    }

    // The heading is gone by then, and the form of the other entry holds changes that a read would drop.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARestoreAnsweredAfterThePageWasLeftTouchesNothingOfTheNextOne(bool refused)
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var other = Content.Add("article", new JsonObject { ["title"] = "Other" });
        Content.MoveToTrash(id, MovedOn);
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        app.Settle();
        var heading = Reference(app.FindComponent<EntryInTrash>().Instance, "heading").ShouldNotBeNull();
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains("/restore", StringComparison.Ordinal) ? held.Task : null;
        Content.NextWrite = refused ? _ => ServerProblem(HttpStatusCode.Forbidden, "FCMS1403", "Not restored", "The server says no.") : null;
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();

        Navigation.NavigateTo($"content/article/{other:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Other"));
        app.Settle();
        Input(app, "title").Input("Mine");
        held.SetResult();

        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        if (!refused)
        {
            app.WaitForAssertion(() => Toasts(app).ShouldContain("Restored from the trash."));
        }

        app.Settle();
        Focused().ShouldNotBe(heading);
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");
        app.FindAll(".fl-alert--danger").ShouldBeEmpty();
    }

    [Fact]
    public void ARestoredEntryReadAfterThePageWasLeftTakesNoFocusFromTheNextOne()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var other = Content.Add("article", new JsonObject { ["title"] = "Other" });
        Content.MoveToTrash(id, MovedOn);
        var app = Load($"content/article/{id:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("This entry is in the trash"));
        app.Settle();
        var (held, reading) = (new TaskCompletionSource(), new TaskCompletionSource());
        Management.HoldPath = path =>
        {
            if (!path.Contains($"content/article/{id:D}", StringComparison.Ordinal))
            {
                return null;
            }

            reading.TrySetResult();
            return held.Task;
        };
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();
        app.WaitForAssertion(() => Toasts(app).ShouldContain("Restored from the trash."));
        app.WaitForAssertion(() => reading.Task.IsCompleted.ShouldBeTrue());

        Navigation.NavigateTo($"content/article/{other:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Other"));
        app.Settle();
        var focuses = HeadingFocuses();
        held.SetResult();

        app.Settle();
        HeadingFocuses().ShouldBe(focuses);
        app.Find("main h1").TextContent.ShouldBe("Other");
    }

    // The unsaved changes go with the entry, so the question says so, and only when there are some.
    [Fact]
    public void MoveToTrashSaysUnsavedChangesAreNotKeptOnlyWhenThereAreSome()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");
        var unsaved = Text("Content.Form.Trash.Unsaved");

        MenuItem(app, "Move to trash").Click();
        Dialog(app, "Move this entry to the trash?").Find("#trash-dialog-text").TextContent.ShouldNotContain(unsaved);
        Answer(app, "Move this entry to the trash?", "Cancel");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "Move this entry to the trash?").Instance.Open).ShouldBeFalse());

        Input(app, "title").Input("Mine");
        app.Settle();
        MenuItem(app, "Move to trash").Click();

        Dialog(app, "Move this entry to the trash?").Find("#trash-dialog-text").TextContent.ShouldBe($"{Text("Content.Form.Trash.Text", 30)} {unsaved}");
    }

    // A server that does not say how many days the trash keeps an entry is not made to say "0 days".
    [Fact]
    public void MoveToTrashNamesNoDaysWhenTheServerGivesNone()
    {
        var article = Type("article", fields: Field("title"));
        Management.SetTypes(MainSite, article);
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/article/{id:D}");

        MenuItem(app, "Move to trash").Click();

        Dialog(app, "Move this entry to the trash?").Find("#trash-dialog-text").TextContent.ShouldBe(Text("Content.Form.Trash.TextNoDays"));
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
        app.Settle();
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Restore").Click();
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Locale.ShouldBe("fr"));
    }
}
