using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Plugins;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Media.Admin.Tests;

// The media field in a form. The rest of it is checked again once the media library is rebuilt (#3743).
public sealed class MediaFieldEditorTests : MediaTestContext
{
    // The actions stand beside the button that chooses an asset (admin/design/entry.html#cover-actions).
    [Fact]
    public void TheFormsPartsAreDrawnInTheFieldWithTheActionsBesideTheChooseButton()
    {
        var field = RenderField(readOnly: false).Find(".fl-field");

        field.ClassList.ShouldBe(["fl-field", "admin-span-6"]);
        field.QuerySelector(":scope > .fl-field__label > .mark").ShouldNotBeNull();
        field.QuerySelector(":scope > .fl-cluster > button + .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
    }

    // Without the button, the actions follow the help, as in the core editors' frame.
    [Fact]
    public void WithoutTheChooseButtonTheActionsFollowTheHelp()
    {
        var field = RenderField(readOnly: true).Find(".fl-field");

        field.QuerySelector(":scope > .fl-field__help[id] + .actions").ShouldNotBeNull();
        field.QuerySelectorAll(".actions").Length.ShouldBe(1);
    }

    private IRenderedComponent<MediaFieldEditor> RenderField(bool readOnly)
    {
        Services.AddFluentCmsComponents();
        Services.AddSingleton<IAdminPluginServices>(new NoPlugins());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<div class=\"actions\">Actions</div>");
        return Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, new SchemaFieldDescription
            {
                Name = "cover",
                Type = "media",
                Validation = new FieldValidationDescription(),
                Display = new FieldDisplayDescription { Help = "The image above the story." },
            })
            .Add(editor => editor.ReadOnly, readOnly)
            .AddCascadingValue(new FieldParts { Class = "admin-span-6", Mark = mark, Actions = actions }));
    }

    private sealed class NoPlugins : IAdminPluginServices
    {
        public IServiceProvider ProviderOf(Type type) => throw new NotSupportedException();

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult<TService?>(null);
    }
}
