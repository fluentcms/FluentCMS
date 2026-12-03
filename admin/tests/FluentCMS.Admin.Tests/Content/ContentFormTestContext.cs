using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Interop;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
        Start(ready: false);
        Services.Replace(ServiceDescriptor.Scoped(_ =>
        {
            var editors = new FieldEditorRegistry();
            editors.Add<TestTextEditor>("text");
            return editors;
        }));
        Ready();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        return app;
    }

    protected static void Save(IRenderedComponent<AdminApp> app) => HeaderButton(app, "Save").Click();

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

    protected static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string title) =>
        app.FindComponents<FlDialog>().Where(found => found.Instance.Title == title).OrderByDescending(found => found.Instance.Open).First();

    protected static void Answer(IRenderedComponent<AdminApp> app, string title, string button) =>
        Dialog(app, title).FindAll("button").Single(found => found.TextContent.Trim() == button).Click();

    protected static IElement Input(IRenderedComponent<AdminApp> app, string field) => app.Find($"[data-field='{field}'] input");

    protected static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast").Select(toast => toast.TextContent.Trim())];

    // The items of the summary of a refused action.
    protected static string[] Problems(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll(".fl-app-shell__page .fl-alert--danger li").Select(item => item.TextContent)];

    protected string? Focused() =>
        JSInterop.Invocations.Where(call => call.Identifier == "Blazor._internal.domWrapper.focus").Select(call => call.Arguments[0]).LastOrDefault() is ElementReference element ? element.Id : null;

    protected static string EditorElement(IRenderedComponent<AdminApp> app, string field) =>
        app.FindComponents<TestTextEditor>().Single(editor => editor.Instance.Field.Name == field).Instance.Element.Id;

    // The element a component holds a reference to, which bUnit's markup does not name once the element has rendered again.
    protected static string? Reference(object component, string member) =>
        component.GetType().GetField(member, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(component) is ElementReference element ? element.Id : null;

    protected int HeadingFocuses() => Document.Invocations.Count(call => call.Identifier == "focusHeading");

    private protected async Task Shortcut(FormShortcut shortcut)
    {
        var target = Document.Invocations.Last(call => call.Identifier == "listenForShortcuts").Arguments[0].ShouldBeOfType<DotNetObjectReference<DocumentInterop.ShortcutTarget>>();
        await target.Value.RunAsync(shortcut.ToString().ToLowerInvariant());
    }
}
