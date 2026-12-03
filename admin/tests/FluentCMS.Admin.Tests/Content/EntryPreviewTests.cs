using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The preview of A-29 (admin/design/entry-preview.html): no button for a type without a template or without preview origins;
// a pane beside the form at phone width, its token minted only as it opens, the draft's page framed at three widths and the
// published page while there is one; the states loading, failed, no page and refused; and a save that tells a ready page to
// refresh and loads a silent one again.
public sealed class EntryPreviewTests : ContentFormTestContext
{
    private const string FrontEnd = "https://www.example.com";
    private const string Previewing = """{ "apiBaseUrl": "https://cms.example.com", "previewOrigins": ["https://www.example.com"] }""";

    private readonly BunitJSInterop _preview;
    private readonly MovableTime _time = new();

    public EntryPreviewTests()
    {
        Services.AddSingleton<TimeProvider>(_time);
        Content.PreviewClock = _time.Now;
        Management.SetTypes(MainSite, Type("post", fields: [Field("title")]));
        _preview = JSInterop.SetupModule(PreviewInterop.ModulePath);
        _preview.SetupModule(invocation => invocation.Identifier == "listen");
        _preview.SetupVoid("post", _ => true).SetVoidResult();
        Content.Preview = (id, _) => ($"{FrontEnd}/posts/{id:D}?preview={{token}}", null);
    }

    [Theory]
    [InlineData(Previewing, false)]
    [InlineData(ValidConfiguration, null)]
    public void NoButtonIsShownForATypeWithoutATemplateOrWithoutPreviewOrigins(string configuration, bool? previewable)
    {
        var post = Type("post", fields: [Field("title")]);
        if (previewable is { } value)
        {
            post["previewable"] = value;
        }

        Management.SetTypes(MainSite, post);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });

        var app = Load($"content/post/{id:D}", configuration);

        Controls(app).ShouldNotContain("Preview");
        Content.PreviewMints.ShouldBe(0);
    }

    [Fact]
    public void ThePaneOpensBesideTheFormAtPhoneWidthAndFramesTheDraft()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");
        Controls(app).ShouldContain("Preview");
        HeaderButton(app, "Preview").GetAttribute("aria-pressed").ShouldBe("false");
        Content.PreviewMints.ShouldBe(0);

        Open(app);

        Content.PreviewMints.ShouldBe(1);
        HeaderButton(app, "Preview").GetAttribute("aria-pressed").ShouldBe("true");
        HeaderButton(app, "Preview").GetAttribute("aria-controls").ShouldBe("preview-pane");
        app.Find(".admin-preview").ClassList.ShouldBe(["admin-preview", "admin-preview--phone"]);
        app.Find(".admin-preview > .fl-columns").ShouldNotBeNull();
        Pane(app).Id.ShouldBe("preview-pane");
        Pane(app).QuerySelector("h2, h3")!.TextContent.Trim().ShouldBe("Preview");
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        Frame(app).GetAttribute("title").ShouldBe("Preview of the page");
        Frame(app).GetAttribute("sandbox").ShouldBe("allow-scripts allow-same-origin allow-forms allow-popups");
        Frame(app).ClassList.ShouldBe(["admin-preview__frame", "admin-preview__frame--phone"]);
        Pane(app).QuerySelector("p[role='status']")!.TextContent.ShouldBe($"Showing www.example.com/posts/{id:D}");
        Widths(app).Select(width => width.ParentElement!.TextContent.Trim()).ShouldBe(["Phone (390 pixels)", "Tablet (820 pixels)", "Full width"]);
        Widths(app)[0].HasAttribute("checked").ShouldBeTrue();
        Published(app).Instance.Disabled.ShouldBeTrue();
    }

    [Fact]
    public void TheWidthChangesTheFrameAndTheLayoutAndThePublishedPageIsShownWhileThereIsOne()
    {
        Content.Preview = (id, _) => ($"{FrontEnd}/posts/{id:D}?preview={{token}}", $"{FrontEnd}/posts/{id:D}");
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Open(Load($"content/post/{id:D}"));

        Widths(app)[1].Change(EntryPreview.Tablet);

        app.WaitForAssertion(() => Frame(app).ClassList.ShouldContain("admin-preview__frame--tablet"));
        Pane(app).GetAttribute("data-width").ShouldBe("tablet");
        app.Find(".admin-preview").ClassList.ShouldBe(["admin-preview"]);

        Widths(app)[2].Change(EntryPreview.Full);

        app.WaitForAssertion(() => Frame(app).ClassList.ShouldBe(["admin-preview__frame"]));
        Published(app).Instance.Disabled.ShouldBeFalse();
        app.InvokeAsync(() => Published(app).Instance.ValueChanged.InvokeAsync(true));
        app.WaitForAssertion(() => Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}"));
    }

    [Fact]
    public void ThePaneSaysItIsLoadingUntilTheTokenIsMinted()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.EndsWith("/preview-token", StringComparison.Ordinal) ? held.Task : null;
        var app = Load($"content/post/{id:D}");

        HeaderButton(app, "Preview").Click();

        app.WaitForAssertion(() => Pane(app).QuerySelector("p[role='status']")!.TextContent.ShouldBe("Loading the preview…"));
        Pane(app).QuerySelector("iframe").ShouldBeNull();
        Pane(app).QuerySelector(".admin-preview__frame[aria-hidden='true']").ShouldNotBeNull();

        app.InvokeAsync(held.SetResult);

        app.WaitForAssertion(() => Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1"));
    }

    [Fact]
    public void AFailedMintIsShownAndReloadTriesAgain()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        Content.PreviewUnavailable = true;
        var app = Load($"content/post/{id:D}");

        HeaderButton(app, "Preview").Click();

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain("The preview could not be loaded."));
        Alert(app).ClassList.ShouldContain("fl-alert--danger");
        Pane(app).QuerySelector("iframe").ShouldBeNull();

        Content.PreviewUnavailable = false;
        Alert(app).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Reload").Click();

        app.WaitForAssertion(() => Frame(app));
        Content.PreviewMints.ShouldBe(2);
    }

    [Theory]
    [InlineData(null, "The site has no preview page for this type.")]
    [InlineData("https://elsewhere.example.com", "The preview page is not on an origin the admin may show.")]
    public void APaneWithNoPageOrAPageOfAnotherOriginSaysSoAndASaveMintsNothing(string? origin, string notice)
    {
        Content.Preview = (id, _) => (origin is null ? null : $"{origin}/posts/{id:D}?preview={{token}}", null);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");

        HeaderButton(app, "Preview").Click();

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain(notice));
        Pane(app).QuerySelector("iframe").ShouldBeNull();
        Input(app, "title").Input("Changed");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.Count(write => write.Method == HttpMethod.Put).ShouldBe(1));
        Content.PreviewMints.ShouldBe(1);
        Alert(app).TextContent.ShouldContain(notice);
    }

    [Fact]
    public void AReadyPageIsToldToRefreshAfterASave()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        Post(app, FrontEnd, Message("ready"));
        app.WaitForAssertion(() => Pane(app).GetAttribute("data-ready").ShouldBe("true"));
        var loaded = Frame(app).GetAttribute("src");

        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => _preview.Invocations.Count(call => call.Identifier == "post").ShouldBe(1));
        var sent = _preview.Invocations.Single(call => call.Identifier == "post");
        sent.Arguments[1].ShouldBe(FrontEnd);
        JsonNode.Parse((string)sent.Arguments[2]!)!["type"]!.GetValue<string>().ShouldBe("refresh");
        Frame(app).GetAttribute("src").ShouldBe(loaded);
        Content.PreviewMints.ShouldBe(1);

        Post(app, FrontEnd, Message("navigated", url: $"{FrontEnd}/about?x=1"));
        app.WaitForAssertion(() => Pane(app).QuerySelector("p[role='status']")!.TextContent.ShouldBe("Showing www.example.com/about"));
        Pane(app).HasAttribute("data-ready").ShouldBeFalse();
    }

    [Fact]
    public void ASilentPageIsSaidToBeSoAndLoadedAgainBySave()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));

        _time.Advance(TimeSpan.FromSeconds(5));

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain("This page does not answer the preview, so each save loads it again."));
        var frame = Frame(app);
        Input(app, "title").Input("Changed");
        Save(app);

        app.WaitForAssertion(() => Pane(app).QuerySelectorAll(".fl-alert").ShouldBeEmpty());
        Frame(app).ShouldNotBeSameAs(frame);
        _preview.Invocations.Where(call => call.Identifier == "post").ShouldBeEmpty();
    }

    [Fact]
    public void ClosingThePaneGivesTheFormItsWidthBack()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));

        Pane(app).QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Close preview").Click();

        app.WaitForAssertion(() => app.FindAll("#preview-pane").ShouldBeEmpty());
        app.FindAll(".admin-preview").ShouldBeEmpty();
        HeaderButton(app, "Preview").GetAttribute("aria-pressed").ShouldBe("false");
    }

    private IRenderedComponent<AdminApp> Load(string route, string configuration = Previewing)
    {
        Start(configuration);
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        return app;
    }

    private static IRenderedComponent<AdminApp> Open(IRenderedComponent<AdminApp> app)
    {
        HeaderButton(app, "Preview").Click();
        app.WaitForAssertion(() => Frame(app));
        return app;
    }

    private PreviewInterop.MessageTarget Target() =>
        _preview.Invocations.Last(call => call.Identifier == "listen").Arguments[1].ShouldBeOfType<Microsoft.JSInterop.DotNetObjectReference<PreviewInterop.MessageTarget>>().Value;

    private void Post(IRenderedComponent<AdminApp> app, string origin, string message) =>
        app.InvokeAsync(() => Target().ReceiveAsync(origin, message)).GetAwaiter().GetResult();

    private static string Message(string type, int version = 1, string? url = null) =>
        new JsonObject { ["protocol"] = "fluentcms-preview", ["version"] = version, ["type"] = type, ["url"] = url }.ToJsonString();

    private static IElement Pane(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane");

    private static IElement Frame(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane iframe");

    private static IElement Alert(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane .fl-alert");

    private static List<IElement> Widths(IRenderedComponent<AdminApp> app) => [.. app.FindAll("#preview-pane [role='radiogroup'] input")];

    private static IRenderedComponent<FlSwitch> Published(IRenderedComponent<AdminApp> app) =>
        app.FindComponents<FlSwitch>().Single(toggle => toggle.Instance.Label == "Published page");
}
