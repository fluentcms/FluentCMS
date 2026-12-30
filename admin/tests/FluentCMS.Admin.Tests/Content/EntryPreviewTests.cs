using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Content;
using FluentCMS.Admin.Editor;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Testing;
using FluentCMS.Admin.Tests.Authentication;
using FluentCMS.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Content;

// The preview of A-29 (admin/design/entry-preview.html): no button for a type without a template or without preview origins;
// a pane beside the form at phone width, its token minted only as it opens, the draft's page framed at three widths and the
// published page while there is one; the states loading, failed, no page and refused; a save that tells a ready page to
// refresh and loads a silent one again; the checks of origins, messages and the token that the pane keeps from before the
// rebuild; and the pane and its token kept through the form's read of the same entry (#3470).
public sealed class EntryPreviewTests : ContentFormTestContext
{
    private const string FrontEnd = "https://www.example.com";
    private const string Previewing = """{ "apiBaseUrl": "https://cms.example.com", "previewOrigins": ["https://www.example.com"] }""";

    private readonly BunitJSInterop _preview;
    private readonly JSRuntimeInvocationHandler<bool> _submit;
    private readonly MovableTime _time = new();

    public EntryPreviewTests()
    {
        Services.AddSingleton<TimeProvider>(_time);
        Content.PreviewClock = _time.Now;
        Management.SetTypes(MainSite, Type("post", fields: [Field("title")]));
        _preview = JSInterop.SetupModule(PreviewInterop.ModulePath);
        _preview.SetupModule(invocation => invocation.Identifier == "listen");
        _preview.SetupVoid("post", _ => true).SetVoidResult();
        _submit = _preview.Setup<bool>("submit", _ => true);
        _submit.SetResult(true);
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
        OnRenderer(() => Published(app).Instance.Disabled).ShouldBeTrue();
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
        OnRenderer(() => Published(app).Instance.Disabled).ShouldBeFalse();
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

        app.WaitForAssertion(() => Pane(app).QuerySelector(".fl-empty-state[role='status']")!.TextContent.ShouldBe("Loading the preview…"));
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
        app.Settle();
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

        app.WaitForAssertion(() => OnRenderer(() => _preview.Invocations.Count(call => call.Identifier == "post")).ShouldBe(1));
        var sent = OnRenderer(() => _preview.Invocations.Single(call => call.Identifier == "post"));
        sent.Arguments[1].ShouldBe(FrontEnd);
        JsonNode.Parse((string)sent.Arguments[2]!)!["type"]!.GetValue<string>().ShouldBe("refresh");
        Frame(app).GetAttribute("src").ShouldBe(loaded);
        Content.PreviewMints.ShouldBe(1);

        Post(app, FrontEnd, Message("navigated", url: $"{FrontEnd}/about?x=1"));
        app.WaitForAssertion(() => Pane(app).QuerySelector("p[role='status']")!.TextContent.ShouldBe("Showing www.example.com/about"));
        Pane(app).HasAttribute("data-ready").ShouldBeFalse();
    }

    [Fact]
    public void AMessageOfAnotherOriginProtocolOrVersionIsIgnored()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));

        Post(app, "https://elsewhere.example.com", Message("ready"));
        Post(app, FrontEnd, Message("ready", protocol: "other"));
        Post(app, FrontEnd, Message("ready", version: 3));
        Post(app, FrontEnd, Message("hello"));
        Post(app, FrontEnd, "\"ready\"");
        Post(app, "https://elsewhere.example.com", Message("navigated", url: $"{FrontEnd}/about"));

        Pane(app).HasAttribute("data-ready").ShouldBeFalse();
        Shown(app).ShouldBe($"Showing www.example.com/posts/{id:D}");
    }

    [Fact]
    public void ANavigatedAddressIsShownOnTheFramesOriginOnly()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));

        Post(app, FrontEnd, Message("navigated", url: "https://elsewhere.example.com/about"));
        Post(app, FrontEnd, Message("navigated", url: "javascript:alert(1)"));
        Post(app, FrontEnd, Message("navigated", url: "https://a\u200Db.example/about"));
        Shown(app).ShouldBe($"Showing www.example.com/posts/{id:D}");

        Post(app, FrontEnd, Message("navigated", url: $"{FrontEnd}/about?preview=secret#top"));

        app.WaitForAssertion(() => Shown(app).ShouldBe("Showing www.example.com/about"));
    }

    // A frame of the admin's own origin with scripts and the same origin allowed would reach its sessionStorage.
    [Fact]
    public void APageOfTheAdminsOwnOriginIsRefused()
    {
        Content.Preview = (id, _) => ($"http://localhost/posts/{id:D}?preview={{token}}", null);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}", """{ "apiBaseUrl": "https://cms.example.com", "previewOrigins": ["http://localhost"] }""");

        HeaderButton(app, "Preview").Click();

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain("The preview page is not on an origin the admin may show."));
        Pane(app).QuerySelector("iframe").ShouldBeNull();
    }

    // config.json and the server's templates take ASCII alone, so an internationalized host comes in punycode, as the browser
    // writes the origin of a message; an address in Unicode, which this server does not hand out, is compared in that form too.
    [Fact]
    public void AnInternationalizedHostIsMatchedInItsAsciiForm()
    {
        Content.Preview = (id, _) => ($"https://bücher.example/posts/{id:D}?preview={{token}}", null);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}", """{ "apiBaseUrl": "https://cms.example.com", "previewOrigins": ["https://xn--bcher-kva.example"] }"""));

        Post(app, "https://xn--bcher-kva.example", Message("ready"));

        app.WaitForAssertion(() => Pane(app).GetAttribute("data-ready").ShouldBe("true"));
        Post(app, "https://xn--bcher-kva.example", Message("navigated", url: "https://xn--bcher-kva.example/about"));
        app.WaitForAssertion(() => Shown(app).ShouldBe("Showing xn--bcher-kva.example/about"));
    }

    [Fact]
    public void ATokenATemplatePutsInThePathIsNotShown()
    {
        Content.Preview = (id, _) => ($"{FrontEnd}/preview/{{token}}/posts/{id:D}", null);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/preview/token-1/posts/{id:D}");
        Shown(app).ShouldBe($"Showing www.example.com/preview/…/posts/{id:D}");

        Post(app, FrontEnd, Message("navigated", url: $"{FrontEnd}/preview/token-1/about"));

        app.WaitForAssertion(() => Shown(app).ShouldBe("Showing www.example.com/preview/…/about"));
    }

    // The form may keep its reference to a closed pane, which then holds no token or address of it.
    [Fact]
    public async Task AClosedPaneLetsGoOfItsTokenAndAddress()
    {
        Start(Previewing);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var pane = Render<EntryPreview>(parameters => parameters.Add(p => p.Type, "post").Add(p => p.EntryId, id).Add(p => p.Version, 1));
        pane.WaitForAssertion(() => pane.Find("iframe"));
        var instance = pane.Instance;

        await DisposeComponentsAsync();

        foreach (var name in (string[])["answer", "answerDeadline", "frameUrl", "frameToken", "frameDeadline"])
        {
            OnRenderer(() => typeof(EntryPreview).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(instance)).ShouldBeNull(name);
        }
    }

    // The Reload of a conflict reads the same entry, site and locale again: the pane stays through the read with its page and
    // its token, and the newer draft is refreshed in the ready page without a mint.
    [Fact]
    public async Task TheReloadOfAConflictKeepsThePaneAndItsToken()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        Post(app, FrontEnd, Message("ready"));
        app.WaitForAssertion(() => Pane(app).GetAttribute("data-ready").ShouldBe("true"));
        Conflict(app, id);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains($"/content/post/{id:D}?", StringComparison.Ordinal) ? held.Task : null;

        app.Settle();
        ReloadButton(app).Click();

        app.WaitForAssertion(() => app.Find(".fl-app-shell__page > .fl-empty-state[role='status']"));
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        await app.InvokeAsync(held.SetResult);
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Theirs"));
        app.WaitForAssertion(() => Posted("refresh").Count.ShouldBe(1));
        Posted("refresh").Single()["entry"]!["version"]!.GetValue<int>().ShouldBe(2);
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        Content.PreviewMints.ShouldBe(1);
    }

    // A read that failed keeps the pane, and Try again shows the entry beside it with the token it has; closing the pane then
    // gives focus to the heading, since the toggle is not drawn.
    [Fact]
    public void AFailedReadKeepsThePaneAndItsTokenForTryAgain()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        Conflict(app, id);
        Management.Answer = (method, path) => method == HttpMethod.Get && path == $"content/post/{id:D}" ? Problem(System.Net.HttpStatusCode.InternalServerError, "FCMS1000") : null;

        ReloadButton(app).Click();

        app.WaitForAssertion(() => app.Find("#entry-state").TextContent.ShouldContain("The entry could not be read."));
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        app.Find(".admin-preview > .fl-card[role='alert']").ShouldNotBeNull();
        Management.Answer = null;
        app.Settle();
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Try again").Click();

        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("Theirs"));
        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        HeaderButton(app, "Preview").GetAttribute("aria-pressed").ShouldBe("true");
        Content.PreviewMints.ShouldBe(1);
    }

    [Fact]
    public void ClosingAPaneKeptByAFailedReadFocusesTheHeading()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        Conflict(app, id);
        Management.Answer = (method, path) => method == HttpMethod.Get && path == $"content/post/{id:D}" ? Problem(System.Net.HttpStatusCode.InternalServerError, "FCMS1000") : null;
        ReloadButton(app).Click();
        app.WaitForAssertion(() => app.Find("#entry-state"));
        var focuses = HeadingFocuses();

        app.Settle();
        Pane(app).QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Close preview").Click();

        app.WaitForAssertion(() => app.FindAll("#preview-pane").ShouldBeEmpty());
        HeadingFocuses().ShouldBe(focuses + 1);
        Management.Answer = null;
        app.Settle();
        app.FindAll("#entry-state button").Single(button => button.TextContent.Trim() == "Try again").Click();
        app.WaitForAssertion(() => HeaderButton(app, "Preview").GetAttribute("aria-pressed").ShouldBe("false"));
        app.FindAll("#preview-pane").ShouldBeEmpty();
    }

    // The pane kept through a read goes as soon as the form loads another entry, before either read answers.
    [Fact]
    public async Task APaneKeptThroughAReadGoesAtOnceForAnotherEntry()
    {
        var (first, second) = (Content.Add("post", new JsonObject { ["title"] = "Hello" }), Content.Add("post", new JsonObject { ["title"] = "World" }));
        var app = Open(Load($"content/post/{first:D}"));
        Conflict(app, first);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path.Contains("/content/post/", StringComparison.Ordinal) && !path.Contains("/preview-token", StringComparison.Ordinal) ? held.Task : null;
        ReloadButton(app).Click();
        app.WaitForAssertion(() => app.Find(".fl-app-shell__page > .fl-empty-state[role='status']"));
        Frame(app);

        Navigation.NavigateTo($"content/post/{second:D}");

        app.WaitForAssertion(() => app.FindAll("#preview-pane").ShouldBeEmpty());
        await app.InvokeAsync(held.SetResult);
        app.WaitForAssertion(() => Input(app, "title").GetAttribute("value").ShouldBe("World"));
        app.FindAll("#preview-pane").ShouldBeEmpty();
        Content.PreviewMints.ShouldBe(1);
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
        OnRenderer(() => _preview.Invocations.Where(call => call.Identifier == "post").ToList()).ShouldBeEmpty();
    }

    [Fact]
    public void ATokenToPostIsPostedOnceIntoEachFrameAndIsInNoAddress()
    {
        Posts(published: true);
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" }, status: "published");
        var app = Open(Load($"content/post/{id:D}"));

        app.WaitForAssertion(() => Submitted().ShouldBe([$"{FrontEnd}/preview?id={id:D}&t=posted|t|token-1"]));
        Frame(app).HasAttribute("src").ShouldBeFalse();
        Shown(app).ShouldBe("Showing www.example.com/preview");
        Pane(app).OuterHtml.ShouldNotContain("token-1");

        // The frame is drawn again at another width, and is the same one.
        Widths(app)[1].Change(EntryPreview.Tablet);
        app.WaitForAssertion(() => Frame(app).ClassList.ShouldContain("admin-preview__frame--tablet"));
        Submitted().Count.ShouldBe(1);

        // The page is silent, so a save loads it again.
        Input(app, "title").Input("Changed");
        Save(app);
        app.WaitForAssertion(() => Submitted().Count.ShouldBe(2));

        app.InvokeAsync(() => Published(app).Instance.ValueChanged.InvokeAsync(true));
        app.WaitForAssertion(() => Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}"));
        Submitted().Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ATokenThatCannotBePostedFailsThePreviewAndReloadTriesAgain(bool throws)
    {
        Posts();
        if (throws)
        {
            _submit.SetException(new Microsoft.JSInterop.JSException("no module"));
        }
        else
        {
            _submit.SetResult(false);
        }

        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Load($"content/post/{id:D}");

        HeaderButton(app, "Preview").Click();

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain("The preview could not be loaded."));
        Pane(app).QuerySelector("iframe").ShouldBeNull();

        _submit.SetResult(true);
        app.Settle();
        Alert(app).QuerySelectorAll("button").Single(button => button.TextContent.Trim() == "Reload").Click();

        app.WaitForAssertion(() => Submitted().Count.ShouldBe(2));
        app.WaitForAssertion(() => Frame(app));
    }

    [Fact]
    public void APostTheAdminsPolicyBlocksNamesTheOriginAndASaveDoesNotRepeatIt()
    {
        Posts();
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));
        app.WaitForAssertion(() => Submitted().Count.ShouldBe(1));

        app.InvokeAsync(() => Target().BlockedAsync());

        app.WaitForAssertion(() => Alert(app).TextContent.ShouldContain(FrontEnd));
        Alert(app).TextContent.ShouldContain("form-action");
        Pane(app).QuerySelector("iframe").ShouldBeNull();
        _time.Advance(TimeSpan.FromSeconds(5));
        Input(app, "title").Input("Changed");
        Save(app);
        app.WaitForAssertion(() => Content.Writes.Count(write => write.Method == HttpMethod.Put).ShouldBe(1));
        app.Settle();
        Pane(app).QuerySelectorAll(".fl-alert").Length.ShouldBe(1);
        Submitted().Count.ShouldBe(1);

        Pane(app).QuerySelectorAll("button").Single(button => button.GetAttribute("aria-label") == "Reload").Click();

        app.WaitForAssertion(() => Submitted().Count.ShouldBe(2));
        app.WaitForAssertion(() => Frame(app));
    }

    // Only a form of the pane is posted to another origin, so a page loaded by its address is not taken away.
    [Fact]
    public async Task ABlockedFormSaysNothingOfAPageLoadedByItsAddress()
    {
        var id = Content.Add("post", new JsonObject { ["title"] = "Hello" });
        var app = Open(Load($"content/post/{id:D}"));

        await app.InvokeAsync(() => Target().BlockedAsync());

        Frame(app).GetAttribute("src").ShouldBe($"{FrontEnd}/posts/{id:D}?preview=token-1");
        Submitted().ShouldBeEmpty();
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
        app.Settle();
        return app;
    }

    private static IRenderedComponent<AdminApp> Open(IRenderedComponent<AdminApp> app)
    {
        HeaderButton(app, "Preview").Click();
        app.WaitForAssertion(() => Frame(app));
        app.Settle();
        return app;
    }

    private PreviewInterop.MessageTarget Target() => OnRenderer(() =>
        _preview.Invocations.Last(call => call.Identifier == "listen").Arguments[1].ShouldBeOfType<Microsoft.JSInterop.DotNetObjectReference<PreviewInterop.MessageTarget>>().Value);

    private void Post(IRenderedComponent<AdminApp> app, string origin, string message) =>
        app.InvokeAsync(() => Target().ReceiveAsync(origin, message)).GetAwaiter().GetResult();

    private static string Message(string type, string protocol = "fluentcms-preview", int version = 1, string? url = null) =>
        new JsonObject { ["protocol"] = protocol, ["version"] = version, ["type"] = type, ["url"] = url }.ToJsonString();

    private void Posts(bool published = false)
    {
        Content.PreviewPostField = "t";
        Content.Preview = (id, _) => ($"{FrontEnd}/preview?id={id:D}&t=posted", published ? $"{FrontEnd}/posts/{id:D}" : null);
    }

    // The forms posted into the frame: the address, the field and its value.
    private List<string> Submitted() => OnRenderer(() => _preview.Invocations.Where(call => call.Identifier == "submit")
        .Select(call => $"{call.Arguments[1]}|{call.Arguments[2]}|{call.Arguments[3]}")
        .ToList());

    // The messages of a type the pane posted to the frame.
    private List<JsonObject> Posted(string type) => OnRenderer(() => _preview.Invocations.Where(call => call.Identifier == "post")
        .Select(call => JsonNode.Parse((string)call.Arguments[2]!)!.AsObject())
        .Where(message => (string?)message["type"] == type)
        .ToList());

    // Another tab's save makes the form's save a 412, whose notice offers to read the entry again.
    private void Conflict(IRenderedComponent<AdminApp> app, Guid id)
    {
        Content.ChangeElsewhere(id, "title", "Theirs");
        Input(app, "title").Input("Mine");
        Save(app);
        app.WaitForAssertion(() => ReloadButton(app));
    }

    private static IElement ReloadButton(IRenderedComponent<AdminApp> app) =>
        app.FindAll(".fl-app-shell__page .fl-alert button").Single(button => button.TextContent.Trim() == "Reload the entry");

    private static string Shown(IRenderedComponent<AdminApp> app) => Pane(app).QuerySelector("p[role='status']")!.TextContent;

    private static IElement Pane(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane");

    private static IElement Frame(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane iframe");

    private static IElement Alert(IRenderedComponent<AdminApp> app) => app.Find("#preview-pane .fl-alert");

    private static List<IElement> Widths(IRenderedComponent<AdminApp> app) => [.. app.FindAll("#preview-pane [role='radiogroup'] input")];

    private static IRenderedComponent<FlSwitch> Published(IRenderedComponent<AdminApp> app) =>
        app.InvokeAsync(() => app.FindComponents<FlSwitch>().Single(toggle => toggle.Instance.Label == "Published page")).GetAwaiter().GetResult();
}
