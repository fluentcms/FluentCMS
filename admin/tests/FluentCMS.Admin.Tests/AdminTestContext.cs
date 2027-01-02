using System.Globalization;
using Bunit;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Authentication;
using FluentCMS.Admin.Configuration;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Localization;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Admin.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FluentCMS.Admin.Tests;

// The admin's services as AddFluentCmsAdmin registers them, from a valid config.json unless a test starts with another, and
// under the left-to-right pseudo-culture unless a test chooses another or the neutral resources. The tab is signed in unless
// a test runs the sign-in itself, against a fake authorization server and an in-memory sessionStorage, and the shell reads
// a fake Management API.
public abstract class AdminTestContext : BunitContext
{
    public const string ValidConfiguration = """{ "apiBaseUrl": "https://cms.example.com" }""";

    private CultureInfo culture = CultureInfo.GetCultureInfo(PseudoCulture.LeftToRight);
    private bool pseudo = true;
    private bool signInFlow;
    private bool appCulture;
    private string? cultureCopy;
    private bool started;

    protected AdminTestContext()
    {
        // The scripts of the component library do not run under bUnit; the admin's own calls are set up.
        JSInterop.Mode = JSRuntimeMode.Loose;
        Document = JSInterop.SetupModule(DocumentInterop.ModulePath);
        Document.SetupVoid("setLanguage", _ => true).SetVoidResult();
        Document.SetupVoid("setTheme", _ => true).SetVoidResult();
        Document.SetupVoid("setProperty", _ => true).SetVoidResult();
        Document.SetupVoid("focusHeading", _ => true).SetVoidResult();
        Document.SetupVoid("closeDialog", _ => true).SetVoidResult();
        Document.SetupVoid("guardUnload", _ => true).SetVoidResult();
        Document.SetupVoid("passUnload", _ => true).SetVoidResult();
        Document.SetupModule(invocation => invocation.Identifier is "listenForShortcuts" or "listenForHidden");

        // HeadOutlet reads the title the page had before the app started.
        JSInterop.Setup<string>("Blazor._internal.PageTitle.getAndRemoveExistingTitle").SetResult("");
    }

    protected BunitJSInterop Document { get; }

    // A component's state is the renderer's, so a test reads it on the renderer's thread.
    protected T OnRenderer<T>(Func<T> read) => Renderer.Dispatcher.InvokeAsync(read).GetAwaiter().GetResult();

    // The calls that move focus to the page's heading. The renderer records calls while a test reads them, so they are
    // counted on its dispatcher.
    protected int HeadingFocuses() =>
        Renderer.Dispatcher.InvokeAsync(() => Document.Invocations.Count(call => call.Identifier == "focusHeading")).GetAwaiter().GetResult();

    // Shared by the page loads of one tab, which a test makes as contexts of their own.
    internal MemorySessionStorage Storage { get; set; } = new();

    internal BrowserTabs Tabs { get; set; } = new();

    internal FakeAuthority Authority { get; set; } = new();

    internal FakeManagementServer Management { get; set; } = new();

    // A text of FluentCMS.Admin, or else of the entry form, whose own texts are in FluentCMS.Admin.Editor.
    protected string Text(string key, params object[] arguments) =>
        Services.GetRequiredService<IStringLocalizer<AdminResources>>()[key, arguments] is { ResourceNotFound: false } text
            ? text
            : Services.GetRequiredService<IStringLocalizer<FluentCMS.Admin.Editor.EditorResources>>()[key, arguments];

    // Call before Start.
    protected void UseInterfaceCulture(string name) => culture = CultureInfo.GetCultureInfo(name);

    // The resources as they ship, for a test that asserts a text.
    protected void UseNeutralResources() => pseudo = false;

    // Call before Start: the real session, which signs in against Authority.
    protected void UseSignInFlow() => signInFlow = true;

    // Call before Start: the copy of the interface culture the start read from the browser.
    protected void UseCultureCopy(string? copy) => cultureCopy = copy;

    // Call before Start: the user's formats become the process's current culture, as in the browser. A test that calls it runs
    // in the ProcessCulture collection and resets the default culture at its end.
    protected void UseAppCulture() => appCulture = true;

    // A test that registers more after the start passes ready as false and calls Ready itself.
    protected void Start(string json = ValidConfiguration, bool ready = true) => Start(AdminConfigurationReader.Read(json), ready);

    // The component library asks where it runs. It takes the renderer, after which no service registers.
    protected void Ready()
    {
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        Services.GetRequiredService<NavigationManager>().LocationChanged += EndUnseen;
    }

    private TaskCompletionSource? unseen;

    // Lets a navigation that a question held go on, for a test that reads the address or navigates again after
    // it. bUnit tells of its end off the renderer's thread (NavigationEnd), which no wait on a render sees, and where each
    // component that renders is refused, and drops the render the next navigation asks of it meanwhile. So the first listener ends
    // that notification before a component has it.
    protected Task EndUnseenAsync(Action answer) => EndUnseenAsync(answer, ComponentTestSetup.WaitTimeout);

    private protected async Task EndUnseenAsync(Action answer, TimeSpan timeout)
    {
        unseen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            answer();
            await unseen.Task.WaitAsync(timeout, Xunit.TestContext.Current.CancellationToken);
        }
        finally
        {
            unseen = null;
        }
    }

    private void EndUnseen(object? sender, LocationChangedEventArgs args)
    {
        if (unseen is { } ended && !Renderer.Dispatcher.CheckAccess())
        {
            ended.SetResult();
            throw new InvalidOperationException("The navigation ended off the renderer's thread.");
        }
    }

    private protected void Start(AdminStartup startup, bool ready = true)
    {
        if (started)
        {
            throw new InvalidOperationException("The admin's services are registered once.");
        }

        started = true;
        Services.AddAdminStartup(
            startup,
            new InterfaceCulture(culture, copy: cultureCopy),
            new FormatService(culture, TimeZoneInfo.Utc, appCulture ? InterfaceCulture.UseFormats : null));
        if (startup.Configuration is not null)
        {
            Services.Replace(ServiceDescriptor.Scoped<ISessionStorage>(_ => Storage));
            Services.Replace(ServiceDescriptor.Scoped(_ => Tabs.ChannelOf(Storage)));
            Services.Configure<AuthorityOptions>(options => options.PrimaryHandler = () => Authority);
            Services.Configure<ManagementApiOptions>(options => options.PrimaryHandler = () => Management);
            if (!signInFlow)
            {
                Services.Replace(ServiceDescriptor.Scoped<IAdminSession, SignedInTestSession>());
            }
        }

        if (pseudo)
        {
            var resources = new ResourceManagerStringLocalizerFactory(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);
            Services.AddSingleton<IStringLocalizerFactory>(new PseudoStringLocalizerFactory(resources, culture));
        }

        if (ready)
        {
            Ready();
        }
    }
}
