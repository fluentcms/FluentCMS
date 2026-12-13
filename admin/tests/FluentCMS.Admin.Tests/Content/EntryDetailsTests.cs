using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The details of an entry (A-17; admin/design/entry.html, entry-new-locale.html, entry-side-by-side.html, entry-limited.html):
// the status of each locale the user may read with a link to the others, a locale the entry has no translation in with its
// copy, the side by side, the Info card, and the actions of the status card by access.
public sealed class EntryDetailsTests : ContentFormTestContext
{
    public EntryDetailsTests()
    {
        Management.AddLocale(MainSite, "fr", 1);
        Management.SetTypes(MainSite, Post());
    }

    [Fact]
    public void TheStatusCardShowsEachLocaleWithItsStatusAndPendingMomentAndLinksTheOthers()
    {
        Management.AddLocale(MainSite, "de", 2);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" }, status: "published");
        Content.Add("post", new JsonObject { ["title"] = "Bonjour", ["code"] = "P-1" }, id: id, locale: "fr");
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero), locale: "fr");

        var app = Load($"content/post/{id:D}");

        app.Find("#card-status .fl-card__title").TextContent.ShouldBe(Text("Content.Details.StatusAndSchedule"));
        Rows(app).ShouldBe(
        [
            ("EN English", null, "Published"),
            ($"FR {ShellNavigation.LocaleName("fr")}", $"content/post/{id:D}?locale=fr", $"Draft {Text("Content.Badge.PublishAt")}"),
            ($"DE {ShellNavigation.LocaleName("de")}", $"content/post/{id:D}?locale=de", Text("Content.Badge.Missing")),
        ]);
        app.FindAll("#card-status dd")[1].QuerySelector(".fl-badge--pending").ShouldNotBeNull();

        // A pending moment of another locale is not this locale's, so the header and the notices leave it out.
        app.Find(".fl-page-header__meta").TextContent.ShouldNotContain(Text("Content.Badge.PublishAt"));
        app.FindAll("#card-status .fl-alert--pending").ShouldBeEmpty();
    }

    [Fact]
    public void ALocaleWithAPublishAndAnUnpublishScheduledShowsBothBadgesOneUnderTheOtherEachNamed()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, status: "published");
        Content.Add("post", new JsonObject { ["title"] = "Bonjour" }, id: id, locale: "fr");
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero), locale: "fr");
        Content.Schedule(id, "unpublish", new DateTimeOffset(2030, 6, 1, 8, 0, 0, TimeSpan.Zero), locale: "fr");
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero));

        var app = Load($"content/post/{id:D}");

        var rows = app.FindAll("#card-status dd");
        rows[0].QuerySelector(".admin-facts__lines").ShouldBeNull();
        rows[0].QuerySelector(".fl-badge--pending .fl-visually-hidden").ShouldNotBeNull();
        var lines = rows[1].QuerySelector(".admin-facts__lines").ShouldNotBeNull();
        var badges = lines.QuerySelectorAll(".fl-badge");
        badges.Length.ShouldBe(3);
        badges[1].TextContent.ShouldStartWith(Text("Content.Badge.PublishAt") + " ");
        badges[2].TextContent.ShouldStartWith(Text("Content.Badge.UnpublishAt") + " ");
        lines.QuerySelectorAll(".fl-visually-hidden").ShouldBeEmpty();
    }

    [Fact]
    public void ALocaleTheUserMayNotReadHasNoRowAndIsNotOfferedSideBySide()
    {
        var limited = Management.Access[MainSite].DeepClone().AsObject();
        limited["types"]!.AsObject().Remove("post");
        Management.LocaleAccess[(MainSite, "fr")] = limited;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });

        var app = Load($"content/post/{id:D}");

        Rows(app).Select(row => row.Locale).ShouldBe(["EN English"]);
        app.FindAll("#side-by-side").ShouldBeEmpty();
    }

    [Fact]
    public void ATypeThatIsNotLocalizedIsTheSameInEveryLocale()
    {
        Management.SetTypes(MainSite, Type("tag", fields: [Field("name")]));
        var id = Content.Add("tag", new JsonObject { ["name"] = "News" });

        var app = Load($"content/tag/{id:D}");

        app.FindAll("#card-status dt").Select(term => term.TextContent.Trim()).ShouldBe([Text("Content.Details.Status"), Text("Content.Details.Locales")]);
        app.FindAll("#card-status dd")[1].TextContent.ShouldBe(Text("Content.Details.SameInEveryLocale"));
        app.Find("#card-status .fl-alert__title").TextContent.ShouldBe(Text("Content.Schedule.None"));
        app.FindAll("#side-by-side").ShouldBeEmpty();
    }

    [Fact]
    public void ANewLocaleStartsFromItsDefaultsWithTheSharedFieldsReadOnly()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        var french = ShellNavigation.LocaleName("fr");

        var app = Load($"content/post/{id:D}?locale=fr");

        Notice(app).TextContent.ShouldContain(Text("Content.Form.NewLocale", french));
        app.Find(".fl-page-header__state").TextContent.ShouldBe(Text("Content.Badge.Missing"));
        app.Find(".fl-page-header__meta").TextContent.ShouldContain(Text("Content.Form.NotSavedYetIn", french));
        Input(app, "title").GetAttribute("value").ShouldBeNullOrEmpty();
        (Input(app, "code").GetAttribute("value"), Input(app, "code").HasAttribute("readonly")).ShouldBe(("P-1", true));
        Rows(app).ShouldBe([("EN English", $"content/post/{id:D}?locale=en", "Draft"), ($"FR {french}", null, Text("Content.Badge.Missing"))]);
        app.FindAll("#card-status .fl-alert").ShouldBeEmpty();
        app.FindAll("#card-info dt").Select(term => term.TextContent).ShouldBe([Text("Content.Info.Type")]);
    }

    // Another content locale is another page of the entry, so unsaved changes are asked about first.
    [Fact]
    public void SwitchingTheContentLocaleWithUnsavedChangesAsksFirst()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        var leave = Text("Content.Form.Leave.Title");
        var entry = Navigation.Uri;
        Input(app, "title").Input("Mine");

        Navigation.NavigateTo($"content/post/{id:D}?locale=fr");

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, leave).Instance.Open).ShouldBeTrue());
        Answer(app, leave, Text("Content.Form.Leave.Cancel"));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, leave).Instance.Open).ShouldBeFalse());
        Navigation.Uri.ShouldBe(entry);
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");
    }

    // The entry was created in its first locale, whichever the read of every locale names first.
    [Fact]
    public void CreatedInANewLocaleIsWhenTheEntryWasCreated()
    {
        Management.AddLocale(MainSite, "de", 2);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["createdAt"] = "2026-10-20T08:00:00Z" });
        Content.Add("post", new JsonObject { ["title"] = "Hallo", ["createdAt"] = "2026-10-09T11:24:00Z" }, id: id, locale: "de");

        var app = Load($"content/post/{id:D}?locale=fr");

        app.WaitForAssertion(() => app.Find("#card-info time").GetAttribute("datetime").ShouldStartWith("2026-10-09T11:24:00"));
    }

    [Fact]
    public void ACopyFillsTheFieldsTheUserMayChangeAndAsksFirstOverTypedValues()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        var app = Load($"content/post/{id:D}?locale=fr");
        var copy = Text("Content.Form.CopyFrom", "English");

        NoticeButton(app, copy).Click();

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));
        Content.Writes.ShouldBeEmpty();
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeTrue();
        Copied(app).ShouldBeTrue();

        Input(app, "title").Input("Mine");
        app.Settle();
        NoticeButton(app, copy).Click();
        var question = Text("Content.Form.Copy.Title");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, question).Instance.Open).ShouldBeTrue());
        Answer(app, question, Text("Content.Form.Copy.Cancel"));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, question).Instance.Open).ShouldBeFalse());
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");

        app.Settle();
        NoticeButton(app, copy).Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, question).Instance.Open).ShouldBeTrue());
        Answer(app, question, Text("Content.Form.Copy.Confirm", "English"));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));

        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem());
        (Content.Writes[0].IfMatch, Content.Writes[0].Locale).ShouldBe(("\"0\"", "fr"));
    }

    // A copied slug stays: the copy opens its lock, and closing the lock makes the slug from the title again.
    [Fact]
    public void ACopiedSlugStaysUnlockedUntilTheLockIsClosed()
    {
        var title = Field("title");
        title["localizable"] = true;
        var slug = Field("slug", "slug", settings: new JsonObject { ["source"] = "title" });
        slug["localizable"] = true;
        var post = Type("post", fields: [title, slug]);
        post["localized"] = true;
        Management.SetTypes(MainSite, post);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello world", ["slug"] = "hello" });
        var app = Load($"content/post/{id:D}?locale=fr");
        Lock(app).GetAttribute("aria-pressed").ShouldBe("true");

        NoticeButton(app, Text("Content.Form.CopyFrom", "English")).Click();

        app.WaitForAssertion(() => Input(app, "slug").GetAttribute("value").ShouldBe("hello"));
        Lock(app).GetAttribute("aria-pressed").ShouldBe("false");
        Input(app, "title").Input("Bonjour le monde");
        Input(app, "slug").GetAttribute("value").ShouldBe("hello");

        app.Settle();
        Lock(app).Click();

        app.WaitForAssertion(() => Input(app, "slug").GetAttribute("value").ShouldBe("bonjour-le-monde"));
        Lock(app).GetAttribute("aria-pressed").ShouldBe("true");

        static IElement Lock(IRenderedComponent<AdminApp> app) => Frame(app, "slug").QuerySelector("button.fl-input__action").ShouldNotBeNull();
    }

    // A copy whose read ends after the form moved to another new locale of the entry, or while a save runs, is dropped.
    [Fact]
    public async Task ACopyThatEndsInAnotherLocaleIsDropped()
    {
        Management.AddLocale(MainSite, "de", 2);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        var app = Load($"content/post/{id:D}?locale=fr");
        var held = HoldOnce($"post/{id:D}?fallback=none");

        NoticeButton(app, Text("Content.Form.CopyFrom", "English")).Click();
        app.WaitForAssertion(() => AllTaken().ShouldBeTrue());
        Navigation.NavigateTo($"content/post/{id:D}?locale=de");
        app.WaitForAssertion(() => Notice(app).TextContent.ShouldContain(Text("Content.Form.NewLocale", ShellNavigation.LocaleName("de"))));
        await Release(app, held);

        Input(app, "title").GetAttribute("value").ShouldBeNullOrEmpty();
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
        Copied(app).ShouldBeFalse();
    }

    [Fact]
    public async Task ACopyThatEndsWhileASaveRunsIsDropped()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        var app = Load($"content/post/{id:D}?locale=fr");
        var copy = HoldOnce($"post/{id:D}?fallback=none");

        NoticeButton(app, Text("Content.Form.CopyFrom", "English")).Click();
        app.WaitForAssertion(() => AllTaken().ShouldBeTrue());
        var save = HoldOnce($"post/{id:D}?fallback=none");
        Save(app);
        app.WaitForAssertion(() => AllTaken().ShouldBeTrue());
        await Release(app, copy);
        await Release(app, save);

        app.WaitForAssertion(() => app.FindAll(".fl-app-shell__page > .fl-alert--info").ShouldBeEmpty());
        Content.Writes.ShouldHaveSingleItem();
        Copied(app).ShouldBeFalse();
        Input(app, "title").GetAttribute("value").ShouldNotBe("Hello");
        Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms.ShouldBeFalse();
    }

    [Fact]
    public void ANewLocaleIsNamedByTheTitleOfTheFirstLocaleTheUserMayRead()
    {
        Management.AddLocale(MainSite, "de", 2);
        var limited = Management.Access[MainSite].DeepClone().AsObject();
        limited["types"]!.AsObject().Remove("post");
        Management.LocaleAccess[(MainSite, "fr")] = limited;
        var id = Content.Add("post", new JsonObject { ["title"] = "Bonjour", ["code"] = "P-1" }, locale: "fr");
        Content.Add("post", new JsonObject { ["title"] = "Hallo", ["code"] = "P-1" }, id: id, locale: "de");

        var app = Load($"content/post/{id:D}");

        app.Find(".fl-page-header__title").TextContent.ShouldBe("Hallo");
        app.Find("header .fl-breadcrumb [aria-current=page]").TextContent.ShouldBe("Hallo");
        app.Find(".fl-page-header__state").TextContent.ShouldBe(Text("Content.Badge.Missing"));
    }

    [Fact]
    public void AUserWhoMayNotAddTheLocaleIsToldThereIsNoTranslation()
    {
        Management.Access[MainSite]["types"]!["post"]!["update"] = false;
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });

        var app = Load($"content/post/{id:D}?locale=fr");

        Notice(app).TextContent.Trim().ShouldBe(Text("Content.Form.NoLocale", ShellNavigation.LocaleName("fr")));
        Notice(app).QuerySelectorAll("button").ShouldBeEmpty();
    }

    // Only a field with a value per locale is paired with the other locale's value, read-only, in that locale's language and
    // direction; a shared field keeps its width.
    [Fact]
    public void SideBySideShowsALocalizedFieldBesideItsValueInAnotherLocale()
    {
        Management.AddLocale(MainSite, "ar", 2);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        Content.Add("post", new JsonObject { ["title"] = "مرحبا", ["code"] = "P-1" }, id: id, locale: "ar");
        var app = Load($"content/post/{id:D}");

        Compare(app, "ar");

        app.WaitForAssertion(() => Twins(app).Count.ShouldBe(1));
        var twin = Twins(app)[0];
        OnRenderer(() => twin.Instance.Field.Display!.Label).ShouldBe(Text("Content.Form.Compare.Field", "Title", "AR"));
        var other = twin.Find("input");
        (other.GetAttribute("value"), other.GetAttribute("lang"), other.GetAttribute("dir"), other.HasAttribute("readonly")).ShouldBe(("مرحبا", "ar", "rtl", true));
        OwnFrame(app, "title").ClassList.ShouldContain("admin-span-6");
        OwnFrame(app, "code").ClassList.ShouldNotContain("admin-span-6");
        (OwnInput(app, "title").GetAttribute("value"), OwnInput(app, "title").GetAttribute("dir")).ShouldBe(("Hello", "ltr"));

        Compare(app, "fr");
        app.WaitForAssertion(() => Twins(app).ShouldBeEmpty());
        app.Find("#card-status").TextContent.ShouldContain(Text("Content.Form.Compare.Missing", "FR"));
        OwnFrame(app, "title").ClassList.ShouldNotContain("admin-span-6");
    }

    // A read of the other locale that ends after the form went to another locale of the entry shows nothing there.
    [Fact]
    public async Task ASideBySideReadThatEndsInAnotherLocaleIsDropped()
    {
        Management.AddLocale(MainSite, "de", 2);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        Content.Add("post", new JsonObject { ["title"] = "Bonjour", ["code"] = "P-1" }, id: id, locale: "fr");
        Content.Add("post", new JsonObject { ["title"] = "Hallo", ["code"] = "P-1" }, id: id, locale: "de");
        var app = Load($"content/post/{id:D}");
        var held = HoldOnce($"post/{id:D}?fallback=none");

        Compare(app, "fr");
        app.WaitForAssertion(() => AllTaken().ShouldBeTrue());
        var loading = HoldOnce($"post/{id:D}?fallback=none");
        Navigation.NavigateTo($"content/post/{id:D}?locale=de");
        app.WaitForAssertion(() => AllTaken().ShouldBeTrue());
        await Release(app, held);
        await Release(app, loading);

        app.WaitForAssertion(() => OwnInput(app, "title").GetAttribute("value").ShouldBe("Hallo"));
        Twins(app).ShouldBeEmpty();
        OnRenderer(() => app.FindComponents<FlSelect>().Single(found => found.Find("select").Id == "side-by-side").Instance.Value).ShouldBeNull();
        OwnFrame(app, "title").ClassList.ShouldNotContain("admin-span-6");
    }

    // The moment of a schedule in another year reads the same in the header, the locale's row and the notice.
    [Fact]
    public void APendingMomentOfAnotherYearReadsTheSameEverywhere()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello", ["code"] = "P-1" });
        Content.Schedule(id, "publish", new DateTimeOffset(2030, 5, 1, 8, 0, 0, TimeSpan.Zero));

        var app = Load($"content/post/{id:D}");

        var moment = app.Find("#card-status dd time").TextContent;
        moment.ShouldContain("2030");
        app.Find(".fl-page-header__meta").TextContent.ShouldContain($"{Text("Content.Badge.PublishAt")} {moment}");
        app.Find("#card-status .fl-alert--pending .fl-alert__title").TextContent.ShouldEndWith(moment);
    }

    [Fact]
    public void AFailedReadOfTheOtherLocaleSaysSo()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var content = Management.Respond;
        Management.Respond = (request, path, body) =>
            request.Method == HttpMethod.Get && path == $"content/post/{id:D}" && request.Headers.TryGetValues("X-Cms-Locale", out var locales) && locales.Single() == "fr"
                ? Problem(HttpStatusCode.Forbidden, "FCMS1403")
                : content?.Invoke(request, path, body);
        var app = Load($"content/post/{id:D}");

        Compare(app, "fr");

        app.WaitForAssertion(() => app.Find("#card-status .fl-field__error").TextContent.Trim().ShouldBe(Text("Content.Form.Compare.Failed", "FR")));
        Twins(app).ShouldBeEmpty();
    }

    [Fact]
    public void TheInfoCardShowsTheIdItsVersionAndTypeAndCopiesTheId()
    {
        Document.Setup<bool>("copyText", _ => true).SetResult(true);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, version: 3, status: "published");

        var app = Load($"content/post/{id:D}");

        app.Find("#entry-id").GetAttribute("value").ShouldBe(id.ToString());
        var facts = app.FindAll("#card-info dt").Select(term => term.TextContent).ToList();
        facts.ShouldBe([Text("Content.Info.Updated"), Text("Content.Info.Version"), Text("Content.Info.Type")]);
        app.FindAll("#card-info dd")[1].TextContent.ShouldBe("3");

        app.Find("#card-info .fl-input__action").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain(Text("Content.Info.Copied")));
        OnRenderer(() => Document.Invocations.Single(call => call.Identifier == "copyText")).Arguments[0].ShouldBe(id.ToString());
    }

    // Unpublish and Discard sit at the card's foot, each as the access allows (admin/design/entry-limited.html).
    [Theory]
    [InlineData(null, new[] { "Unpublish", "Discard changes" })]
    [InlineData("unpublish", new[] { "Discard changes" })]
    [InlineData("update", new[] { "Unpublish" })]
    public void TheFootOfTheStatusCardFollowsTheAccess(string? denied, string[] buttons)
    {
        if (denied is not null)
        {
            Management.Access[MainSite]["types"]!["post"]![denied] = false;
        }

        var id = Content.Add("post", new JsonObject { ["title"] = "Draft" }, status: "modified", published: new JsonObject { ["title"] = "Before" });

        var app = Load($"content/post/{id:D}");

        app.FindAll("#card-status .fl-card__footer button").Select(button => button.TextContent.Trim()).ShouldBe(buttons);
    }

    // With nothing to change, the card is the status alone (admin/design/entry-read-only.html).
    [Fact]
    public void ACallerWhoMayChangeNothingSeesTheStatusAlone()
    {
        Management.SetTypes(MainSite, Type("tag", fields: [Field("name")]));
        foreach (var name in new[] { "update", "publish", "unpublish" })
        {
            Management.Access[MainSite]["types"]!["tag"]![name] = false;
        }

        var id = Content.Add("tag", new JsonObject { ["name"] = "News" }, status: "published");

        var app = Load($"content/tag/{id:D}");

        app.Find("#card-status .fl-card__title").TextContent.ShouldBe(Text("Content.Details.Status"));
        app.FindAll("#card-status .fl-alert, #card-status .fl-card__footer").ShouldBeEmpty();
    }

    // Holds the next request whose path and query end so, once; the holds wait in the order they were asked for.
    private TaskCompletionSource HoldOnce(string end)
    {
        var held = new TaskCompletionSource();
        lock (holds)
        {
            holds.Enqueue((end, held));
        }

        Management.HoldPath = path =>
        {
            lock (holds)
            {
                return holds.TryPeek(out var next) && path.EndsWith(next.End, StringComparison.Ordinal) && holds.TryDequeue(out var taken) ? taken.Held.Task : null;
            }
        };
        return held;
    }

    // The answer reaches the form through the renderer's queue, so a turn of it after the release sees it handled.
    private static async Task Release(IRenderedComponent<AdminApp> app, TaskCompletionSource held)
    {
        held.SetResult();
        app.Settle();
        app.Settle();
    }

    private bool AllTaken()
    {
        lock (holds)
        {
            return holds.Count == 0;
        }
    }

    private readonly Queue<(string End, TaskCompletionSource Held)> holds = new();

    private static List<(string Locale, string? Href, string Status)> Rows(IRenderedComponent<AdminApp> app) =>
    [
        .. app.FindAll("#card-status .fl-description-list__item").Select(row => (
            Normalize(row.QuerySelector("dt")!.TextContent),
            row.QuerySelector("dt a")?.GetAttribute("href")?.Replace("http://localhost/", "", StringComparison.Ordinal),
            Normalize(string.Join(' ', row.QuerySelectorAll("dd .fl-badge").Select(badge => badge.QuerySelector(".fl-visually-hidden")?.TextContent ?? badge.TextContent))))),
    ];

    private static IElement Notice(IRenderedComponent<AdminApp> app) => app.Find(".fl-app-shell__page > .fl-alert--info");

    private static IElement NoticeButton(IRenderedComponent<AdminApp> app, string text) =>
        Notice(app).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == text);

    private static void Compare(IRenderedComponent<AdminApp> app, string code)
    {
        var select = app.FindComponents<FlSelect>().Single(found => found.Find("select").Id == "side-by-side");
        select.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(code));
    }

    private static IReadOnlyList<IRenderedComponent<FluentCMS.Admin.Fields.FieldEditorBase>> Twins(IRenderedComponent<AdminApp> app) =>
        [.. app.FindComponents<SideBySideField>().SelectMany(field => field.FindComponents<FluentCMS.Admin.Fields.FieldEditorBase>())];

    // The form's own control of a field, not the one of the other locale beside it, which has the field's name too.
    private static IElement OwnInput(IRenderedComponent<AdminApp> app, string field) =>
        app.Find($"[id='{app.InvokeAsync(() => app.FindComponents<FluentCMS.Admin.Fields.FieldEditorBase>().First(editor => editor.Instance.Field.Name == field)).GetAwaiter().GetResult().Find("input, textarea, select").Id}']");

    private static IElement OwnFrame(IRenderedComponent<AdminApp> app, string field) => OwnInput(app, field).Closest(".fl-field").ShouldNotBeNull();

    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // A localized post whose code the locales share.
    private static JsonObject Post()
    {
        var title = Field("title");
        title["localizable"] = true;
        var type = Type("post", fields: [title, Field("code")]);
        type["localized"] = true;
        return type;
    }

    // The toast of a copy: its title, and what to do next as its text (admin/design/entry-new-locale.html#copied-toast).
    private bool Copied(IRenderedComponent<AdminApp> app) =>
        app.FindAll(".fl-toast").Any(toast => toast.QuerySelector(".fl-toast__title")?.TextContent == Text("Content.Form.Copied", "English")
            && toast.QuerySelector(".fl-toast__text")?.TextContent == Text("Content.Form.CopiedText"));

}
