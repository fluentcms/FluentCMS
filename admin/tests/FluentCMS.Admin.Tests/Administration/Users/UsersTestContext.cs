using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Users;

// The users area in the shell, signed in as a caller who holds users.manage for the instance, against a fake of /users,
// /invitations and /roles that keeps what the pages change. A refusal is given with Management.Answer, which is asked first.
public abstract class UsersTestContext : AdminTestContext
{
    internal static readonly Guid SuperAdmin = new("00000000-0000-7000-8000-000000000001");
    internal static readonly Guid Editor = new("00000000-0000-7000-8000-000000000002");
    internal static readonly Guid Author = new("0193a1b2-0000-7000-8000-0000000000a1");
    internal static readonly Guid Ada = new("0193a1b2-0000-7000-8000-0000000000d1");
    internal static readonly Guid Grace = new("0193a1b2-0000-7000-8000-0000000000d2");
    internal const string Created = "2026-11-02T08:00:00+00:00";

    protected UsersTestContext()
    {
        UseNeutralResources();
        Roles.Add(Role(SuperAdmin, null, "Super Admin"));
        Roles.Add(Role(Editor, null, "Editor"));
        Roles.Add(Role(Author, MainSite, "Author"));
        Users.Add(User(Ada, "ada", [SuperAdmin], twoFactor: true));
        Users.Add(User(Grace, "grace", [Editor], twoFactor: true));
        Management.UserId = Ada;
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray("users.manage");
        Management.Respond = Answer;
    }

    internal JsonArray Roles { get; } = [];

    internal JsonArray Users { get; } = [];

    internal JsonArray Invitations { get; } = [];

    // The sessions and the external logins of whichever user is read.
    internal JsonArray Sessions { get; } = [];

    internal JsonArray Logins { get; } = [];

    private protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal static JsonObject Role(Guid id, Guid? site, string name) =>
        new() { ["id"] = id, ["siteId"] = site, ["name"] = name, ["description"] = null, ["builtIn"] = false };

    internal JsonObject User(Guid id, string name, Guid[] roles, bool twoFactor = false) => new()
    {
        ["id"] = id,
        ["userName"] = name,
        ["email"] = $"{name}@example.com",
        ["createdAt"] = Created,
        ["deactivatedAt"] = null,
        ["mustChangePassword"] = false,
        ["twoFactorEnabled"] = twoFactor,
        ["lockoutEnd"] = null,
        ["roles"] = new JsonArray([.. roles.Select(role => (JsonNode)RoleOfUser(role))]),
    };

    internal JsonObject UserOf(Guid id) => Users.Single(user => (Guid)user!["id"]! == id)!.AsObject();

    // The calls of the method to the path, with their bodies.
    internal string?[] Bodies(HttpMethod method, string path) =>
        [.. Management.Calls.Where(call => call.Method == method && call.Path == path).Select(call => call.Body)];

    private protected IRenderedComponent<AdminApp> Load(string route)
    {
        Services.AddScoped<IAdminAssemblyLoader>(_ => new AdministrationLoader());
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => app.Find("main h1"));
        app.Settle();
        return app;
    }

    private protected static IElement Card(IRenderedComponent<AdminApp> app, string heading) =>
        app.FindAll("section.fl-card").Single(card => card.QuerySelector("h2")?.TextContent == heading);

    private protected static string? Alert(IElement scope) => scope.QuerySelector(".fl-alert--danger")?.TextContent.Trim();

    // The buttons of a scope by their whole accessible text, the hidden part too.
    private protected static string[] Buttons(IElement scope) =>
        [.. scope.QuerySelectorAll("button, a.fl-button").Select(button => button.GetAttribute("aria-label") ?? button.TextContent.Trim())];

    private protected static IElement Button(IElement scope, string name) =>
        scope.QuerySelectorAll("button, a.fl-button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    private protected static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    private protected static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(found => found.Find("dialog").Id == id);

    private JsonObject RoleOfUser(Guid role)
    {
        var found = Roles.Single(item => (Guid)item!["id"]! == role)!;
        return new JsonObject { ["id"] = role, ["name"] = found["name"]!.DeepClone(), ["siteId"] = found["siteId"]?.DeepClone() };
    }

    private HttpResponseMessage? Answer(HttpRequestMessage request, string path, string? body)
    {
        var method = request.Method;
        var segments = path.Split('/');
        if (path == "roles" && method == HttpMethod.Get)
        {
            return Json(new JsonObject { ["items"] = Roles.DeepClone() });
        }

        if (path == "users" && method == HttpMethod.Get)
        {
            return Json(new JsonObject { ["items"] = Users.DeepClone(), ["total"] = Users.Count, ["page"] = 1, ["pageSize"] = 25 });
        }

        if (path == "invitations")
        {
            if (method == HttpMethod.Get)
            {
                return Json(new JsonObject { ["items"] = Invitations.DeepClone() });
            }

            var sent = JsonNode.Parse(body!)!;
            var id = Guid.NewGuid();
            Invitations.Add(new JsonObject
            {
                ["id"] = id,
                ["email"] = sent["email"]!.DeepClone(),
                ["roleIds"] = sent["roleIds"]!.DeepClone(),
                ["createdAt"] = Created,
                ["expiresAt"] = "2026-11-09T08:00:00+00:00",
            });
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = Json(new JsonObject { ["id"] = id, ["email"] = sent["email"]!.DeepClone(), ["expiresAt"] = "2026-11-09T08:00:00+00:00" }).Content,
            };
        }

        if (segments is not ["users", var userId, ..] || !Guid.TryParse(userId, out var target))
        {
            return null;
        }

        if (Users.FirstOrDefault(user => (Guid)user!["id"]! == target) is not JsonObject user)
        {
            return Problem(HttpStatusCode.NotFound, "FCMS3046", "id");
        }

        switch (segments[2..])
        {
            case [] when method == HttpMethod.Get:
                break;
            case [] when method == HttpMethod.Patch:
                user["mustChangePassword"] = JsonNode.Parse(body!)!["mustChangePassword"]!.DeepClone();
                break;
            case ["two-factor", "reset"]:
                user["twoFactorEnabled"] = false;
                break;
            case ["deactivate"]:
                user["deactivatedAt"] = "2026-11-20T10:00:00+00:00";
                break;
            case ["roles", var role] when method == HttpMethod.Put:
                user["roles"]!.AsArray().Add(RoleOfUser(Guid.Parse(role)));
                break;
            case ["roles", var role] when method == HttpMethod.Delete:
                user["roles"]!.AsArray().Remove(user["roles"]!.AsArray().Single(held => (Guid)held!["id"]! == Guid.Parse(role)));
                break;
            case ["sessions"] when method == HttpMethod.Delete:
                // The server keeps the session of the caller's own request, here the first one listed.
                foreach (var ended in Sessions.Skip(target == Management.UserId ? 1 : 0).ToList())
                {
                    Sessions.Remove(ended);
                }

                return NoContent();
            case ["sessions"]:
                return Json(new JsonObject { ["items"] = Sessions.DeepClone() });
            case ["logins"]:
                return Json(new JsonObject { ["items"] = Logins.DeepClone() });
            case ["sessions", var session] when method == HttpMethod.Delete:
                Sessions.Remove(Sessions.Single(item => item!["id"]!.GetValue<Guid>() == Guid.Parse(session)));
                return NoContent();
            case ["logins", var provider] when method == HttpMethod.Delete:
                Logins.Remove(Logins.Single(item => (string)item!["provider"]! == provider));
                return NoContent();
            default:
                return null;
        }

        return Json(user.DeepClone());
    }

    // The administration assembly is in the test's process already.
    private sealed class AdministrationLoader : IAdminAssemblyLoader
    {
        public async Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken)
        {
            await Task.Yield();
            return assemblyName == AdministrationAreas.AssemblyName ? typeof(CommonResources).Assembly
                : throw new InvalidOperationException($"{assemblyName} is not an assembly of this test.");
        }
    }
}
