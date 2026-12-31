using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using ArchUnitNET.Fluent;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using Shouldly;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace FluentCMS.Architecture.Tests;

// The rules of section 3.3 of the admin technical specification. Each runs on the repository and on a project or a type that
// breaks it, so that a rule which no longer sees what it forbids fails too.
public class AdminRulesTests
{
    private const string AdminFolder = "admin/src/";
    private const string HalvesFolder = "admin/src/plugins/";
    private const string Admin = "FluentCMS.Admin";
    private const string AdminAbstractions = "FluentCMS.Admin.Abstractions";
    private const string AdminRichText = "FluentCMS.Admin.RichText";
    private const string AdminApp = "FluentCMS.Admin.App";

    // Core's administration pages, which the app loads lazily: a part of the shell, and no half.
    private const string AdminAdministration = "FluentCMS.Admin.Administration";
    private const string AdminEditor = "FluentCMS.Admin.Editor";

    // The repository's own halves, which every list of halves holds.
    private static readonly string[] RepositoryHalves = ["AiAssist", "ContentTypes", "Mcp", "Media", "MultiSite", "Search", "Webhooks", "Workflows"];
    private const string AdminHosting = "FluentCMS.Admin.Hosting";
    private const string Core = "FluentCMS.Core";
    private const string Client = "FluentCMS.Client";

    // The one user interface library of the admin, a package of its own repository.
    private const string ComponentLibrary = "FluentCMS.Components";

    // What makes an assembly a user interface library: it is built on the component model.
    private const string ComponentModel = "Microsoft.AspNetCore.Components";

    // The assemblies of the framework that are built on the component model and are no library of components.
    private static readonly string[] FrameworkComponentAssemblies =
    [
        ComponentModel, ComponentModel + ".Web", ComponentModel + ".WebAssembly", ComponentModel + ".Forms", ComponentModel + ".Authorization",
    ];

    // A project that is not compiled here, as a half of a template, shows only the ids of its packages, so the libraries are
    // known there by name: each id and the ids below it.
    private static readonly string[] KnownUserInterfaceLibraries =
    [
        "Microsoft.FluentUI.AspNetCore.Components", "Microsoft.AspNetCore.Components.QuickGrid", "MudBlazor", "Radzen.Blazor", "Blazorise",
        "Blazored", "BlazorBootstrap", "BootstrapBlazor", "AntDesign", "MatBlazor", "Havit.Blazor", "Masa.Blazor", "Telerik.UI.for.Blazor",
        "Syncfusion.Blazor", "DevExpress.Blazor",
    ];
    private const string TemplateHalf = "templates/fluentcms-plugin/src/FluentCms-Plugin1.Admin/FluentCms-Plugin1.Admin.csproj";
    private const string TemplateApp = "templates/fluentcms-admin/FluentCms-AdminApp.csproj";

    // The packages of admin/src/ itself; any other project there, or elsewhere, may be a half.
    private static readonly string[] AdminPackages = [Admin, AdminAbstractions, AdminAdministration, AdminEditor, AdminRichText, AdminApp, AdminHosting];

    // A development-only FluentCMS package is left out of the rules only when it is one of these, which run in the compiler.
    private static readonly string[] CompilerPackages = ["FluentCMS.Analyzers", "FluentCMS.Generators"];

    // Spec 3.1: the types that may use JavaScript interop, the document module, the tab's sessionStorage of the sign-in,
    // localStorage for the theme's one key, the copy of the interface culture (A-41), the column names of the lists, the
    // messages of the preview frame (A-29), the return to the window that reads the review queue again (#4219), and the download, the
    // key and the focus of the type builder (#4314). The
    // component library's script is the library's own, and no type of the admin calls it. Each type with the one assembly it is in, so that a type moved to another assembly fails the rule below.
    private static readonly (string Type, string Assembly)[] InteropTypesByAssembly =
    [
        ("FluentCMS.Admin.Interop.ColumnStorageInterop", Admin),
        ("FluentCMS.Admin.Interop.CultureStorageInterop", Admin),
        ("FluentCMS.Admin.Interop.DocumentInterop", Admin),
        ("FluentCMS.Admin.Interop.PreviewInterop", Admin),
        ("FluentCMS.Admin.Interop.SessionStorageInterop", Admin),
        ("FluentCMS.Admin.Interop.TabChannelInterop", Admin),
        ("FluentCMS.Admin.Interop.ThemeStorageInterop", Admin),
        ("FluentCMS.Admin.RichText.RichTextFieldEditor", AdminRichText),
        ("FluentCMS.Plugins.ContentTypes.Admin.TypesInterop", HalfName("ContentTypes")),
        ("FluentCMS.Plugins.Workflows.Admin.WindowInterop", HalfName("Workflows")),
    ];

    private static readonly string[] InteropTypes = [.. InteropTypesByAssembly.Select(listed => listed.Type)];

    private static readonly string[] InteropNamespaces = ["Microsoft.JSInterop", "System.Runtime.InteropServices.JavaScript"];

    private static readonly Lazy<Assembly[]> browserAssemblies = new(() => [.. BrowserAssemblies().Select(Assembly.LoadFrom)]);

    private static readonly Lazy<ArchUnitNET.Domain.Architecture> browser = new(
        () => new ArchLoader().LoadAssemblies(browserAssemblies.Value).Build());

    private static readonly Lazy<ArchUnitNET.Domain.Architecture> careless = new(
        () => new ArchLoader().LoadAssemblies(typeof(CarelessInterop).Assembly).Build());

    // Decision 4: what runs in the browser references no server package, through another project either. FluentCMS.Client,
    // which references nothing, may be reused (AQ5).
    [Fact]
    public void NoAdminAssemblyThatRunsInTheBrowserReferencesAServerPackage()
    {
        BrowserReferencesToServerPackages(ProjectFile.RepositoryProjects).ShouldBeEmpty();

        var careless = ProjectFile.FromXml(AdminFolder + "FluentCMS.Admin.Careless/FluentCMS.Admin.Careless.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../../../src/FluentCMS.Sdk/FluentCMS.Sdk.csproj" />
                <ProjectReference Include="../FluentCMS.Admin.Hosting/FluentCMS.Admin.Hosting.csproj" />
                <PackageReference Include="FluentCMS.Data.Sqlite" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);

        BrowserReferencesToServerPackages(With(careless)).ShouldBe(
            [
                "FluentCMS.Admin.Careless references FluentCMS.Sdk",
                "FluentCMS.Admin.Careless references FluentCMS.Admin.Hosting",
                "FluentCMS.Admin.Careless references FluentCMS.Core",
                "FluentCMS.Admin.Careless references FluentCMS.Plugins.Abstractions",
                "FluentCMS.Admin.Careless references FluentCMS.Data.Sqlite",
            ],
            ignoreOrder: true);

        // A half outside admin/src/ that builds on its server half.
        var half = ProjectFile.FromXml("samples/Reviews.Admin/Reviews.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../Reviews/Reviews.csproj" />
              </ItemGroup>
            </Project>
            """);
        var server = ProjectFile.FromXml("samples/Reviews/Reviews.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="../../src/FluentCMS.Sdk/FluentCMS.Sdk.csproj" />
              </ItemGroup>
            </Project>
            """);

        BrowserReferencesToServerPackages(With(half, server)).ShouldBe(["Reviews.Admin references FluentCMS.Sdk"]);
    }

    // The same rule on the compiled assemblies, which also hold what a project file does not show: a <Reference> with a HintPath,
    // or a reference added by a Directory.Build.props or .targets file.
    [Fact]
    public void NoAdminAssemblyThatRunsInTheBrowserIsCompiledAgainstAServerPackage()
    {
        browserAssemblies.Value.Select(assembly => assembly.GetName().Name).ShouldContain(Admin);
        browserAssemblies.Value.SelectMany(ServerReferences).ShouldBeEmpty();

        ServerReferences(typeof(AdminRulesTests).Assembly).ShouldContain($"FluentCMS.Architecture.Tests references {Core}");
    }

    // A half builds on the contract and the component library alone, never on the shell.
    [Fact]
    public void AnAdminHalfReferencesTheAdminAbstractionsAndTheComponentLibraryOnly()
    {
        HalfViolations(ProjectFile.RepositoryProjects).ShouldBeEmpty();

        var careless = ProjectFile.FromXml(HalvesFolder + "FluentCMS.Plugins.Reviews.Admin/FluentCMS.Plugins.Reviews.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../../FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj" />
                <PackageReference Include="FluentCMS.Components" />
                <ProjectReference Include="../../FluentCMS.Admin/FluentCMS.Admin.csproj" />
              </ItemGroup>
            </Project>
            """);

        // The shell reached through a project of another name.
        var indirect = ProjectFile.FromXml("samples/Ratings.Admin/Ratings.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../Ratings.Shared/Ratings.Shared.csproj" />
              </ItemGroup>
            </Project>
            """);
        var shared = ProjectFile.FromXml("samples/Ratings.Shared/Ratings.Shared.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../../admin/src/FluentCMS.Admin/FluentCMS.Admin.csproj" />
              </ItemGroup>
            </Project>
            """);

        HalfViolations(With(careless, indirect, shared)).ShouldBe(
            ["FluentCMS.Plugins.Reviews.Admin references FluentCMS.Admin", "Ratings.Admin references FluentCMS.Admin"],
            ignoreOrder: true);
    }

    // Spec 6.2: the admin half of the fluentcms-plugin template is found as a half, and among the FluentCMS packages it
    // references the contract and the component library only, and no project, so never its server half.
    [Fact]
    public void ThePluginTemplatesAdminHalfReferencesTheAdminAbstractionsAndTheComponentLibraryOnly()
    {
        var half = ProjectFile.Load(TemplateHalf);

        Halves(ProjectFile.RepositoryProjects).Select(project => project.Location).ShouldContain(TemplateHalf);
        half.ProjectReferences.ShouldBeEmpty();
        half.PackageReferences.Select(package => package.Name).Where(name => name.StartsWith("FluentCMS.", StringComparison.Ordinal))
            .ShouldBe([AdminAbstractions, ComponentLibrary], ignoreOrder: true);
    }

    // Spec 3.3: an admin assembly, the projects of admin/src/ that run in the browser and the halves wherever they are,
    // references no user interface library but FluentCMS.Components. On the project files a library is known by the id of its
    // package, through any project of the repository; the rule below reads the compiled assemblies, where it is known by
    // what it is built on.
    [Fact]
    public void AnAdminAssemblyReferencesNoUserInterfaceLibraryButTheComponentLibrary()
    {
        LibraryReferences(ProjectFile.RepositoryProjects).ShouldBeEmpty();
        BrowserProjects(ProjectFile.RepositoryProjects).Count(project => DirectReferences(project).Contains(ComponentLibrary)).ShouldBeGreaterThan(1);

        var half = ProjectFile.FromXml(HalvesFolder + "FluentCMS.Plugins.Reviews.Admin/FluentCMS.Plugins.Reviews.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../../FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj" />
                <PackageReference Include="FluentCMS.Components" />
                <PackageReference Include="MudBlazor" />
              </ItemGroup>
            </Project>
            """);
        var indirect = ProjectFile.FromXml("samples/Ratings.Admin/Ratings.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../../admin/src/FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj" />
                <ProjectReference Include="../Ratings.Shared/Ratings.Shared.csproj" />
              </ItemGroup>
            </Project>
            """);
        var shared = ProjectFile.FromXml("samples/Ratings.Shared/Ratings.Shared.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <PackageReference Include="Microsoft.FluentUI.AspNetCore.Components" />
              </ItemGroup>
            </Project>
            """);
        var shell = ProjectFile.FromXml(AdminFolder + "FluentCMS.Admin/FluentCMS.Admin.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj" />
                <PackageReference Include="FluentCMS.Components" />
                <PackageReference Include="Microsoft.FluentUI.AspNetCore.Components.Icons" />
              </ItemGroup>
            </Project>
            """);

        LibraryReferences(With(half, indirect, shared, shell)).ShouldBe(
            [
                "FluentCMS.Plugins.Reviews.Admin references MudBlazor",
                "Ratings.Admin references Microsoft.FluentUI.AspNetCore.Components",
                "FluentCMS.Admin references Microsoft.FluentUI.AspNetCore.Components.Icons",
                "FluentCMS.Admin.Administration references Microsoft.FluentUI.AspNetCore.Components.Icons",
                "FluentCMS.Admin.Editor references Microsoft.FluentUI.AspNetCore.Components.Icons",
                "FluentCMS.Admin.App references Microsoft.FluentUI.AspNetCore.Components.Icons",
            ],
            ignoreOrder: true);
    }

    // The same on the compiled assemblies, where a library needs no name: an assembly an admin assembly references is a user
    // interface library when it is built on the component model and is neither the framework's, nor the admin's own, nor
    // FluentCMS.Components.
    [Fact]
    public void AnAdminAssemblyIsCompiledAgainstNoUserInterfaceLibraryButTheComponentLibrary()
    {
        var own = BrowserProjects(ProjectFile.RepositoryProjects).Select(project => project.Name).ToArray();
        browserAssemblies.Value.Select(assembly => assembly.GetName().Name).ShouldContain(Admin);

        browserAssemblies.Value.SelectMany(assembly => UserInterfaceLibraries(assembly, [.. own, ComponentLibrary])).ShouldBeEmpty();

        // Without its exemption the rule finds the component library, and only it.
        var found = browserAssemblies.Value.SelectMany(assembly => UserInterfaceLibraries(assembly, own)).ToList();
        found.ShouldContain($"{Admin} references {ComponentLibrary}");
        found.ShouldAllBe(reference => reference.EndsWith($" references {ComponentLibrary}", StringComparison.Ordinal));

        // An assembly is taken for a library by what it is built on, whatever its name: the shell, once it does not count as
        // the admin's own.
        var app = browserAssemblies.Value.Single(assembly => assembly.GetName().Name == AdminApp);
        UserInterfaceLibraries(app, [ComponentLibrary]).ShouldContain($"{AdminApp} references {Admin}");
    }

    // A half is found by its folder, by its name and by what it references, so that one outside admin/src/plugins/, in a sample
    // or a template, or one placed directly under admin/src/, is held to the rules too.
    [Fact]
    public void AnAdminHalfIsFoundByItsFolderItsNameOrItsReferences()
    {
        var byFolder = ProjectFile.FromXml(HalvesFolder + "Reviews/Reviews.csproj", "<Project />");
        var byName = ProjectFile.FromXml("samples/Reviews.Admin/Reviews.Admin.csproj", "<Project />");
        var byNameInAdmin = ProjectFile.FromXml(AdminFolder + "FluentCMS.Plugins.Reviews.Admin/FluentCMS.Plugins.Reviews.Admin.csproj", "<Project />");
        var byReference = ProjectFile.FromXml("samples/Reviews.Pages/Reviews.Pages.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <PackageReference Include="FluentCMS.Admin.Abstractions" />
              </ItemGroup>
            </Project>
            """);
        var byReferenceInAdmin = ProjectFile.FromXml(AdminFolder + "Reviews.Pages/Reviews.Pages.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj" />
              </ItemGroup>
            </Project>
            """);
        var server = ProjectFile.FromXml("samples/Reviews/Reviews.csproj", "<Project />");

        Halves([.. ProjectFile.RepositoryProjects, byFolder, byName, byNameInAdmin, byReference, byReferenceInAdmin, server])
            .Select(half => half.Location)
            .ShouldBe([TemplateHalf, .. RepositoryHalves.Select(HalfProject), byFolder.Location, byName.Location, byNameInAdmin.Location, byReference.Location, byReferenceInAdmin.Location], ignoreOrder: true);

        // Placed directly under admin/src/, a half that uses the shell and another library still breaks the rules.
        var careless = ProjectFile.FromXml(byNameInAdmin.Location, """
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <ItemGroup>
                <ProjectReference Include="../FluentCMS.Admin/FluentCMS.Admin.csproj" />
                <PackageReference Include="Microsoft.FluentUI.AspNetCore.Components" />
              </ItemGroup>
            </Project>
            """);

        HalfViolations(With(careless)).ShouldBe(["FluentCMS.Plugins.Reviews.Admin references FluentCMS.Admin"]);
        LibraryReferences(With(careless)).ShouldBe(["FluentCMS.Plugins.Reviews.Admin references Microsoft.FluentUI.AspNetCore.Components"]);
    }

    // Spec 2.8: the contract depends on Microsoft.AspNetCore.Components.Web and the Microsoft.Extensions.* abstractions only.
    [Fact]
    public void TheAdminAbstractionsReferenceNoImplementationPackage()
    {
        AbstractionsViolations(ProjectFile.RepositoryProjects).ShouldBeEmpty();

        var careless = ProjectFile.FromXml(AdminFolder + "FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.PublicApiAnalyzers" PrivateAssets="all" />
                <PackageReference Include="Microsoft.AspNetCore.Components.Web" />
                <PackageReference Include="Microsoft.Extensions.Http" />
                <ProjectReference Include="../FluentCMS.Admin/FluentCMS.Admin.csproj" />
              </ItemGroup>
            </Project>
            """);

        AbstractionsViolations(With(careless)).ShouldBe(
            [
                "FluentCMS.Admin.Abstractions references project FluentCMS.Admin",
                "FluentCMS.Admin.Abstractions references package Microsoft.Extensions.Http",
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void TheHostingPackageIsTheOnlyAdminPackageThatReferencesCore()
    {
        AdminProjectsReachingCore(ProjectFile.RepositoryProjects).ShouldBe([AdminHosting]);

        // Every admin project builds on the contract, so a reference from it reaches them all, the template's half too.
        var careless = ProjectFile.FromXml(AdminFolder + "FluentCMS.Admin.Abstractions/FluentCMS.Admin.Abstractions.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="../../../src/FluentCMS.Core/FluentCMS.Core.csproj" />
              </ItemGroup>
            </Project>
            """);

        AdminProjectsReachingCore(With(careless)).ShouldBe(
            [AdminHosting, Admin, AdminAbstractions, AdminAdministration, AdminEditor, AdminApp, AdminRichText, .. RepositoryHalves.Select(HalfName), "FluentCms-Plugin1.Admin"],
            ignoreOrder: true);

        // That no assembly of the browser references the hosting package is checked by the first rule, which does not count
        // the hosting package as one.
        BrowserProjects(ProjectFile.RepositoryProjects).Select(project => project.Name).ShouldNotContain(AdminHosting);
    }

    // Spec 3.1: a type injects or takes IJSRuntime, an IJSObjectReference, the in-process runtime or the [JSImport] host only if
    // it is on the list. A component's @inject compiles to an [Inject] property, which the scan of the assembly sees.
    [Fact]
    public void OnlyTheAllowListedTypesUseJavaScriptInterop()
    {
        InteropRule(InteropTypes).Check(browser.Value);

        // Without the list the rule finds the listed type, and only it with its nested types, such as DocumentInterop+FocusOpener.
        var listed = Violators(InteropRule([]), browser.Value);
        listed.ShouldContain(InteropTypes[0]);
        listed.ShouldAllBe(type => InteropTypes.Any(name => type == name || type.StartsWith(name + "+", StringComparison.Ordinal)));

        Violators(InteropRule(InteropTypes), careless.Value).ShouldBe(
            [typeof(CarelessInterop).FullName!, typeof(CarelessComponent).FullName!, typeof(CarelessModule).FullName!, typeof(CarelessHost).FullName!],
            ignoreOrder: true);
    }

    [Fact]
    public void EachAllowListedInteropTypeIsInTheOneAssemblyTheListNames()
    {
        foreach (var (name, assembly) in InteropTypesByAssembly)
        {
            var type = browser.Value.Types.SingleOrDefault(type => type.FullName == name);
            type.ShouldNotBeNull($"{name} is on the interop list but is not a type of the admin.");
            type.Assembly.Name.Split(',')[0].ShouldBe(assembly, $"{name} is listed in {assembly}.");
        }

        // The shell, the rich text editor, the content types half and the workflows half.
        InteropTypesByAssembly.Select(listed => listed.Assembly).Distinct().ShouldBe([Admin, AdminRichText, HalfName("ContentTypes"), HalfName("Workflows")], ignoreOrder: true);
    }

    // Spec 2.6: the administration pages and the entry form are parts of the shell that load lazily, so the shell does not
    // reference their assemblies, which would put them in the first download, and the app that references them lists them as
    // lazy, as each half.
    [Fact]
    public void TheAdministrationPagesAndTheHalvesAreLazyInTheApp()
    {
        var app = ProjectFile.Load(AdminFolder + $"{AdminApp}/{AdminApp}.csproj");
        string[] lazy = [AdminAdministration, AdminEditor, AdminRichText, .. RepositoryHalves.Select(HalfName)];

        app.ProjectReferences.ShouldBe([Admin, .. lazy], ignoreOrder: true);
        LazyAssemblies(AdminFolder + $"{AdminApp}/{AdminApp}.csproj").ShouldBe([.. lazy.Select(name => name + ".wasm")], ignoreOrder: true);

        Reachable(ProjectFile.RepositoryProjects.Single(project => project.Name == Admin), ProjectFile.RepositoryProjects).ShouldNotContain(AdminAdministration);
        Reachable(ProjectFile.RepositoryProjects.Single(project => project.Name == Admin), ProjectFile.RepositoryProjects).ShouldNotContain(AdminEditor);
        ProjectFile.Load(AdminFolder + $"{AdminAdministration}/{AdminAdministration}.csproj").ProjectReferences.ShouldBe([Admin]);
        ProjectFile.Load(AdminFolder + $"{AdminEditor}/{AdminEditor}.csproj").ProjectReferences.ShouldBe([Admin]);
    }

    // Spec 6.2: the app of the fluentcms-admin template is FluentCMS.Admin.App made of packages, so a half, a property of the
    // publish or a file beside index.html added to the one and not the other fails here.
    [Fact]
    public void TheAdminTemplatesAppReferencesAsPackagesWhatTheAdminAppReferences()
    {
        var app = AdminFolder + $"{AdminApp}/{AdminApp}.csproj";
        var template = ProjectFile.Load(TemplateApp);

        template.ProjectReferences.ShouldBeEmpty();
        template.PackageReferences.Select(package => package.Name).ShouldBe(ProjectFile.Load(app).ProjectReferences, ignoreOrder: true);
        LazyAssemblies(TemplateApp).ShouldBe(LazyAssemblies(app), ignoreOrder: true);
        Halves(ProjectFile.RepositoryProjects).Select(project => project.Location).ShouldNotContain(TemplateApp);

        var templateProperties = Properties(TemplateApp);
        foreach (var (name, value) in Properties(app))
        {
            templateProperties.ShouldContainKeyAndValue(name, value, $"the template's app sets {name} as {AdminApp} does");
        }

        Project(TemplateApp).Descendants("Content").Select(item => (string?)item.Attribute("Link"))
            .ShouldBe(Project(app).Descendants("Content").Select(item => (string?)item.Attribute("Link")), ignoreOrder: true);
    }

    // An admin project or half under admin/src/ that the test project does not reference would escape the scans of the
    // assemblies. A half of a template or a sample, built from packages, is held to the project rules only.
    [Fact]
    public void EveryAdminAssemblyThatRunsInTheBrowserIsScanned()
    {
        BrowserProjects(ProjectFile.RepositoryProjects)
            .Where(project => project.Location.StartsWith(AdminFolder, StringComparison.Ordinal))
            .Where(project => !File.Exists(Path.Combine(AppContext.BaseDirectory, project.Name + ".dll")))
            .Select(project => project.Name)
            .ShouldBeEmpty();
    }

    // Text before a component's first comment, directive or element compiles as markup and shows on the page, as four
    // lines of code pasted above the header of EntrySchedule.razor did on every content form.
    [Fact]
    public void EveryAdminComponentBeginsWithACommentADirectiveOrAnElement()
    {
        var root = ProjectFile.FindRepositoryRoot();
        var components = Directory.EnumerateFiles(Path.Combine(root, AdminFolder), "*.razor", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .ToList();

        components.Count.ShouldBeGreaterThan(10);
        components.Where(path => File.ReadAllText(path).TrimStart() is not ['@' or '<', ..])
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ShouldBeEmpty();
    }

    private static string HalfName(string plugin) => $"FluentCMS.Plugins.{plugin}.Admin";

    private static string HalfProject(string plugin) => $"{HalvesFolder}{HalfName(plugin)}/{HalfName(plugin)}.csproj";

    private static System.Xml.Linq.XDocument Project(string location) =>
        System.Xml.Linq.XDocument.Load(Path.Combine(ProjectFile.FindRepositoryRoot(), location));

    private static List<string> LazyAssemblies(string location) =>
        [.. Project(location).Descendants("BlazorWebAssemblyLazyLoad").Select(item => (string)item.Attribute("Include")!)];

    private static Dictionary<string, string> Properties(string location) =>
        Project(location).Descendants("PropertyGroup").SelectMany(group => group.Elements()).ToDictionary(property => property.Name.LocalName, property => property.Value.Trim(), StringComparer.Ordinal);

    private static IEnumerable<string> BrowserAssemblies() =>
        BrowserProjects(ProjectFile.RepositoryProjects).Select(project => Path.Combine(AppContext.BaseDirectory, project.Name + ".dll")).Where(File.Exists);

    private static IEnumerable<string> ServerReferences(Assembly assembly)
    {
        var allowed = BrowserProjects(ProjectFile.RepositoryProjects).Select(project => project.Name).Append(Client).Append(ComponentLibrary).ToHashSet(StringComparer.Ordinal);

        return assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name.StartsWith("FluentCMS.", StringComparison.Ordinal) && !allowed.Contains(name))
            .Select(name => $"{assembly.GetName().Name} references {name}");
    }

    private static TypesShouldConjunction InteropRule(string[] allowed)
    {
        var rule = Types().That().FollowCustomPredicate(
                type => !allowed.Any(name => type.FullName == name || type.FullName.StartsWith(name + "+", StringComparison.Ordinal)),
                "are not on the interop list of spec 3.1")
            .Should().NotDependOnAnyTypesThat().ResideInNamespaceOrBelow(InteropNamespaces[0]);

        foreach (var name in InteropNamespaces.Skip(1))
        {
            rule = rule.AndShould().NotDependOnAnyTypesThat().ResideInNamespaceOrBelow(name);
        }

        return rule;
    }

    // The assemblies beside the given one that it references and that are built on the component model, the allowed and the
    // framework's aside. A reference with no file beside it is a part of the shared framework, which holds no such library.
    private static IEnumerable<string> UserInterfaceLibraries(Assembly assembly, string[] allowed)
    {
        var folder = Path.GetDirectoryName(assembly.Location)!;

        return assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => !allowed.Contains(name, StringComparer.Ordinal) && !FrameworkComponentAssemblies.Contains(name, StringComparer.Ordinal))
            .Where(name => File.Exists(Path.Combine(folder, name + ".dll")) && References(Path.Combine(folder, name + ".dll")).Contains(ComponentModel))
            .Select(name => $"{assembly.GetName().Name} references {name}");
    }

    private static List<string> References(string assemblyFile)
    {
        using var file = new PEReader(File.OpenRead(assemblyFile));
        var metadata = file.GetMetadataReader();

        return [.. metadata.AssemblyReferences.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))];
    }

    private static List<string> Violators(TypesShouldConjunction rule, ArchUnitNET.Domain.Architecture architecture) =>
        [.. rule.Evaluate(architecture).Where(result => !result.Passed).Select(result => result.EvaluatedObjectIdentifier.Identifier).Distinct()];

    // Every project under admin/src/ but the hosting package, which runs in the ASP.NET Core host, and every half found elsewhere.
    private static List<ProjectFile> BrowserProjects(IReadOnlyList<ProjectFile> projects) =>
        [.. projects.Where(project => project.Location.StartsWith(AdminFolder, StringComparison.Ordinal) && project.Name != AdminHosting)
            .Union(Halves(projects))];

    private static List<ProjectFile> Halves(IReadOnlyList<ProjectFile> projects) =>
        [.. projects.Where(project => project.Location.StartsWith(HalvesFolder, StringComparison.Ordinal)
            || (!IsAdminPackage(project) && (project.Name.EndsWith(".Admin", StringComparison.Ordinal)
                || DirectReferences(project).Contains(AdminAbstractions))))];

    private static bool IsAdminPackage(ProjectFile project) => AdminPackages.Contains(project.Name, StringComparer.Ordinal);

    private static List<string> BrowserReferencesToServerPackages(IReadOnlyList<ProjectFile> projects)
    {
        var browserProjects = BrowserProjects(projects);
        var browserNames = browserProjects.Select(project => project.Name).ToHashSet(StringComparer.Ordinal);

        return [.. browserProjects.SelectMany(project => Reachable(project, projects)
            .Where(reference => reference.StartsWith("FluentCMS.", StringComparison.Ordinal) && !browserNames.Contains(reference) && reference is not (Client or ComponentLibrary))
            .Select(reference => $"{project.Name} references {reference}"))];
    }

    // What a half reaches other than the contract and the component library.
    private static List<string> HalfViolations(IReadOnlyList<ProjectFile> projects) =>
        [.. Halves(projects).SelectMany(half => Reachable(half, projects, [AdminAbstractions, ComponentLibrary])
            .Where(reference => reference.StartsWith("FluentCMS.", StringComparison.Ordinal))
            .Select(reference => $"{half.Name} references {reference}"))];

    // A package of a known user interface library that a browser project reaches, through any project.
    private static List<string> LibraryReferences(IReadOnlyList<ProjectFile> projects) =>
        [.. BrowserProjects(projects).SelectMany(project => Reachable(project, projects)
            .Where(reference => KnownUserInterfaceLibraries.Any(id => reference == id || reference.StartsWith(id + ".", StringComparison.Ordinal)))
            .Select(reference => $"{project.Name} references {reference}"))];

    private static List<string> AbstractionsViolations(IReadOnlyList<ProjectFile> projects)
    {
        var abstractions = projects.Single(project => project.Name == AdminAbstractions);

        return [.. abstractions.ProjectReferences
            .Select(reference => $"{AdminAbstractions} references project {reference}")
            .Concat(abstractions.PackageReferences
                .Where(package => !package.DevelopmentOnly && package.Name != "Microsoft.AspNetCore.Components.Web" && !IsExtensionsAbstractions(package.Name))
                .Select(package => $"{AdminAbstractions} references package {package.Name}"))];
    }

    private static List<string> AdminProjectsReachingCore(IReadOnlyList<ProjectFile> projects)
    {
        var halves = Halves(projects);

        return [.. projects.Where(project => project.Location.StartsWith(AdminFolder, StringComparison.Ordinal) || halves.Contains(project))
            .Where(project => Reachable(project, projects).Contains(Core))
            .Select(project => project.Name)];
    }

    // A development-only package is left out, but a FluentCMS one only when it runs in the compiler: with PrivateAssets="all",
    // FluentCMS.Core is still compiled against.
    private static IEnumerable<string> DirectReferences(ProjectFile project) =>
        project.ProjectReferences.Concat(project.PackageReferences
            .Where(package => !package.DevelopmentOnly
                || (package.Name.StartsWith("FluentCMS.", StringComparison.Ordinal) && !CompilerPackages.Contains(package.Name, StringComparer.Ordinal)))
            .Select(package => package.Name));

    // What a project references, and what the projects of the repository it references do in turn; a package of the repository
    // is its project. A name in `through` is neither counted nor followed.
    private static HashSet<string> Reachable(ProjectFile project, IReadOnlyList<ProjectFile> projects, string[]? through = null)
    {
        var byName = projects.ToDictionary(other => other.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(DirectReferences(project));

        while (pending.TryPop(out var name))
        {
            if (through?.Contains(name, StringComparer.Ordinal) != true && reached.Add(name) && byName.TryGetValue(name, out var referenced))
            {
                foreach (var next in DirectReferences(referenced))
                {
                    pending.Push(next);
                }
            }
        }

        return reached;
    }

    private static List<ProjectFile> With(params ProjectFile[] replacements) =>
        [.. ProjectFile.RepositoryProjects.Where(project => !replacements.Any(replacement => replacement.Name == project.Name)), .. replacements];

    private static bool IsExtensionsAbstractions(string packageName) =>
        packageName.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
        && packageName.EndsWith(".Abstractions", StringComparison.Ordinal);
}
