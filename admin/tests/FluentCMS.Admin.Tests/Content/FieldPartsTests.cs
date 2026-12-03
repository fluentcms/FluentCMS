using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Plugins.Sample;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The parts the form gives an editor that is not the admin's own, as an editor of a half gets them: its place in the grid, the
// mark of a value per locale and the field's actions, which it draws itself.
public sealed class FieldPartsTests : ContentFormTestContext
{
    [Fact]
    public void AnEditorOutsideTheAdminGetsItsPlaceTheMarkAndTheActionsFromTheForm()
    {
        var title = Field("title");
        title["localizable"] = true;
        title["display"] = new JsonObject { ["width"] = 6 };
        var note = Type("note", fields: [title, Field("body")]);
        note["localized"] = true;
        Management.SetTypes(MainSite, note);
        Services.AddSingleton(new AdminPluginCatalog([AdminPluginManifestJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, AdminPluginManifest.FileName)))], []));
        Services.AddScoped<IAdminAssemblyLoader, SampleLoader>();
        Management.Plugins[MainSite] = [Plugin("reviews", enabled: true)];
        Start();
        Services.GetRequiredService<FieldEditorRegistry>().Add<HalfEditor>("text");
        Navigation.NavigateTo("content/note/new");
        var app = Render<AdminApp>();

        app.WaitForAssertion(() => app.FindAll(".half-editor").Count.ShouldBe(2));
        var frame = app.FindAll(".half-editor")[0];
        frame.ClassList.ShouldContain("admin-span-6");
        frame.QuerySelector(".fl-field__label .fl-visually-hidden")!.TextContent.ShouldBe(Text("Content.Field.PerLocale"));
        frame.QuerySelector(".fl-field__label svg").ShouldNotBeNull();
        frame.QuerySelector(":scope > .fl-cluster button")!.TextContent.ShouldContain(Text("Content.FieldActions.Menu"));
        var body = app.FindAll(".half-editor")[1];
        body.ClassList.ShouldBe(["fl-field", "half-editor"]);
        body.QuerySelector(".fl-field__label")!.Children.ShouldBeEmpty();
    }

    // Only the cascade sets the parts: an editor reads them and cannot replace them.
    [Fact]
    public void ThePartsAreSetByTheCascadeAlone()
    {
        Start();
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");

        var editor = Render<HalfEditor>(parameters => parameters
            .Add(half => half.Field, new SchemaFieldDescription { Name = "title", Type = "text", Validation = new FieldValidationDescription() })
            .AddCascadingValue(new FieldParts { Class = "admin-span-6", Mark = mark }));

        editor.Find(".half-editor").ClassList.ShouldContain("admin-span-6");
        editor.Find(".fl-field__label > .mark").TextContent.ShouldBe("Mark");
        typeof(FieldEditorBase).GetProperty("Parts", BindingFlags.Instance | BindingFlags.NonPublic)!.SetMethod!.IsPrivate.ShouldBeTrue();
    }

    // An editor of a half, which sees only the Abstractions: a frame of its own with the parts drawn where the core's are.
    private sealed class HalfEditor : FieldEditorBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", Parts?.Class is { Length: > 0 } placed ? "fl-field half-editor " + placed : "fl-field half-editor");
            builder.OpenElement(2, "div");
            builder.AddAttribute(3, "class", "fl-field__label");
            builder.AddContent(4, Label);
            builder.AddContent(5, Parts?.Mark);
            builder.CloseElement();
            builder.AddContent(6, Parts?.Actions);
            builder.CloseElement();
        }
    }

    private sealed class SampleLoader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) => Task.FromResult(typeof(ReviewsAdminPlugin).Assembly);
    }
}
