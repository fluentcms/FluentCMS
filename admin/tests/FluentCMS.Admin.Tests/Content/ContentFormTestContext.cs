using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Shouldly;

namespace FluentCMS.Admin.Tests.Content;

// The admin with the form's text fields on a plain input, and what its tests read of the page.
public abstract class ContentFormTestContext : AdminTestContext
{
    private protected ContentFormTestContext()
    {
        UseNeutralResources();
        Content = new FakeContent(Management);
    }

    private protected FakeContent Content { get; }

    protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    protected IRenderedComponent<AdminApp> Load(string route)
    {
        Start();
        Navigation.LocationChanged += EndUnseen;
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    private TaskCompletionSource? unseen;

    // Lets a navigation that a question held go on, for a test that then navigates again. bUnit tells of its end off the
    // renderer's thread (NavigationEnd), where each component that renders is refused, and a component drops the render the next
    // navigation asks of it while it is being refused. So the first listener ends that notification before a component has it.
    protected async Task EndUnseenAsync(Action answer)
    {
        unseen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        answer();
        await unseen.Task.WaitAsync(ComponentTestSetup.WaitTimeout, Xunit.TestContext.Current.CancellationToken);
        unseen = null;
    }

    private void EndUnseen(object? sender, LocationChangedEventArgs args)
    {
        if (unseen is { } ended && !Renderer.Dispatcher.CheckAccess())
        {
            ended.SetResult();
            throw new InvalidOperationException("The navigation ended off the renderer's thread.");
        }
    }

    protected static void Save(IRenderedComponent<AdminApp> app)
    {
        app.Settle();
        HeaderButton(app, "Save").Click();
    }

    protected static IElement HeaderButton(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll(".fl-page-header__actions button").Single(button => button.TextContent.Trim() == text);

    // The actions of the header: its buttons with a text, then the items of its menus.
    protected static string[] Controls(IRenderedComponent<AdminApp> app) =>
    [
        .. app.FindAll(".fl-page-header__actions button.fl-button:not(.fl-button--icon)").Select(button => button.TextContent.Trim()),
        .. app.FindAll(".fl-page-header__actions .fl-menu__item .fl-menu__text").Select(item => item.TextContent.Trim()),
    ];

    protected static IElement MenuItem(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll(".fl-menu__item").Single(item => item.QuerySelector(".fl-menu__text")?.TextContent.Trim() == text);

    // A button at the foot of the status card of the entry's details.
    protected static IElement CardButton(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("#card-status .fl-card__footer button").Single(button => button.TextContent.Trim() == text);

    protected static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string title) =>
        app.InvokeAsync(() => app.FindComponents<FlDialog>().Where(found => found.Instance.Title == title).OrderByDescending(found => found.Instance.Open).First())
            .GetAwaiter().GetResult();

    protected static void Answer(IRenderedComponent<AdminApp> app, string title, string button)
    {
        app.Settle();
        Dialog(app, title).FindAll("button").Single(found => found.TextContent.Trim() == button).Click();
    }

    // The editor of a field, which draws the field's frame as its root.
    protected static IRenderedComponent<FieldEditorBase>? Editor(IRenderedComponent<AdminApp> app, string field) =>
        app.InvokeAsync(() => app.FindComponents<FieldEditorBase>().SingleOrDefault(editor => editor.Instance.Field.Name == field)).GetAwaiter().GetResult();

    // The control of a field and its frame, as the page holds them.
    protected static IElement Control(IRenderedComponent<AdminApp> app, string field) =>
        app.Find($"[id='{Editor(app, field).ShouldNotBeNull().Find("input, textarea, select").Id}']");

    protected static IElement Frame(IRenderedComponent<AdminApp> app, string field) => Control(app, field).Closest(".fl-field").ShouldNotBeNull();

    protected static IElement Input(IRenderedComponent<AdminApp> app, string field) => Control(app, field);

    protected static string Message(IRenderedComponent<AdminApp> app, string field) => Frame(app, field).QuerySelector(".fl-field__error")?.TextContent ?? "";

    protected static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast").Select(toast => toast.TextContent.Trim())];

    // The items of the summary of a refused action.
    protected static string[] Problems(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll(".fl-app-shell__page .fl-alert--danger li").Select(item => item.TextContent)];

    // A link of the summary followed as the library's script follows it, which focuses the element its fragment names.
    protected static void Follow(IRenderedComponent<AdminApp> app, string problem)
    {
        var link = app.FindAll(".fl-problem-summary__link").Single(found => found.TextContent.StartsWith(problem, StringComparison.Ordinal));
        app.Find($"[id='{Uri.UnescapeDataString(link.GetAttribute("href")!.Split('#', 2)[1])}']").Focus();
    }

    // Read on the renderer, which records the calls, once it is idle.
    protected string? Focused() => Renderer.Dispatcher.InvokeAsync(() =>
        JSInterop.Invocations.Where(call => call.Identifier == "Blazor._internal.domWrapper.focus").Select(call => call.Arguments[0]).LastOrDefault() is ElementReference element ? element.Id : null)
        .GetAwaiter().GetResult();

    // The element a component holds a reference to, which bUnit's markup does not name once the element has rendered again.
    protected static string? Reference(object component, string member) =>
        component.GetType().GetField(member, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(component) is ElementReference element ? element.Id : null;

    private protected async Task Shortcut(FormShortcut shortcut)
    {
        // The browser calls the target on the renderer, as this does.
        await Renderer.Dispatcher.InvokeAsync(() =>
        {
            var target = Document.Invocations.Last(call => call.Identifier == "listenForShortcuts").Arguments[0].ShouldBeOfType<DotNetObjectReference<DocumentInterop.ShortcutTarget>>();
            return target.Value.RunAsync(shortcut.ToString().ToLowerInvariant());
        });
    }
}
