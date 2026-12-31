using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.ApiKeys;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.ApiKeys;

// The keys pages (spec 4.15; admin/design/api-keys-new.html, api-keys-key.html): what a new key sends, the secret shown
// once, hidden until shown and asked for before it is left, the changes of a key and each refusal where it is said.
public sealed class ApiKeysTests : AdminTestContext
{
    private const string Secret = "fcms_dk_SECRETabcdefghijklmnopqrstuvwxyz012345";
    private const string RotatedSecret = "fcms_dk_ROTATEDabcdefghijklmnopqrstuvwxyz0123";
    private static readonly Guid Reader = new("0193a1b2-0000-7000-8000-0000000000b1");
    private static readonly Guid KeyId = new("0193a1b2-0000-7000-8000-00000000c001");

    private JsonObject key = KeyOf(KeyId, "Shop reader");

    public ApiKeysTests()
    {
        UseNeutralResources();
        Management.SetTypes(MainSite, Type("article"));
        Management.Respond = (request, path, body) => Serve(request.Method, path, body);
    }

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public void ANewKeySendsWhatWasFilledAndOpensTheKeyWithItsSecretHiddenUntilShown()
    {
        var app = Open("api-keys/new");

        app.Find("#key-name").Input("  Newsletter ");
        app.Find("input[type=radio][value=preview]").Change("preview");
        app.Find("#key-role").Change(Reader.ToString("D"));
        app.Find("#key-type-article").Change(true);
        app.Find("#key-rate").Change("120");
        app.Find("#key-addresses").Input("203.0.113.0/24\n\n 198.51.100.17 ");
        app.Find("#api-key-form").Submit();

        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith($"/api-keys/{KeyId:D}"));
        var sent = JsonNode.Parse(Bodies(HttpMethod.Post, "api-keys").ShouldHaveSingleItem()!)!;
        sent["name"]!.GetValue<string>().ShouldBe("Newsletter");
        sent["class"]!.GetValue<string>().ShouldBe("preview");
        sent["roleId"]!.GetValue<Guid>().ShouldBe(Reader);
        sent["siteIds"]!.AsArray().Select(site => site!.GetValue<Guid>()).ShouldBe([MainSite]);
        sent["typeNames"]!.AsArray().Select(type => type!.GetValue<string>()).ShouldBe(["article"]);
        sent["rateLimit"]!.GetValue<int>().ShouldBe(120);
        sent["allowedAddresses"]!.AsArray().Select(address => address!.GetValue<string>()).ShouldBe(["203.0.113.0/24", "198.51.100.17"]);
        sent["expiresAt"].ShouldBeNull();

        app.WaitForAssertion(() => app.Find("#key-secret-card h2").TextContent.ShouldBe("Copy the new key"));
        app.Find("#key-secret").GetAttribute("value").ShouldBe(Secret);
        app.Find("#key-secret").HasAttribute("readonly").ShouldBeTrue();
        Toasts(app).ShouldContain("The key Newsletter was created.");

        // The library's script shows the secret and copies it: its mask hides it until Show value is pressed.
        var card = app.Find("#key-secret-card");
        card.QuerySelector(".fl-input__mask").ShouldNotBeNull();
        Button(card, "Show value").GetAttribute("aria-pressed").ShouldBe("false");
        Button(card, "Copy").HasAttribute("data-fl-copy").ShouldBeTrue();
        card.QuerySelectorAll("button").Select(button => button.TextContent.Trim()).Where(text => text.Length > 0).ShouldBe(["Done"]);
    }

    [Fact]
    public void ANameARoleAndASiteAreAskedForBeforeAnythingIsSent()
    {
        var app = Open("api-keys/new");

        app.Find($"#key-site-{MainSite:N}").Change(false);
        app.Find("#api-key-form").Submit();

        app.WaitForAssertion(() => PageAlert(app).ShouldBe("The key was not created. Check the fields marked."));
        FieldError(app, "#key-name").ShouldBe("Enter a name.");
        FieldError(app, "#key-role").ShouldBe("Choose a role.");
        FieldError(app, $"#key-site-{MainSite:N}").ShouldBe("Choose at least one site.");
        Bodies(HttpMethod.Post, "api-keys").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "FCMS0403", null, "Your roles do not let you make this key. It needs apikeys.manage in each site it is bound to, or for the instance when it is bound to none, and every grant of its role as the key is bound.", null)]
    [InlineData(HttpStatusCode.BadRequest, "FCMS3004", "roleId", "The key was not created. Check the fields marked.", "The role no longer exists.")]
    [InlineData(HttpStatusCode.InternalServerError, "FCMS0001", null, "The key could not be created. Try again.", null)]
    public void ARefusedKeyIsNotMadeAndSaysWhy(HttpStatusCode status, string code, string? path, string alert, string? roleError)
    {
        Management.Answer = (method, route) => method == HttpMethod.Post && route == "api-keys" ? Problem(status, code, path) : null;
        var app = Open("api-keys/new");

        Fill(app);
        app.Find("#api-key-form").Submit();

        app.WaitForAssertion(() => PageAlert(app).ShouldBe(alert));
        FieldError(app, "#key-role").ShouldBe(roleError);
        Navigation.Uri.ShouldEndWith("/api-keys/new");
    }

    // A key bound to no site reaches every one, which needs apikeys.manage for the instance.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EverySiteIsOfferedToACallerWhoManagesKeysForTheInstanceOnly(bool forInstance)
    {
        var app = Open("api-keys/new", forInstance);

        app.FindAll("#key-every-site").Count.ShouldBe(forInstance ? 1 : 0);
    }

    // Text typed and not yet left counts, as when Back is pressed straight from the field.
    [Theory]
    [InlineData("#key-name", "Newsletter")]
    [InlineData("#key-addresses", "203.0.113.0/24")]
    [InlineData("#key-rate", "120")]
    public void AFilledNewKeyAsksBeforeItIsLeft(string field, string text)
    {
        var app = Open("api-keys/new");
        app.Find(field).Input(text);

        Navigation.NavigateTo("api-keys");

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-leave-dialog").Instance.Open).ShouldBeTrue());
        OnRenderer(() => Dialog(app, "key-leave-dialog").Instance.Title).ShouldBe("Leave with unsaved changes?");
    }

    // The secret is in no field of the admin once the user left it, after a question, or ended it with Done.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSecretAsksBeforeItIsLeftAndIsHeldByNothingAfterwards(bool leave)
    {
        var app = Created();

        if (leave)
        {
            Navigation.NavigateTo("api-keys");
            app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeTrue());
            OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Title).ShouldBe("Leave this page?");
            app.Settle();
            Button(app, "Stay").Click();
            app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeFalse());
            Navigation.Uri.ShouldEndWith($"/api-keys/{KeyId:D}");

            Navigation.NavigateTo("api-keys");
            app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeTrue());
            app.Settle();
            Button(Dialog(app, "key-secret-leave-dialog").Find("dialog"), "Leave").Click();
            app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/api-keys"));
        }
        else
        {
            app.Settle();
            Button(app, "Done").Click();
            app.WaitForAssertion(() => app.FindAll("#key-secret-card").ShouldBeEmpty());
        }

        Holders(app, Secret).ShouldBeEmpty();
    }

    [Fact]
    public void ARotationSendsItsOverlapAndShowsTheNewSecretOnce()
    {
        var app = OpenKey();

        Button(app, "Rotate…").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-rotate-dialog").Instance.Open).ShouldBeTrue());
        app.Find("#key-overlap").Change("2");
        app.Settle();
        Button(Dialog(app, "key-rotate-dialog").Find("dialog"), "Rotate").Click();

        app.WaitForAssertion(() => app.Find("#key-secret-card h2").TextContent.ShouldBe("Copy the new secret"));
        JsonNode.Parse(Bodies(HttpMethod.Post, $"api-keys/{KeyId:D}/rotate").ShouldHaveSingleItem()!)!["overlapSeconds"]!.GetValue<int>().ShouldBe(7200);
        app.Find("#key-secret").GetAttribute("value").ShouldBe(RotatedSecret);
        app.Find(".fl-page-header__state").TextContent.Trim().ShouldBe("Secret replaced");
        OnRenderer(() => Dialog(app, "key-rotate-dialog").Instance.Open).ShouldBeFalse();
    }

    // An overlap typed and not yet left is the one sent, as when Rotate is pressed straight from the field.
    [Fact]
    public void ARotationSendsAnOverlapTypedAndNotLeft()
    {
        var app = OpenKey();

        Button(app, "Rotate…").Click();
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-rotate-dialog").Instance.Open).ShouldBeTrue());
        app.Find("#key-overlap").Input("3");
        app.Settle();
        Button(Dialog(app, "key-rotate-dialog").Find("dialog"), "Rotate").Click();

        app.WaitForAssertion(() => app.Find("#key-secret-card h2").TextContent.ShouldBe("Copy the new secret"));
        JsonNode.Parse(Bodies(HttpMethod.Post, $"api-keys/{KeyId:D}/rotate").ShouldHaveSingleItem()!)!["overlapSeconds"]!.GetValue<int>().ShouldBe(10800);
    }

    [Fact]
    public void ASecondSecretIsHiddenEvenWhenTheFirstWasShown()
    {
        var app = OpenKey();
        Change(app, "rotate");
        app.WaitForAssertion(() => app.Find("#key-secret-card"));
        var first = OnRenderer(() => app.FindComponent<ApiKeySecretCard>().Instance);

        Change(app, "rotate");

        // The script shows a secret on its own button, so a new card, with a new field, is what hides the next one.
        app.WaitForAssertion(() => Bodies(HttpMethod.Post, $"api-keys/{KeyId:D}/rotate").Length.ShouldBe(2));
        app.WaitForAssertion(() => OnRenderer(() => app.FindComponent<ApiKeySecretCard>().Instance).ShouldNotBeSameAs(first));
        Button(app.Find("#key-secret-card"), "Show value").GetAttribute("aria-pressed").ShouldBe("false");
    }

    [Fact]
    public async Task ACreateOnItsWayAsksBeforeItIsLeftAndStayingKeepsTheSecret()
    {
        var held = Hold("/api/management/v1/api-keys");
        var app = Open("api-keys/new");
        Fill(app);
        app.Find("#api-key-form").Submit();

        await app.InvokeAsync(() => Navigation.NavigateTo("api-keys"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "key-leave-dialog").Find("dialog"), "Keep editing").Click();
        held.SetResult();
        app.WaitForAssertion(() => app.Find("#key-secret").GetAttribute("value").ShouldBe(Secret));
        Navigation.Uri.ShouldEndWith($"/api-keys/{KeyId:D}");
    }

    [Fact]
    public async Task ARotationOnItsWayAsksBeforeItIsLeftAndStayingKeepsTheSecret()
    {
        var held = Hold($"/api/management/v1/api-keys/{KeyId:D}/rotate");
        var app = OpenKey();
        Change(app, "rotate");

        await app.InvokeAsync(() => Navigation.NavigateTo("api-keys"));

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "key-secret-leave-dialog").Find("dialog"), "Stay").Click();
        held.SetResult();
        app.WaitForAssertion(() => app.Find("#key-secret").GetAttribute("value").ShouldBe(RotatedSecret));
        Navigation.Uri.ShouldEndWith($"/api-keys/{KeyId:D}");
    }

    // After Leave, a create answered late shows nothing: no toast, no secret and no move to the key. The address changes
    // before the router drops the page, so the test waits for the form to be disposed, then for it to mark the answer handled.
    [Fact]
    public async Task ACreateAnsweredAfterLeaveShowsNothing()
    {
        var held = Hold("/api/management/v1/api-keys");
        var app = Open("api-keys/new");
        Fill(app);
        var form = OnRenderer(() => app.FindComponent<ApiKeyForm>().Instance);
        app.Find("#api-key-form").Submit();
        await app.InvokeAsync(() => Navigation.NavigateTo("api-keys"));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "key-leave-dialog").Find("dialog"), "Leave").Click();
        await LeftAsync(app, "api-keys");
        Handled(() => Field<bool>(form, "disposed"));

        held.SetResult();

        Handled(() => Field<bool>(form, "created"));
        app.Settle();
        Navigation.Uri.ShouldEndWith("/api-keys");
        app.FindAll(".fl-toast").ShouldBeEmpty();
        app.FindAll("#key-secret-card").ShouldBeEmpty();
        Holders(app, Secret).ShouldBeEmpty();
    }

    // After Leave, a rotation answered late shows nothing either; the page marks the end of the rotation as it handles it.
    [Fact]
    public async Task ARotationAnsweredAfterLeaveShowsNothing()
    {
        var held = Hold($"/api/management/v1/api-keys/{KeyId:D}/rotate");
        var app = OpenKey();
        var page = OnRenderer(() => app.FindComponent<ApiKeyPage>().Instance);
        Change(app, "rotate");
        Handled(() => Field<bool>(page, "rotating"));
        await app.InvokeAsync(() => Navigation.NavigateTo("api-keys"));
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeTrue());
        app.Settle();
        Button(Dialog(app, "key-secret-leave-dialog").Find("dialog"), "Leave").Click();
        await LeftAsync(app, "api-keys");
        Handled(() => Field<bool>(page, "disposed"));

        held.SetResult();

        Handled(() => !Field<bool>(page, "rotating"));
        app.Settle();
        Navigation.Uri.ShouldEndWith("/api-keys");
        app.FindAll(".fl-toast").Select(toast => toast.TextContent).ShouldBeEmpty();
        app.FindAll("#key-secret-card").ShouldBeEmpty();
        Holders(app, RotatedSecret).ShouldBeEmpty();
    }

    [Fact]
    public void AddressesTypedAndNotSavedAskBeforeTheKeyIsLeft()
    {
        var app = OpenKey();
        app.Find("#key-addresses").Input("203.0.113.0/24");

        Navigation.NavigateTo("api-keys");

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Open).ShouldBeTrue());
        OnRenderer(() => Dialog(app, "key-secret-leave-dialog").Instance.Description).ShouldBe("This page has changes that are not saved. They are lost when you leave.");
        app.Settle();
        Button(Dialog(app, "key-secret-leave-dialog").Find("dialog"), "Leave").Click();
        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/api-keys"));
    }

    [Fact]
    public void ACreatedKeyShowsItsSecretEvenWhenTheKeyCannotBeRead()
    {
        Management.Answer = (method, route) => method == HttpMethod.Get && route == $"api-keys/{KeyId:D}" ? Problem(HttpStatusCode.InternalServerError, "FCMS0001") : null;

        var app = Created();

        app.Find("#key-secret").GetAttribute("value").ShouldBe(Secret);
        Navigation.Uri.ShouldEndWith($"/api-keys/{KeyId:D}");
    }

    [Fact]
    public void AnOverlapTheServerRefusesIsSaidInItsDialog()
    {
        Management.Answer = (method, route) => route.EndsWith("/rotate", StringComparison.Ordinal) ? Invalid("overlapSeconds", "FCMS3026") : null;
        var app = OpenKey();

        Button(app, "Rotate…").Click();
        app.Find("#key-overlap").Change("2000");
        Button(Dialog(app, "key-rotate-dialog").Find("dialog"), "Rotate").Click();

        app.WaitForAssertion(() => FieldError(app, "#key-overlap").ShouldBe("The overlap is longer than the server allows, or below 0."));
        OnRenderer(() => Dialog(app, "key-rotate-dialog").Instance.Open).ShouldBeTrue();
        app.FindAll("#key-secret-card").ShouldBeEmpty();
    }

    // Each change needs every grant of the key's role as the key is bound; a caller below it is told so on top of the page.
    [Theory]
    [InlineData("rotate")]
    [InlineData("expire")]
    [InlineData("revoke")]
    [InlineData("addresses")]
    public void ACallerBelowTheKeysRoleIsToldWhyTheChangeIsRefused(string change)
    {
        Management.Answer = (method, route) => method != HttpMethod.Get && route.StartsWith("api-keys/", StringComparison.Ordinal) ? Problem(HttpStatusCode.Forbidden, "FCMS0403") : null;
        var app = OpenKey();

        Change(app, change);

        app.WaitForAssertion(() => PageAlert(app).ShouldBe("Your roles do not hold every grant of this key's role as the key is bound, so you may not rotate, expire or revoke it or change its addresses."));
        OnRenderer(() => app.FindComponents<FlDialog>().Select(dialog => dialog.Instance.Open).ToList()).ShouldAllBe(open => !open);
    }

    [Fact]
    public void AKeyChangedMeanwhileIsReadAgainAndSaysSo()
    {
        Management.Answer = (method, route) => route.EndsWith("/rotate", StringComparison.Ordinal) ? Problem(HttpStatusCode.Conflict, "FCMS3025") : null;
        var app = OpenKey();
        var reads = Management.Count($"api-keys/{KeyId:D}");

        Change(app, "rotate");

        app.WaitForAssertion(() => PageAlert(app).ShouldBe("The key is revoked or expired, or it was changed at the same time. It has been read again."));
        Management.Count($"api-keys/{KeyId:D}").ShouldBe(reads + 1);
    }

    [Fact]
    public void ARevokeAsksFirstAndACancelledQuestionSendsAndSaysNothing()
    {
        var app = OpenKey();

        Menu(app, "Revoke…");
        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-revoke-dialog").Instance.Open).ShouldBeTrue());
        OnRenderer(() => Dialog(app, "key-revoke-dialog").Instance.Title).ShouldBe("Revoke Shop reader?");
        app.Settle();
        Button(Dialog(app, "key-revoke-dialog").Find("dialog"), "Cancel").Click();

        app.WaitForAssertion(() => OnRenderer(() => Dialog(app, "key-revoke-dialog").Instance.Open).ShouldBeFalse());
        Bodies(HttpMethod.Delete, $"api-keys/{KeyId:D}").ShouldBeEmpty();
        Toasts(app).ShouldBeEmpty();
        app.FindAll(".fl-alert--danger").ShouldBeEmpty();

        Change(app, "revoke");

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The key was revoked."));
        app.WaitForAssertion(() => app.FindAll(".fl-page-header__actions").ShouldBeEmpty());
        app.Find("main").TextContent.ShouldContain("This key is revoked and cannot be changed.");
    }

    [Fact]
    public void TheAllowedAddressesAreSavedAndNoneIsAnyAddress()
    {
        key["allowedAddresses"] = new JsonArray("203.0.113.0/24");
        var app = OpenKey();

        app.Find("#key-addresses").Input("  ");
        Button(app, "Save addresses").Click();

        app.WaitForAssertion(() => Toasts(app).ShouldContain("The allowed addresses were saved."));
        JsonNode.Parse(Bodies(HttpMethod.Put, $"api-keys/{KeyId:D}/allowed-addresses").ShouldHaveSingleItem()!)!.AsObject()["allowedAddresses"].ShouldBeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "FCMS3015", "API key not found")]
    [InlineData(HttpStatusCode.Forbidden, "FCMS0403", "API keys are not yours to manage here")]
    public void AKeyThatCannotBeReadIsAStateOfThePage(HttpStatusCode status, string code, string heading)
    {
        Management.Answer = (method, route) => route == $"api-keys/{KeyId:D}" ? Problem(status, code) : null;
        var app = Open($"api-keys/{KeyId:D}");

        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe(heading));
    }

    private static JsonObject KeyOf(Guid id, string name) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["class"] = "delivery",
        ["keyPrefix"] = "fcms_dk_ab12",
        ["roleId"] = Reader,
        ["siteIds"] = new JsonArray(MainSite),
        ["typeNames"] = null,
        ["expiresAt"] = null,
        ["lastUsedAt"] = null,
        ["rateLimit"] = null,
        ["revokedAt"] = null,
        ["createdAt"] = "2026-11-01T10:00:00Z",
        ["allowedAddresses"] = null,
        ["previousKeyExpiresAt"] = null,
    };

    private static HttpResponseMessage Invalid(string path, string code) => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent(
            new JsonObject
            {
                ["status"] = 400,
                ["code"] = "FCMS2100",
                ["title"] = "Validation failed",
                ["errors"] = new JsonArray(new JsonObject { ["path"] = path, ["code"] = code, ["message"] = "Refused by the server" }),
            }.ToJsonString(),
            Encoding.UTF8,
            "application/problem+json"),
    };

    // The fields of every component the page renders that hold the secret, by component and field.
    private static string[] Holders(IRenderedComponent<AdminApp> app, string secret) =>
        app.InvokeAsync(() => (string[])[.. app.FindComponents<IComponent>().SelectMany(component => FieldsHolding(component.Instance, secret))]).GetAwaiter().GetResult();

    private static IEnumerable<string> FieldsHolding(object component, string secret)
    {
        for (var type = component.GetType(); type is not null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                if (field.GetValue(component) is string value && value.Contains(secret, StringComparison.Ordinal))
                {
                    yield return $"{type.Name}.{field.Name}";
                }
            }
        }
    }

    private IRenderedComponent<AdminApp> Open(string route, bool forInstance = true)
    {
        Management.Grant(MainSite, ["schema.read", "apikeys.manage"]);
        Management.Access[MainSite]["instancePermissions"] = forInstance ? new JsonArray("apikeys.manage") : new JsonArray();
        Services.AddScoped<IAdminAssemblyLoader>(_ => new Loader());
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    // A navigation that waited on a leave question ends off the renderer's thread under bUnit, so the router does not draw the
    // address it reached; going there again on the renderer draws it, as the browser's single thread does at once.
    private async Task LeftAsync(IRenderedComponent<AdminApp> app, string route)
    {
        app.WaitForAssertion(() => Navigation.Uri.ShouldEndWith("/" + route));
        await app.InvokeAsync(() => Navigation.NavigateTo(route));
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("API keys"));
    }

    // A field of a component that no render shows any more, read on the renderer until it holds.
    private void Handled(Func<bool> condition) =>
        SpinWait.SpinUntil(() => OnRenderer(condition), TimeSpan.FromSeconds(5)).ShouldBeTrue("The component did not handle the answer in time.");

    private static T Field<T>(object component, string name) =>
        (T)component.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(component)!;

    // Holds the first request to the path only, so the list read after a leave is answered.
    private TaskCompletionSource Hold(string path)
    {
        var held = new TaskCompletionSource();
        var holding = 1;
        Management.HoldPath = requested => requested == path && Interlocked.Exchange(ref holding, 0) == 1 ? held.Task : null;
        return held;
    }

    private IRenderedComponent<AdminApp> OpenKey()
    {
        var app = Open($"api-keys/{KeyId:D}");
        app.WaitForAssertion(() => app.Find("main h1").TextContent.ShouldBe("Shop reader"));
        app.Settle();
        return app;
    }

    private IRenderedComponent<AdminApp> Created()
    {
        var app = Open("api-keys/new");
        Fill(app);
        app.Find("#api-key-form").Submit();
        app.WaitForAssertion(() => app.Find("#key-secret-card"));
        app.Settle();
        return app;
    }

    private static void Fill(IRenderedComponent<AdminApp> app)
    {
        app.WaitForAssertion(() => app.Find("#key-role"));
        app.Find("#key-name").Input("Newsletter");
        app.Find("#key-role").Change(Reader.ToString("D"));
    }

    private static void Change(IRenderedComponent<AdminApp> app, string change)
    {
        app.Settle();
        switch (change)
        {
            case "rotate":
                Button(app, "Rotate…").Click();
                Button(Dialog(app, "key-rotate-dialog").Find("dialog"), "Rotate").Click();
                break;
            case "expire":
                Menu(app, "Expire…");
                Button(Dialog(app, "key-expire-dialog").Find("dialog"), "Expire").Click();
                break;
            case "revoke":
                Menu(app, "Revoke…");
                Button(Dialog(app, "key-revoke-dialog").Find("dialog"), "Revoke").Click();
                break;
            default:
                Button(app, "Save addresses").Click();
                break;
        }
    }

    private static void Menu(IRenderedComponent<AdminApp> app, string item)
    {
        app.Settle();
        app.FindAll("#key-menu button").Single(button => button.TextContent.Trim() == item).Click();
    }

    private static IElement Button(IRenderedComponent<AdminApp> app, string name) =>
        app.FindAll("button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    private static IElement Button(IElement scope, string name) =>
        scope.QuerySelectorAll("button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    private static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(found => found.Find("dialog").Id == id);

    private static string? PageAlert(IRenderedComponent<AdminApp> app) =>
        app.FindAll("main .fl-app-shell__page > .fl-alert--danger").Select(alert => alert.TextContent.Trim()).SingleOrDefault();

    private static string? FieldError(IRenderedComponent<AdminApp> app, string control) =>
        app.Find(control).Closest(".fl-field")!.QuerySelector(".fl-field__error")?.TextContent.Trim();

    private static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    private string?[] Bodies(HttpMethod method, string path) =>
        [.. Management.Calls.Where(call => call.Method == method && call.Path == path).Select(call => call.Body)];

    private HttpResponseMessage? Serve(HttpMethod method, string path, string? body)
    {
        var keyPath = $"api-keys/{KeyId:D}";
        if (path == "roles" && method == HttpMethod.Get)
        {
            return Json(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = Reader, ["siteId"] = null, ["name"] = "Reader", ["description"] = null, ["builtIn"] = false }) });
        }

        if (method == HttpMethod.Get)
        {
            return path == "api-keys" ? Json(new JsonObject { ["items"] = new JsonArray(key.DeepClone()) })
                : path == keyPath ? Json(key.DeepClone())
                : null;
        }

        if (method == HttpMethod.Post && path == "api-keys")
        {
            return WithSecret(Secret, HttpStatusCode.Created);
        }

        if (method == HttpMethod.Post && path == keyPath + "/rotate")
        {
            key["previousKeyExpiresAt"] = "2999-01-01T00:00:00Z";
            return WithSecret(RotatedSecret, HttpStatusCode.OK);
        }

        if (method == HttpMethod.Post && path == keyPath + "/expire")
        {
            key["expiresAt"] = JsonNode.Parse(body ?? "{}")?["at"]?.DeepClone() ?? "2020-01-01T00:00:00Z";
            return Json(key.DeepClone());
        }

        if (method == HttpMethod.Delete && path == keyPath)
        {
            key["revokedAt"] = "2026-11-02T10:00:00Z";
            return NoContent();
        }

        if (method == HttpMethod.Put && path == keyPath + "/allowed-addresses")
        {
            key["allowedAddresses"] = JsonNode.Parse(body!)!["allowedAddresses"]?.DeepClone();
            return Json(key.DeepClone());
        }

        return null;
    }

    private HttpResponseMessage WithSecret(string secret, HttpStatusCode status)
    {
        var answer = key.DeepClone().AsObject();
        answer["secret"] = secret;
        return new HttpResponseMessage(status) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    // The administration assembly is in the test's process already.
    private sealed class Loader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) => Task.FromResult(typeof(ApiKeysResources).Assembly);
    }
}
