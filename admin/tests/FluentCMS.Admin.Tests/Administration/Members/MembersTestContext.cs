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

namespace FluentCMS.Admin.Tests.Administration.Members;

// The members area in the shell, signed in as a caller who holds members.manage for the instance, against a fake of
// /members, /member-groups and /roles that keeps what the pages change. A refusal is given with Management.Answer, which is
// asked first.
public abstract class MembersTestContext : AdminTestContext
{
    internal static readonly Guid Reader = new("0193a1b2-0000-7000-8000-0000000000a1");
    internal static readonly Guid Author = new("0193a1b2-0000-7000-8000-0000000000a2");
    internal static readonly Guid Ada = new("0193a1b2-0000-7000-8000-0000000000d1");
    internal static readonly Guid Grace = new("0193a1b2-0000-7000-8000-0000000000d2");
    internal static readonly Guid Readers = new("0193a1b2-0000-7000-8000-0000000000f1");
    internal static readonly Guid Writers = new("0193a1b2-0000-7000-8000-0000000000f2");
    internal const string Created = "2026-11-02T08:00:00+00:00";

    private int created;

    protected MembersTestContext()
    {
        UseNeutralResources();
        Roles.Add(Role(Reader, null, "Reader"));
        Roles.Add(Role(Author, MainSite, "Author"));
        Groups.Add(Group(Readers, "readers", Reader, "Reader", null));
        Groups.Add(Group(Writers, "writers", Author, "Author", MainSite));
        Members.Add(Member(Ada, "ada@example.com", "Ada", [Readers]));
        Members.Add(Member(Grace, "grace@example.com", null, []));
        Management.Grant(MainSite, ["schema.read", "members.manage"]);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray("members.manage");
        Management.Respond = Answer;
    }

    internal JsonArray Roles { get; } = [];

    internal JsonArray Groups { get; } = [];

    internal JsonArray Members { get; } = [];

    // The sessions of whichever member is read.
    internal JsonArray Sessions { get; } = [];

    private protected NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal static JsonObject Role(Guid id, Guid? site, string name) =>
        new() { ["id"] = id, ["siteId"] = site, ["name"] = name, ["description"] = null, ["builtIn"] = false };

    internal static JsonObject Group(Guid id, string name, Guid role, string roleName, Guid? roleSite, string? description = null) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["description"] = description,
        ["roleId"] = role,
        ["roleName"] = roleName,
        ["roleSiteId"] = roleSite,
        ["members"] = 0,
        ["createdAt"] = Created,
    };

    internal JsonObject Member(Guid id, string email, string? name, Guid[] groups) => new()
    {
        ["id"] = id,
        ["email"] = email,
        ["emailVerified"] = true,
        ["displayName"] = name,
        ["createdAt"] = Created,
        ["lastLoginAt"] = null,
        ["deactivatedAt"] = null,
        ["lockoutEnd"] = null,
        ["groups"] = new JsonArray([.. groups.Select(group => (JsonNode)GroupRef(group))]),
    };

    internal JsonObject MemberOf(Guid id) => Members.Single(member => (Guid)member!["id"]! == id)!.AsObject();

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

    private protected static IElement Button(IElement scope, string name) =>
        scope.QuerySelectorAll("button, a.fl-button").Single(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == name);

    private protected static string[] Toasts(IRenderedComponent<AdminApp> app) => [.. app.FindAll(".fl-toast__title").Select(toast => toast.TextContent.Trim())];

    private protected static IRenderedComponent<FlDialog> Dialog(IRenderedComponent<AdminApp> app, string id) =>
        app.FindComponents<FlDialog>().Single(found => found.Find("dialog").Id == id);

    // The error under the field of the input.
    private protected static string? FieldError(IRenderedComponent<AdminApp> app, string input) =>
        app.Find(input).Closest(".fl-field")!.QuerySelector(".fl-field__error")?.TextContent.Trim();

    private JsonObject GroupRef(Guid group) => new() { ["id"] = group, ["name"] = GroupOf(group)["name"]!.DeepClone() };

    private JsonObject GroupOf(Guid id) => Groups.Single(group => (Guid)group!["id"]! == id)!.AsObject();

    private HttpResponseMessage? Answer(HttpRequestMessage request, string path, string? body)
    {
        var method = request.Method;
        var segments = path.Split('/');
        if (path == "roles" && method == HttpMethod.Get)
        {
            return Json(new JsonObject { ["items"] = Roles.DeepClone() });
        }

        if (path == "member-groups")
        {
            if (method == HttpMethod.Get)
            {
                return Json(new JsonObject { ["items"] = Groups.DeepClone() });
            }

            var sent = JsonNode.Parse(body!)!;
            var role = Roles.Single(item => (Guid)item!["id"]! == Guid.Parse((string)sent["roleId"]!))!;
            var group = Group(new Guid($"0193a1b2-0000-7000-8000-{++created:D12}"), (string)sent["name"]!, (Guid)role["id"]!, (string)role["name"]!, (Guid?)role["siteId"], (string?)sent["description"]);
            Groups.Add(group);
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = Json(group.DeepClone()).Content };
        }

        if (segments is ["member-groups", var groupId] && Guid.TryParse(groupId, out var target))
        {
            if (Groups.FirstOrDefault(item => (Guid)item!["id"]! == target) is not JsonObject group)
            {
                return Problem(HttpStatusCode.NotFound, "FCMS3168", "groupId");
            }

            if (method == HttpMethod.Delete)
            {
                Groups.Remove(group);
                return NoContent();
            }

            return method == HttpMethod.Get ? Json(group.DeepClone()) : null;
        }

        if (path == "members" && method == HttpMethod.Get)
        {
            return Json(new JsonObject { ["items"] = Members.DeepClone(), ["total"] = Members.Count, ["page"] = 1, ["pageSize"] = 25 });
        }

        if (path == "members" && method == HttpMethod.Post)
        {
            var sent = JsonNode.Parse(body!)!;
            var member = Member(new Guid($"0193a1b2-0000-7000-8000-{++created:D12}"), (string)sent["email"]!, (string?)sent["displayName"], []);
            Members.Add(member);
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = Json(member.DeepClone()).Content };
        }

        if (segments is not ["members", var memberId, ..] || !Guid.TryParse(memberId, out var id))
        {
            return null;
        }

        if (Members.FirstOrDefault(member => (Guid)member!["id"]! == id) is not JsonObject found)
        {
            return Problem(HttpStatusCode.NotFound, "FCMS3161", "id");
        }

        switch (segments[2..])
        {
            case [] when method == HttpMethod.Get:
                break;
            case [] when method == HttpMethod.Patch:
                var name = (string?)JsonNode.Parse(body!)!["displayName"];
                found["displayName"] = string.IsNullOrWhiteSpace(name) ? null : name;
                break;
            case [] when method == HttpMethod.Delete:
                Members.Remove(found);
                return NoContent();
            case ["groups", var group] when method == HttpMethod.Put:
                found["groups"]!.AsArray().Add(GroupRef(Guid.Parse(group)));
                break;
            case ["groups", var group] when method == HttpMethod.Delete:
                found["groups"]!.AsArray().Remove(found["groups"]!.AsArray().Single(held => (Guid)held!["id"]! == Guid.Parse(group)));
                break;
            case ["sessions"] when method == HttpMethod.Delete:
                Sessions.Clear();
                return NoContent();
            case ["sessions"]:
                return Json(new JsonObject { ["items"] = Sessions.DeepClone() });
            case ["logins"]:
                return Json(new JsonObject { ["items"] = new JsonArray() });
            default:
                return null;
        }

        return Json(found.DeepClone());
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
