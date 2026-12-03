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
    [Fact]
    public void TheFormsPartsAreDrawnInTheField()
    {
        Services.AddFluentCmsComponents();
        Services.AddSingleton<IAdminPluginServices>(new NoPlugins());
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        RenderFragment mark = builder => builder.AddMarkupContent(0, "<span class=\"mark\">Mark</span>");
        RenderFragment actions = builder => builder.AddMarkupContent(0, "<div class=\"actions\">Actions</div>");

        var cut = Render<MediaFieldEditor>(parameters => parameters
            .Add(editor => editor.Field, new SchemaFieldDescription
            {
                Name = "cover",
                Type = "media",
                Validation = new FieldValidationDescription(),
                Display = new FieldDisplayDescription { Help = "The image above the story." },
            })
            .AddCascadingValue(new FieldParts { Class = "admin-span-6", Mark = mark, Actions = actions }));

        var field = cut.Find(".fl-field");
        field.ClassList.ShouldBe(["fl-field", "admin-span-6"]);
        field.QuerySelector(":scope > .fl-field__label > .mark").ShouldNotBeNull();
        field.QuerySelector(":scope > .fl-field__help[id] + .actions").ShouldNotBeNull();
    }

    private sealed class NoPlugins : IAdminPluginServices
    {
        public IServiceProvider ProviderOf(Type type) => throw new NotSupportedException();

        public ValueTask<TService?> FindAsync<TService>(CancellationToken cancellationToken = default)
            where TService : class => ValueTask.FromResult<TService?>(null);
    }
}
