using System.Text.Json.Nodes;
using System.Reflection;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Shell;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// What the tests of the relation field and of its picker share: an article has an author and ordered tags, and the shell is
// running, so that its overlay outlet draws the picker. A field is rendered on its own, since the form is another issue.
public abstract class RelationTesting : AdminTestContext
{
    protected RelationTesting()
    {
        UseNeutralResources();
        Content = new FakeContent(Management);
        Management.SetTypes(MainSite, Type("article", fields: Field("title")), Type("author", fields: Field("name", required: true)), Type("tag", fields: Field("name", required: true)));
    }

    internal FakeContent Content { get; }

    protected IRenderedComponent<AdminApp> App { get; private set; } = null!;

    protected static SchemaFieldDescription Relation(string name, string target, bool multiple = false, bool ordered = false) => new()
    {
        Name = name,
        Type = "relation",
        Multiple = multiple,
        Relation = new FieldRelationDescription { Target = target, Ordered = ordered },
        Validation = new FieldValidationDescription(),
    };

    protected static JsonArray Ids(params Guid[] ids) => [.. ids.Select(id => (JsonNode)JsonValue.Create(id.ToString("D")))];

    protected void StartShell(string? address = null)
    {
        Start();
        if (address is not null)
        {
            Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        }

        App = Render<AdminApp>();
        App.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
    }

    // The editor of a field with a value, which writes each change into Written.
    protected IRenderedComponent<RelationFieldEditor> Editor(SchemaFieldDescription field, JsonNode? value = null, bool readOnly = false, IReadOnlyList<ApiProblemError>? errors = null)
    {
        return Render<RelationFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, field)
            .Add(editor => editor.Value, value)
            .Add(editor => editor.ReadOnly, readOnly)
            .Add(editor => editor.Errors, errors ?? [])
            .Add(editor => editor.ContentLocale, "en")
            .Add(editor => editor.ValueChanged, EventCallback.Factory.Create<JsonNode?>(this, changed => Written = changed)));
    }

    protected JsonNode? Written { get; private set; }

    protected IElement Picker => App.Find("dialog#relation-picker");

    // The footer of the picker, apart from that of the filter dialog inside it.
    protected IElement Footer => Picker.Children.Single(child => child.LocalName == "footer");

    protected static IElement Button(IElement root, string text) =>
        root.QuerySelectorAll("button").First(button => button.TextContent.Trim() == text || button.GetAttribute("aria-label") == text);

    protected IReadOnlyList<string> Rows() => [.. Picker.QuerySelectorAll("tbody th").Select(cell => cell.TextContent.Trim())];

    protected static IReadOnlyList<string> Labels(IRenderedComponent<RelationFieldEditor> editor) =>
        [.. editor.FindAll(".fl-sortable-list__content span[lang]").Select(item => item.TextContent.Trim())];

    protected void Choose(string label) =>
        Picker.QuerySelectorAll("tbody tr").First(row => row.QuerySelector("th")!.TextContent.Trim() == label).QuerySelector("input")!.Change(true);

    protected void Search(string text)
    {
        App.Find("dialog#relation-picker input[type='search']").Input(text);
        App.Find("dialog#relation-picker .fl-toolbar__search").KeyDown(new KeyboardEventArgs { Key = "Enter" });
    }

    protected static IReadOnlyList<string> Strings(JsonNode? value) => [.. value!.AsArray().Select(item => item!.GetValue<string>())];

    // The reference of the element the last focus call went to.
    protected string? FocusedReference => OnRenderer(() =>
        JSInterop.Invocations.LastOrDefault(call => call.Identifier == "Blazor._internal.domWrapper.focus") is { Arguments: [ElementReference reference, ..] } ? reference.Id : null);

    // The element reference a component keeps, read from its field, since bUnit writes no reference into the markup.
    protected static string? ReferenceOf(object component) => component.GetType()
        .GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
        .Where(field => field.FieldType == typeof(ElementReference))
        .Select(field => ((ElementReference)field.GetValue(component)!).Id)
        .FirstOrDefault();

    // The reference of the button of the editor with this text or name.
    protected static string? ButtonReference(IRenderedComponent<RelationFieldEditor> editor, string text) =>
        editor.InvokeAsync(() => ReferenceOf(editor.FindComponents<FlButton>().Single(button => button.Find("button") is var element
            && (element.TextContent.Trim() == text || element.GetAttribute("aria-label") == text)).Instance)).GetAwaiter().GetResult();}
