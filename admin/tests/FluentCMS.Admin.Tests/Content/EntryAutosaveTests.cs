using System.Net;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Admin.Tests.Shell;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The unsaved changes the server keeps while the user types (ADR 0015): when they are sent, what the form says of them, what
// it puts back, and that it never replaces the work of another tab or another editor unasked.
public sealed class EntryAutosaveTests : ContentFormTestContext
{
    private const string SignedInUser = "0193a1b2-0000-7000-8000-000000000001";
    private const string Leave = "Leave with unsaved changes?";
    private const string DiscardQuestion = "Discard your unsaved changes?";
    private const string Conflict = "Someone saved this entry first";
    private const string Restored = "Your unsaved changes are back";
    private const string Elsewhere = "You have this form open somewhere else";
    private const string TwoSets = "There are two sets of unsaved changes";
    private const string Offered = "You have unsaved text for a new entry";

    private readonly MovableTime _clock = new() { Now = new(2026, 11, 19, 9, 5, 0, TimeSpan.Zero) };

    public EntryAutosaveTests()
    {
        Services.AddSingleton<TimeProvider>(_clock);
        Management.SetTypes(MainSite, Type("link", fields: [Field("title"), Field("summary")]));
        Content.Autosaving = true;
    }

    [Fact]
    public void AChangeIsKeptAfterAPauseAndLeavingDoesNotAsk()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");

        Enter(app, "Mine");
        Wait(app, TimeSpan.FromSeconds(1));
        Content.AutosaveWrites.ShouldBeEmpty();
        HasUnsavedForms.ShouldBeTrue();
        Wait(app, TimeSpan.FromSeconds(1));

        app.WaitForAssertion(() => State(app).ShouldStartWith("Unsaved changes, kept at 09:04"));
        var write = Content.AutosaveWrites.ShouldHaveSingleItem();
        write.IfMatch.ShouldBe("\"0\"");
        write.Body.ToJsonString().ShouldBe("""{"baseVersion":1,"fields":{"title":"Mine"}}""");
        HasUnsavedForms.ShouldBeFalse();
        Content.Writes.ShouldBeEmpty();

        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
        Kept(id).ShouldBe("Mine");
    }

    [Fact]
    public void TypingWithoutAPauseIsKeptEveryTenSeconds()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");

        for (var second = 0; second < 10; second++)
        {
            Enter(app, $"Mine {second}");
            Content.AutosaveWrites.ShouldBeEmpty();
            Wait(app, TimeSpan.FromSeconds(1));
        }

        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine 9"));
    }

    [Fact]
    public void TheLastChangeIsSentWhenTheFormIsLeft()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");

        Enter(app, "Mine");
        Navigation.NavigateTo("not-found");

        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));
        Kept(id).ShouldBe("Mine");
    }

    [Fact]
    public async Task TheLastChangeIsSentWhenTheTabIsHidden()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        Enter(app, "Mine");

        await Renderer.Dispatcher.InvokeAsync(() =>
            Document.Invocations.Last(call => call.Identifier == "listenForHidden").Arguments[0].ShouldBeOfType<DotNetObjectReference<DocumentInterop.HiddenTarget>>().Value.RunAsync());

        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine"));
    }

    [Fact]
    public void AChangeThatCannotBeKeptIsSaidAndAskedAboutAndTriedAgain()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        EnterAndKeep(app, "Mine");
        Content.AutosaveFault = _ => throw new HttpRequestException("offline");

        Enter(app, "Mine too");
        Wait(app, EntryAutosave.Pause);

        app.WaitForAssertion(() => State(app).ShouldStartWith("Unsaved changes, not kept since 09:04"));
        HasUnsavedForms.ShouldBeTrue();
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => IsOpen(app, Leave).ShouldBeTrue());
        Answer(app, Leave, "Keep editing");

        Content.AutosaveFault = null;
        Wait(app, TimeSpan.FromSeconds(60));
        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine too"));
        app.WaitForAssertion(() => HasUnsavedForms.ShouldBeFalse());
    }

    // The browser lost the answer of a write the server took, so its next one has an old tag; the text the server holds is its own.
    [Fact]
    public void AWriteWhoseAnswerWasLostIsNotTakenForAnotherTab()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        Content.AutosaveFault = write =>
        {
            Content.Keep(id, "en", write);
            throw new HttpRequestException("offline");
        };
        Enter(app, "Mine");
        Wait(app, EntryAutosave.Pause);
        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine"));
        app.Settle();
        Content.AutosaveFault = null;

        Enter(app, "Mine too");
        Wait(app, TimeSpan.FromSeconds(60));

        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine too"));
        Titles(app).ShouldNotContain(Elsewhere);
    }

    [Fact]
    public void WhatWasKeptIsBackInTheFormAndASaveRemovesIt()
    {
        var id = Entry();
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Mine" });

        var app = Load($"content/link/{id:D}");

        Input(app, "title").GetAttribute("value").ShouldBe("Mine");
        Titles(app).ShouldContain(Restored);
        Notice(app, Restored).ShouldContain("They were kept at 09:04");
        State(app).ShouldStartWith("Unsaved changes, kept at 09:04");
        HasUnsavedForms.ShouldBeFalse();

        Save(app);
        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => Content.Autosaves.ShouldBeEmpty());
        app.WaitForAssertion(() => Titles(app).ShouldNotContain(Restored));
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine");
    }

    [Fact]
    public void WhatWasKeptOnAnotherDayIsShownWithItsDay()
    {
        Content.AutosavedAt = Content.AutosavedAt.AddDays(-2);
        Content.KeepElsewhere(null, new JsonObject { ["title"] = "Mine" }, baseVersion: 0);

        Notice(Load("content/link/new"), Offered).ShouldContain("It was kept on Nov 17");
    }

    [Fact]
    public void WhatWasKeptOnAnOlderVersionIsSaidAndASaveAsksWhichToKeep()
    {
        var id = Entry();
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Mine" });
        Content.ChangeElsewhere(id, "summary", "Theirs");

        var app = Load($"content/link/{id:D}");
        Notice(app, Restored).ShouldContain("The entry has changed since");
        Save(app);

        app.WaitForAssertion(() => IsOpen(app, "Someone saved this entry first").ShouldBeTrue());
        Content.Fields(id)["summary"]!.GetValue<string>().ShouldBe("Theirs");
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Hello");
        Kept(id).ShouldBe("Mine");
    }

    [Fact]
    public void AnEntrySavedByAnotherWhileTypingIsSaid()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        Content.ChangeElsewhere(id, "summary", "Theirs");

        EnterAndKeep(app, "Mine");

        app.WaitForAssertion(() => app.FindAll(".fl-app-shell__page .fl-alert--info").ShouldContain(alert => alert.TextContent.Contains(Text("Content.Form.ChangedElsewhere"))));
    }

    [Fact]
    public void AnAutosaveTheEntryAlreadyHasIsRemoved()
    {
        var id = Entry();
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Hello" });

        var app = Load($"content/link/{id:D}");

        app.WaitForAssertion(() => Content.Autosaves.ShouldBeEmpty());
        Titles(app).ShouldNotContain(Restored);
        State(app).ShouldNotContain("Unsaved");
    }

    [Fact]
    public void DiscardingAsksAndGoesBackToTheSavedEntry()
    {
        var id = Entry();
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Mine" });
        var app = Load($"content/link/{id:D}");

        Press(app, Restored, "Discard my changes");
        app.WaitForAssertion(() => IsOpen(app, DiscardQuestion).ShouldBeTrue());
        Answer(app, DiscardQuestion, "Keep editing");
        Kept(id).ShouldBe("Mine");
        Press(app, Restored, "Discard my changes");
        app.WaitForAssertion(() => IsOpen(app, DiscardQuestion).ShouldBeTrue());
        Answer(app, DiscardQuestion, "Discard my changes");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));
        Content.Autosaves.ShouldBeEmpty();
        Titles(app).ShouldNotContain(Restored);
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void ADiscardTheServerDidNotTakeLeavesTheForm()
    {
        var id = Entry();
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Mine" });
        var app = Load($"content/link/{id:D}");
        Content.AutosaveFault = _ => throw new HttpRequestException("offline");

        Press(app, Restored, "Discard my changes");
        app.WaitForAssertion(() => IsOpen(app, DiscardQuestion).ShouldBeTrue());
        Answer(app, DiscardQuestion, "Discard my changes");

        app.WaitForAssertion(() => Toasts(app).ShouldContain(toast => toast.Contains("were not discarded")));
        Input(app, "title").GetAttribute("value").ShouldBe("Mine");
        Kept(id).ShouldBe("Mine");
    }

    // Another tab's text is never replaced: this form stops sending, says so and asks before it is left, and its save leaves
    // the other text where it is.
    [Fact]
    public void AnotherTabsChangesAreNotReplaced()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        EnterAndKeep(app, "Mine");
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Other tab" });

        Enter(app, "Mine too");
        Wait(app, EntryAutosave.Pause);

        app.WaitForAssertion(() => Titles(app).ShouldContain(Elsewhere));
        HasUnsavedForms.ShouldBeTrue();
        State(app).ShouldBe("Unsaved changes");
        Enter(app, "Mine three");
        Wait(app, TimeSpan.FromSeconds(60));
        Kept(id).ShouldBe("Other tab");

        Save(app);
        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => HasUnsavedForms.ShouldBeFalse());
        Kept(id).ShouldBe("Other tab");
    }

    [Fact]
    public async Task WhatIsTypedWhileASaveRunsIsKeptOnTheNewVersion()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        EnterAndKeep(app, "Mine");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"content/link/{id:D}?fallback=none", StringComparison.Ordinal) ? held.Task : null;
        Save(app);
        Enter(app, "Mine too");
        Wait(app, TimeSpan.FromSeconds(10));
        Kept(id).ShouldBe("Mine");

        Management.HoldPath = null;
        held.SetResult();
        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => app.FindAll(".fl-toast").ShouldNotBeEmpty());
        await app.InvokeAsync(() => { });
        Wait(app, EntryAutosave.Pause);

        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine too"));
        Content.Autosaves[(id, "en")].BaseVersion.ShouldBe(2);
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine");
    }

    // The save waits for the autosave under way, and the user goes on to another entry meanwhile.
    [Fact]
    public void ASaveThatWaitsForTheAutosaveSavesTheEntryItWasMadeOn()
    {
        var id = Entry();
        var other = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Load($"content/link/{id:D}");
        var held = HoldAutosaves(id);
        Enter(app, "Mine");
        Wait(app, EntryAutosave.Pause);
        Save(app);

        Navigation.NavigateTo($"content/link/{other:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        Content.Writes.ShouldBeEmpty();
        held.SetResult();

        app.WaitForAssertion(() => Content.Version(id).ShouldBe(2));
        app.WaitForAssertion(() => Content.Autosaves.ShouldBeEmpty());
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine");
        Content.Writes.Count.ShouldBe(1);
        Content.Version(other).ShouldBe(1);
    }

    // A send that waits for its turn as the form moves on would read the next entry's values for the last one's autosave.
    [Fact]
    public async Task ASendLeftWaitingDoesNotKeepTheValuesOfTheNextEntry()
    {
        var id = Entry();
        var other = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Load($"content/link/{id:D}");
        var held = HoldAutosaves(id);
        Enter(app, "Mine");
        Wait(app, EntryAutosave.Pause);
        Enter(app, "Mine too");
        Wait(app, EntryAutosave.Pause);
        var form = app.FindComponent<ContentForm>();
        await form.InvokeAsync(() => form.Instance.SetParametersAsync(Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            [nameof(ContentForm.Type)] = "link",
            [nameof(ContentForm.Id)] = other,
        })));
        Management.HoldPath = null;
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        Enter(app, "Bee");
        held.SetResult();
        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine"));
        Wait(app, EntryAutosave.Pause);

        app.WaitForAssertion(() => Kept(other).ShouldBe("Bee"));
        Kept(id).ShouldBe("Mine");
        Content.AutosaveWrites.Count.ShouldBe(2);
    }

    // Reload after a conflict gives up the guard of the form, so the user goes on to another entry unasked while the server
    // still removes what it kept of the first.
    [Fact]
    public void AReloadAnsweredAfterTheFormMovedOnLeavesTheChangesOfTheNextEntry()
    {
        var id = Entry();
        var other = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Load($"content/link/{id:D}");
        EnterAndKeep(app, "Mine");
        Content.ChangeElsewhere(id, "summary", "Theirs");
        Save(app);
        app.WaitForAssertion(() => IsOpen(app, Conflict).ShouldBeTrue());
        var held = HoldAutosaves(id);
        Press(app, Conflict, "Reload the entry");

        Navigation.NavigateTo($"content/link/{other:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        Enter(app, "Bee");
        var (reads, focuses) = (Management.Count($"content/link/{other:D}"), HeadingFocuses());
        held.SetResult();

        app.WaitForAssertion(() => Kept(id).ShouldBeNull());
        app.Settle();
        Input(app, "title").GetAttribute("value").ShouldBe("Bee");
        HasUnsavedForms.ShouldBeTrue();
        (Management.Count($"content/link/{other:D}"), HeadingFocuses()).ShouldBe((reads, focuses));
    }

    // The save sends the body of the create that did not arrive, so what was typed since is unsaved again, and asked about
    // until it is kept under the new entry.
    [Fact]
    public void WhatWasTypedBeforeACreateIsTriedAgainIsNotLost()
    {
        var app = Load("content/link/new");
        Enter(app, "Mine");
        Content.NextWrite = _ => throw new HttpRequestException("offline");
        Save(app);
        app.WaitForAssertion(() => app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldNotBeEmpty());
        EnterAndKeep(app, "Mine and more");
        HasUnsavedForms.ShouldBeFalse();
        Content.AutosaveFault = write => write.Method == HttpMethod.Put ? throw new HttpRequestException("offline") : null;

        Save(app);
        app.WaitForAssertion(() => Navigation.Uri.ShouldNotEndWith("/new"));
        var id = Guid.Parse(new Uri(Navigation.Uri).Segments[^1]);
        Wait(app, EntryAutosave.Pause);
        Content.Fields(id)["title"]!.GetValue<string>().ShouldBe("Mine");
        HasUnsavedForms.ShouldBeTrue();

        Content.AutosaveFault = null;
        Wait(app, TimeSpan.FromSeconds(60));
        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine and more"));
        app.WaitForAssertion(() => HasUnsavedForms.ShouldBeFalse());
        Kept(null).ShouldBeNull();
    }

    [Fact]
    public void ACreateTriedAgainThatEndsAfterTheFormWasLeftLeavesWhatWasTypedSince()
    {
        var app = Load("content/link/new");
        Enter(app, "Mine");
        Content.NextWrite = _ => throw new HttpRequestException("offline");
        Save(app);
        app.WaitForAssertion(() => app.FindAll(".fl-app-shell__page .fl-alert--danger").ShouldNotBeEmpty());
        EnterAndKeep(app, "Mine and more");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Split('?')[0].EndsWith("content/link", StringComparison.Ordinal) ? held.Task : null;
        Save(app);
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));

        held.SetResult();
        app.WaitForAssertion(() => Toasts(app).ShouldContain(toast => toast.Contains(Text("Content.Form.Saved"))));
        app.Settle();

        Content.Writes.Count.ShouldBe(2);
        Kept(null).ShouldBe("Mine and more");
    }

    // Leaving while a save runs asks nothing, so a save that fails then leaves its changes with the server.
    [Fact]
    public void ASaveThatFailsAfterTheFormWasLeftKeepsItsChanges()
    {
        var id = Entry();
        var app = Load($"content/link/{id:D}");
        Enter(app, "Mine");
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"content/link/{id:D}?fallback=none", StringComparison.Ordinal) ? held.Task : null;
        Content.NextWrite = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Save(app);
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => Navigation.Uri.ShouldBe("http://localhost/not-found"));

        held.SetResult();

        // Nothing renders any more, which WaitForAssertion would wait for.
        SpinWait.SpinUntil(() => Kept(id) == "Mine", TimeSpan.FromSeconds(10)).ShouldBeTrue();
        Content.Version(id).ShouldBe(1);
    }

    [Fact]
    public void ANewEntryOpensEmptyAndOffersWhatWasKept()
    {
        Content.KeepElsewhere(null, new JsonObject { ["title"] = "Mine" }, baseVersion: 0);
        var app = Load("content/link/new");

        Input(app, "title").GetAttribute("value").ShouldBeNullOrEmpty();
        Titles(app).ShouldContain(Offered);
        Enter(app, "Something else");
        Wait(app, TimeSpan.FromSeconds(60));
        Kept(null).ShouldBe("Mine");
        HasUnsavedForms.ShouldBeTrue();
        Notice(app, Offered).ShouldContain("replaces what you have typed here");

        Press(app, Offered, "Continue with it");

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Mine"));
        Titles(app).ShouldNotContain(Offered);
        HasUnsavedForms.ShouldBeFalse();
        Save(app);
        app.WaitForAssertion(() => Content.Writes.ShouldHaveSingleItem().Body["title"]!.GetValue<string>().ShouldBe("Mine"));
        app.WaitForAssertion(() => Content.Autosaves.ShouldBeEmpty());
    }

    [Fact]
    public void TheOfferedTextCanBeDiscardedAndWhatIsTypedIsKeptThen()
    {
        Content.KeepElsewhere(null, new JsonObject { ["title"] = "Old" }, baseVersion: 0);
        var app = Load("content/link/new");
        Enter(app, "New");

        Press(app, Offered, "Discard it");
        app.WaitForAssertion(() => Titles(app).ShouldNotContain(Offered));
        Wait(app, TimeSpan.FromSeconds(10));

        app.WaitForAssertion(() => Kept(null).ShouldBe("New"));
        Input(app, "title").GetAttribute("value").ShouldBe("New");
    }

    // The offered text may be that of an entry another tab is creating, so a create leaves it, and the created entry has an
    // autosave of its own.
    [Fact]
    public void ACreateLeavesAnOfferedTextThatWasNotAnswered()
    {
        Content.KeepElsewhere(null, new JsonObject { ["title"] = "Other" }, baseVersion: 0);
        var app = Load("content/link/new");
        Enter(app, "Mine");
        Save(app);
        app.WaitForAssertion(() => Navigation.Uri.ShouldNotEndWith("/new"));
        var id = Guid.Parse(new Uri(Navigation.Uri).Segments[^1]);
        app.WaitForAssertion(() => Titles(app).ShouldNotContain(Offered));

        EnterAndKeep(app, "Mine too");

        Kept(id).ShouldBe("Mine too");
        Kept(null).ShouldBe("Other");
    }

    [Theory]
    [InlineData("Keep the ones shown", "This browser")]
    [InlineData("Use the others", "Another device")]
    public async Task TheChangesOfTheBrowserAndOfTheServerAreAskedAbout(string answer, string expected)
    {
        var id = Entry();
        await DraftAsync(id, "This browser");
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Another device" });

        await using var tab = new Tab(this, _clock);
        var app = tab.Load($"content/link/{id:D}");

        app.WaitForAssertion(() => Titles(app).ShouldContain(TwoSets));
        Input(app, "title").GetAttribute("value").ShouldBe("This browser");
        _clock.Advance(TimeSpan.FromSeconds(60));
        app.Settle();
        Kept(id).ShouldBe("Another device");

        Press(app, TwoSets, answer);
        app.WaitForAssertion(() => Titles(app).ShouldNotContain(TwoSets));
        app.Settle();
        _clock.Advance(TimeSpan.FromSeconds(10));

        app.WaitForAssertion(() => Kept(id).ShouldBe(expected));
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe(expected));
        app.WaitForAssertion(() => Storage[FormDrafts.StorageKey].ShouldBeNull());
    }

    [Fact]
    public async Task TheSameChangesInTheBrowserAndOnTheServerAskNothing()
    {
        var id = Entry();
        await DraftAsync(id, "Mine");
        Content.KeepElsewhere(id, new JsonObject { ["title"] = "Mine" });

        await using var tab = new Tab(this, _clock);
        var app = tab.Load($"content/link/{id:D}");

        app.WaitForAssertion(() => Titles(app).ShouldContain(Restored));
        Titles(app).ShouldNotContain(TwoSets);
        Storage[FormDrafts.StorageKey].ShouldBeNull();
    }

    // The panel sends the last change before it closes, so it has nothing to ask; the entry's page puts it back.
    [Fact]
    public void ThePanelOfAnEntryKeepsItsChangesToo()
    {
        var id = Entry();
        var app = Load("content/link");
        app.WaitForAssertion(() => app.Find("button[aria-label='Open Hello in a side panel']"));
        app.Settle();
        app.Find("button[aria-label='Open Hello in a side panel']").Click();
        app.WaitForAssertion(() => Input(app, "title"));
        Enter(app, "Mine");

        var drawer = app.FindComponents<FlDrawer>().Single(found => found.Find("dialog").Id == "entry-panel");
        _ = drawer.InvokeAsync(() => drawer.Instance.OpenChanged.InvokeAsync(false));

        app.WaitForAssertion(() => Kept(id).ShouldBe("Mine"));
        app.WaitForAssertion(() => app.FindComponents<ContentForm>().ShouldBeEmpty());
        Content.Writes.ShouldBeEmpty();
    }

    [Fact]
    public void AServerWithoutAutosaveIsAskedOnceAndTheFormWorksAsBefore()
    {
        Content.Autosaving = false;
        var id = Entry();
        var app = Load($"content/link/{id:D}");

        Enter(app, "Mine");
        Wait(app, TimeSpan.FromSeconds(60));

        State(app).ShouldBe("Unsaved changes");
        HasUnsavedForms.ShouldBeTrue();
        Management.Count($"content/link/{id:D}/autosave").ShouldBe(1);
    }

    private bool HasUnsavedForms => Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms;

    private Guid Entry() => Content.Add("link", new JsonObject { ["title"] = "Hello", ["summary"] = "Short" });

    private string? Kept(Guid? id) => Content.Autosaves.TryGetValue((id, "en"), out var kept) ? kept.Fields["title"]?.GetValue<string>() : null;

    private static void Enter(IRenderedComponent<AdminApp> app, string title)
    {
        app.Settle();
        Input(app, "title").Input(title);
        app.Settle();
    }

    private void Wait(IRenderedComponent<AdminApp> app, TimeSpan time)
    {
        app.Settle();
        _clock.Advance(time);
        app.Settle();
    }

    private TaskCompletionSource HoldAutosaves(Guid id)
    {
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith($"{id:D}/autosave", StringComparison.Ordinal) ? held.Task : null;
        return held;
    }

    private void EnterAndKeep(IRenderedComponent<AdminApp> app, string title)
    {
        Enter(app, title);
        Wait(app, EntryAutosave.Pause);
        app.WaitForAssertion(() => State(app).ShouldStartWith("Unsaved changes, kept"));
    }

    // What the session does when it ends, before the redirect to sign in, with an older server's form.
    private async Task DraftAsync(Guid id, string title)
    {
        Content.Autosaving = false;
        var app = Load($"content/link/{id:D}");
        Enter(app, title);
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync(SignedInUser);
        Content.Autosaving = true;
    }

    private bool IsOpen(IRenderedComponent<AdminApp> app, string title) => OnRenderer(() => Dialog(app, title).Instance.Open);

    private static string State(IRenderedComponent<AdminApp> app) => app.Find(".fl-page-header__meta").Children[0].TextContent.Trim();

    private static string[] Titles(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll(".fl-app-shell__page .fl-alert__title").Select(title => title.TextContent.Trim())];

    private static string Notice(IRenderedComponent<AdminApp> app, string title) => Alert(app, title).TextContent;

    private static void Press(IRenderedComponent<AdminApp> app, string title, string button)
    {
        app.Settle();
        Alert(app, title).QuerySelectorAll("button").Single(found => found.TextContent.Trim() == button).Click();
    }

    private static AngleSharp.Dom.IElement Alert(IRenderedComponent<AdminApp> app, string title) =>
        app.FindAll(".fl-app-shell__page .fl-alert").Single(alert => alert.QuerySelector(".fl-alert__title")?.TextContent.Trim() == title);

    // A new page load of the same tab after a new sign-in: its sessionStorage and server, its own services and renderer.
    private sealed class Tab : ContentFormTestContext
    {
        public Tab(EntryAutosaveTests first, TimeProvider clock)
        {
            Services.AddSingleton(clock);
            (Storage, Management) = (first.Storage, first.Management);
            Management.Respond = first.Management.Respond;
        }

        public new IRenderedComponent<AdminApp> Load(string route) => base.Load(route);
    }
}
