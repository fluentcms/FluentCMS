using System.Reflection;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The entry form is in FluentCMS.Admin.Editor, which the first form loads (spec 7): a load that fails shows the error state
// with a retry, and the retry draws the form.
public sealed class EntryFormLoadTests : ContentFormTestContext
{
    private readonly FailingLoader loader = new();

    public EntryFormLoadTests()
    {
        Management.SetTypes(MainSite, Type("article", fields: Field("title")));
        Services.AddScoped<IAdminAssemblyLoader>(_ => loader);
    }

    [Fact]
    public void AFormWhoseAssemblyFailsToLoadSaysSoAndTryAgainDrawsIt()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        loader.Failures = 1;
        var app = Load($"content/article/{id:D}");

        app.Find("main h1").TextContent.ShouldBe(Text("Content.Form.EditorFailed"));
        app.Find("[role=alert]").ShouldNotBeNull();
        app.FindComponents<ContentForm>().ShouldBeEmpty();

        app.FindAll("main button").Single(button => button.TextContent.Trim() == Text("Shell.Start.TryAgain")).Click();

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));
        loader.Loads.ShouldBe(2);
    }

    // The page and a side panel may both show the error state: the retry of either draws the form in both.
    [Fact]
    public void TryAgainInOneFormDrawsEveryFormThatFailed()
    {
        var id = Content.Add("article", new JsonObject { ["title"] = "Hello" });
        loader.Failures = 2;
        var app = Load($"content/article/{id:D}");
        app.Find("main h1").TextContent.ShouldBe(Text("Content.Form.EditorFailed"));
        var other = Render<EntryForm>(parameters => parameters.Add(p => p.Type, "article").Add(p => p.Id, id));
        other.WaitForAssertion(() => other.Find("[role=alert]").ShouldNotBeNull());

        app.FindAll("main button").Single(button => button.TextContent.Trim() == Text("Shell.Start.TryAgain")).Click();

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Hello"));
        other.WaitForAssertion(() => other.FindAll("[role=alert]").ShouldBeEmpty());
        loader.Loads.ShouldBe(3);
    }

    // The app trims only the assemblies that opt in, so the form, which the shell finds by name, is kept whole.
    [Fact]
    public void TheAssemblyDoesNotOptInToTrimmingAndTheShellFindsTheFormByName()
    {
        var editor = typeof(ContentForm).Assembly;

        editor.GetName().Name.ShouldBe(EditorAssembly.AssemblyName);
        editor.GetCustomAttributes<AssemblyMetadataAttribute>().ShouldNotContain(metadata => metadata.Key == "IsTrimmable");
        editor.GetType(EditorAssembly.FormName).ShouldBe(typeof(ContentForm));
        typeof(IEntryForm).IsAssignableFrom(typeof(ContentForm)).ShouldBeTrue();
        typeof(AdminApp).Assembly.GetReferencedAssemblies().ShouldNotContain(reference => reference.Name == EditorAssembly.AssemblyName);
    }

    private sealed class FailingLoader : IAdminAssemblyLoader
    {
        public int Failures { get; set; }

        public int Loads { get; private set; }

        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            assemblyName.ShouldBe(EditorAssembly.AssemblyName);
            Loads++;
            if (Failures > 0)
            {
                Failures--;
                return Task.FromException<Assembly>(new InvalidOperationException("The assembly was not found."));
            }

            return Task.FromResult(typeof(ContentForm).Assembly);
        }
    }
}
