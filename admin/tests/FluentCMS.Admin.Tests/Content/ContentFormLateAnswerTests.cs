using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Authentication;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Forms;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The form of the next entry is the same component, so what a step begun on the entry before answers late changes nothing of it.
public sealed class ContentFormLateAnswerTests : ContentFormTestContext
{
    private const string SignedInUser = "0193a1b2-0000-7000-8000-000000000001";

    private readonly TaskCompletionSource _held = new();

    public ContentFormLateAnswerTests() => Management.SetTypes(MainSite, Type("link", fields: [Field("title"), Field("note", "waiting")]));

    [Fact]
    public async Task ADraftFoundAfterTheFormMovedOnIsNotPutIntoTheNextEntry()
    {
        var (id, other) = Entries();
        var app = Open($"content/link/{id:D}");
        Input(app, "title").Input("Mine");
        // What the session does when it ends, after which the page is left unasked.
        await Services.GetRequiredService<FormDrafts>().SaveTrackedAsync(SignedInUser);
        Navigation.NavigateTo("not-found");
        app.WaitForAssertion(() => OnRenderer(() => app.FindComponents<ContentForm>().Count).ShouldBe(0));
        var asked = HoldNextRead();
        Navigation.NavigateTo($"content/link/{id:D}");
        await asked.WaitAsync(Xunit.TestContext.Current.CancellationToken);

        MoveTo(app, other);
        _held.SetResult();

        app.Settle();
        Input(app, "title").GetAttribute("value").ShouldBe("Other");
        HasUnsavedForms.ShouldBeFalse();
        Navigation.NavigateTo($"content/link/{id:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Mine"));
    }

    // An editor gives its value to the form before a save or a publish reads it, and may take its time.
    [Theory]
    [InlineData(nameof(FormShortcut.Save))]
    [InlineData(nameof(FormShortcut.Publish))]
    public async Task AFlushThatEndsAfterTheFormMovedOnWritesNothingOfTheNextEntry(string shortcut)
    {
        var (id, other) = Entries();
        var flush = new Flush(_held.Task);
        Services.AddSingleton(flush);
        var app = Open($"content/link/{id:D}");
        app.WaitForAssertion(() => app.Find("input.waiting-stub"));
        var write = Shortcut(Enum.Parse<FormShortcut>(shortcut));
        await flush.Asked.WaitAsync(Xunit.TestContext.Current.CancellationToken);

        MoveTo(app, other);
        Input(app, "title").Input("Bee");
        _held.SetResult();
        await write;

        app.Settle();
        Content.Writes.ShouldBeEmpty();
        Input(app, "title").GetAttribute("value").ShouldBe("Bee");
        HasUnsavedForms.ShouldBeTrue();
    }

    // What holds the form is told of a publish before the form goes on with it.
    [Fact]
    public async Task APublishWhoseOpenerAnswersAfterTheFormMovedOnLeavesTheNextEntry()
    {
        var (id, other) = Entries();
        Open("not-found");
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var form = Render<ContentForm>(parameters => parameters.Add(form => form.Type, "link").Add(form => form.Id, id).Add(form => form.OnSaved, async (ContentEntry _) =>
        {
            told.TrySetResult();
            await _held.Task;
        }));
        form.WaitForAssertion(() => Title(form).ShouldBe("Hello"));
        form.Settle();
        var publish = Shortcut(FormShortcut.Publish);
        await told.Task.WaitAsync(Xunit.TestContext.Current.CancellationToken);

        form.Render(parameters => parameters.Add(form => form.Id, other));
        form.WaitForAssertion(() => Title(form).ShouldBe("Other"));
        _held.SetResult();
        await publish;

        form.Settle();
        Title(form).ShouldBe("Other");
        Content.Status(id).ShouldBe("published");
    }

    // Both drop what the user typed, and say so once the draft of it is gone.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADraftRemovedAfterTheFormMovedOnSaysNothingOverTheNextEntry(bool discard)
    {
        var id = Content.Add("link", new JsonObject { ["title"] = "Hello" }, status: "modified", published: new JsonObject { ["title"] = "Live" });
        var other = Content.Add("link", new JsonObject { ["title"] = "Other" });
        var app = Open($"content/link/{id:D}");
        Input(app, "title").Input("Mine");
        if (!discard)
        {
            Content.ChangeElsewhere(id, "title", "Theirs");
            Save(app);
            app.WaitForAssertion(() => OnRenderer(() => Dialog(app, Text("Content.Form.Conflict.Title")).Instance.Open).ShouldBeTrue());
        }

        var asked = HoldNextRead();
        if (discard)
        {
            MenuItem(app, "Discard changes").Click();
            Answer(app, "Discard the changes?", "Discard changes");
        }
        else
        {
            Answer(app, Text("Content.Form.Conflict.Title"), "Take theirs");
        }

        await asked.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        MoveTo(app, other);
        var focuses = HeadingFocuses();
        _held.SetResult();

        app.Settle();
        Toasts(app).ShouldNotContain(Text(discard ? "Content.Form.Discarded" : "Content.Form.Conflict.TookTheirs"));
        HeadingFocuses().ShouldBe(focuses);
        Input(app, "title").GetAttribute("value").ShouldBe("Other");
    }

    private bool HasUnsavedForms => Services.GetRequiredService<IFormDraftStore>().HasUnsavedForms;

    private (Guid Id, Guid Other) Entries() =>
        (Content.Add("link", new JsonObject { ["title"] = "Hello" }), Content.Add("link", new JsonObject { ["title"] = "Other" }));

    private IRenderedComponent<AdminApp> Open(string route)
    {
        Start();
        Services.GetRequiredService<FieldEditorRegistry>().Add<WaitingStub>("waiting");
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    private void MoveTo(IRenderedComponent<AdminApp> app, Guid entry)
    {
        Navigation.NavigateTo($"content/link/{entry:D}");
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Other"));
        app.Settle();
    }

    // The next read of the drafts this browser keeps waits, which is the first step of finding one and of removing one.
    private Task HoldNextRead()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Storage.HoldRead = key => key == FormDrafts.StorageKey && asked.TrySetResult() ? _held.Task : null;
        return asked.Task;
    }

    private static string? Title(IRenderedComponent<ContentForm> form) => form.Find("[id$='field-title']").GetAttribute("value");

    // The first flush waits.
    private sealed class Flush(Task until)
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Asked => _asked.Task;

        public Task WaitAsync() => _asked.TrySetResult() ? until : Task.CompletedTask;
    }

    private sealed class WaitingStub : FieldEditorBase
    {
        [Inject]
        private IServiceProvider Provider { get; set; } = null!;

        public override async ValueTask FlushAsync()
        {
            if (Provider.GetService<Flush>() is { } flush)
            {
                await flush.WaitAsync();
            }
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "input");
            builder.AddAttribute(1, "class", "waiting-stub");
            builder.CloseElement();
        }
    }
}
