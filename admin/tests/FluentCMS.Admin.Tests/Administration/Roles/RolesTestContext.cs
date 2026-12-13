using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using AngleSharp.Dom;
using Bunit;
using FluentCMS.Admin.Administration.Common;
using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Administration.Roles;

// The roles of the fake Management API with the catalogue of GET /permissions: two content types, core's permissions, the
// media plugin's and a settings permission. The caller holds roles.manage for the instance with the permissions of Held, not
// users.manage. A test changes the roles, or what a write answers with Refuse.
public abstract class RolesTestContext : AdminTestContext
{
    internal static readonly Guid Shop = new("0193a1b2-0000-7000-8000-00000000a002");
    internal static readonly Guid SuperAdmin = new("00000000-0000-7000-8000-000000000001");
    internal static readonly Guid SeededPublic = new("00000000-0000-7000-8000-000000000004");
    internal static readonly Guid Desk = new("0193a1b2-0000-7000-8000-0000000000b1");
    internal static readonly Guid Reviewers = new("0193a1b2-0000-7000-8000-0000000000b2");
    internal static readonly Guid ShopEditors = new("0193a1b2-0000-7000-8000-0000000000b3");
    internal const string PressKit = "0193a1b2-0000-7000-8000-0000000000f1";

    internal static readonly string[] Held = ["roles.manage", "schema.read", "media.read", "media.upload", "settings.media.manage"];

    private int created;

    protected RolesTestContext()
    {
        UseNeutralResources();
        Management.AddSite(Shop, "Shop", "shop");
        Management.SetTypes(MainSite, Type("article", fields: [Shell.FakeManagementServer.Field("title"), Shell.FakeManagementServer.Field("body")]), Type("tag", fields: [Shell.FakeManagementServer.Field("name")]));
        var media = Plugin("media", enabled: true);
        media["contributions"]!["permissions"] = new JsonArray("media.read", "media.upload");
        Management.Plugins[MainSite].Add(media);
        Management.Respond = (request, path, body) => Serve(request.Method, path, body);
    }

    // The roles as GET /roles answers them. Desk holds each case the grid keeps as read: a cell with two grants, a pattern of
    // the grid with a grant of its own under it, patterns outside the grid, one limited to resources, and a grant the
    // catalogue does not list.
    internal JsonArray Roles { get; } =
    [
        Role(SuperAdmin, null, "Super Admin", builtIn: true, Grant("*")),
        Role(SeededPublic, null, "Public", builtIn: true),
        Role(Desk, MainSite, "Desk", builtIn: false,
            Grant("content.article.update", new JsonObject { ["locales"] = new JsonArray("fr") }),
            Grant("content.article.update", new JsonObject { ["fields"] = new JsonArray("title") }),
            Grant("content.*.read"),
            Grant("content.article.read"),
            Grant("*.manage"),
            Grant("media.*", new JsonObject { ["resources"] = new JsonArray(PressKit) }),
            Grant("legacy.export")),
        Role(Reviewers, MainSite, "Reviewers", builtIn: false, Grant("schema.read"), Grant("users.manage")),
        Role(ShopEditors, Shop, "Shop editors", builtIn: false, Grant("content.*.read")),
    ];

    internal JsonArray Permissions { get; } =
    [
        Permission("users.manage", "Invite, edit and deactivate users.", "core"),
        Permission("roles.manage", "Create and edit roles and their grants.", "core"),
        Permission("schema.read", "Read the content schema.", "core"),
        Permission("content.article.read", "Read article entries.", "content"),
        Permission("content.article.create", "Create article entries.", "content"),
        Permission("content.article.update", "Edit article entries.", "content"),
        Permission("content.tag.read", "Read tag entries.", "content"),
        Permission("media.read", "Read media.", "plugin"),
        Permission("media.upload", "Upload media.", "plugin"),
        Permission("settings.media.manage", "Change the media settings.", "settings"),
    ];

    // The body of every write, by method.
    internal List<(HttpMethod Method, string Path, JsonObject? Body)> Writes { get; } = [];

    // Answers a write in place of the fake's role store when it returns one.
    internal Func<HttpMethod, string, HttpResponseMessage?>? Refuse { get; set; }

    internal NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    internal static JsonObject Role(Guid id, Guid? site, string name, bool builtIn, params JsonObject[] grants) => new()
    {
        ["id"] = id,
        ["siteId"] = site,
        ["name"] = name,
        ["description"] = null,
        ["builtIn"] = builtIn,
        ["requireTwoFactor"] = false,
        ["grants"] = new JsonArray([.. grants]),
    };

    internal static JsonObject Grant(string permission, JsonObject? constraints = null) => new() { ["permission"] = permission, ["constraints"] = constraints };

    internal static JsonObject Permission(string name, string description, string source) => new() { ["name"] = name, ["description"] = description, ["source"] = source };

    internal JsonObject RoleOf(Guid id) => Roles.Single(role => (Guid)role!["id"]! == id)!.AsObject();

    internal JsonObject LastWrite(HttpMethod method) => Writes.Last(write => write.Method == method).Body!;

    // The caller with what it holds in the main site and for the instance, which the server lists in the site too.
    internal IRenderedComponent<AdminApp> Open(string route, string[]? inSite = null, string[]? forInstance = null)
    {
        string[] instance = forInstance ?? Held;
        Management.Grant(MainSite, ["schema.read", .. inSite ?? [], .. instance]);
        Management.Access[MainSite]["instancePermissions"] = new JsonArray([.. instance.Select(name => (JsonNode)name)]);
        Services.AddScoped<IAdminAssemblyLoader>(_ => new Loader());
        Start();
        Navigation.NavigateTo(route);
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Services.GetRequiredService<AdminContext>().Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }

    internal static IElement Field(IRenderedComponent<AdminApp> app, string label)
    {
        var found = app.FindAll("main label").First(item => item.TextContent.Replace("*", string.Empty, StringComparison.Ordinal).Trim() == label);
        return app.Find($"#{found.GetAttribute("for")}");
    }

    internal static IElement Button(IRenderedComponent<AdminApp> app, string text) =>
        app.FindAll("button").Single(button => button.TextContent.Trim() == text || button.GetAttribute("aria-label") == text);

    // The box of a permission with its marks: the cell of the grid, or the item of a check list.
    internal static IElement Box(IRenderedComponent<AdminApp> app, string permission)
    {
        var found = app.Find($"main [data-box='{permission}']");
        return found.Closest(".fl-checkbox-grid__cell") ?? found;
    }

    internal static IElement Tick(IRenderedComponent<AdminApp> app, string permission) => Box(app, permission).QuerySelector("input[type=checkbox]")!;

    // What a box says beside its name: the title of a check list's box, the description of a cell of the grid.
    internal static string Described(IRenderedComponent<AdminApp> app, string permission)
    {
        var box = Tick(app, permission);
        return box.GetAttribute("title")
            ?? string.Join(" · ", (box.GetAttribute("aria-describedby") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(id => app.Find($"#{id}").TextContent.Trim()));
    }

    // The box of the grid that ticks the row or the column of a cell.
    internal static IElement AllInRow(IRenderedComponent<AdminApp> app, string permission) =>
        Box(app, permission).Closest("tr")!.QuerySelector("th input[data-fl-grid-all='row']")!;

    internal static IElement AllInColumn(IRenderedComponent<AdminApp> app, string permission) =>
        app.Find($"main thead input[data-fl-grid-all='column'][data-fl-grid-column='{Tick(app, permission).GetAttribute("data-fl-grid-column")}']");

    internal static void Save(IRenderedComponent<AdminApp> app)
    {
        app.Settle();
        app.FindAll("main .fl-page-header__actions button")[0].Click();
    }

    // The outcome at the top of the page.
    internal static string Alert(IRenderedComponent<AdminApp> app) => app.Find(".fl-app-shell__page > div > [role=alert]").TextContent.Trim();

    internal static string[] GrantsShown(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("main [data-grant]").Select(item => item.GetAttribute("data-grant")!)];

    // The grants as the editor sends them back: as read, without the constraints of a grant that has none.
    internal static JsonArray Sent(JsonArray read) =>
        [.. read.Select(grant => (JsonNode)(grant!["constraints"] is null
            ? new JsonObject { ["permission"] = grant["permission"]!.DeepClone() }
            : new JsonObject { ["permission"] = grant["permission"]!.DeepClone(), ["constraints"] = grant["constraints"]!.DeepClone() }))];

    private HttpResponseMessage? Serve(HttpMethod method, string path, string? body)
    {
        var segments = path.Split('/');
        switch (path)
        {
            case "permissions":
                return Json(new JsonObject { ["items"] = Permissions.DeepClone() });
            case "permissions/row-rules":
                return Json(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["name"] = "own-entries", ["typeNames"] = null }) });
            case "media/folders":
                return Json(new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = PressKit, ["parentId"] = null, ["name"] = "Press kit" }) });
        }

        if (segments[0] != "roles")
        {
            return null;
        }

        if (method != HttpMethod.Get)
        {
            Writes.Add((method, path, body is null ? null : JsonNode.Parse(body)!.AsObject()));
            if (Refuse?.Invoke(method, path) is { } refused)
            {
                return refused;
            }
        }

        if (segments is ["roles"])
        {
            if (method == HttpMethod.Get)
            {
                return Json(new JsonObject { ["items"] = Roles.DeepClone() });
            }

            var sent = JsonNode.Parse(body!)!.AsObject();
            var role = Role(new Guid($"0193a1b2-0000-7000-8000-{++created:D12}"), sent["siteId"] is { } site ? Guid.Parse((string)site!) : null, (string)sent["name"]!, builtIn: false);
            role["description"] = sent["description"]?.DeepClone();
            role["requireTwoFactor"] = sent["requireTwoFactor"]?.DeepClone() ?? false;
            role["grants"] = Normalized(sent["grants"]!.AsArray());
            Roles.Add(role);
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = Json(role.DeepClone()).Content };
        }

        if (segments is not ["roles", var id] || !Guid.TryParse(id, out var roleId) || Roles.FirstOrDefault(item => (Guid)item!["id"]! == roleId) is not JsonObject found)
        {
            return Problem(HttpStatusCode.NotFound, "FCMS3040", "id");
        }

        if (method == HttpMethod.Put)
        {
            var change = JsonNode.Parse(body!)!.AsObject();
            found["name"] = change["name"]!.DeepClone();
            found["description"] = change["description"]?.DeepClone();
            found["requireTwoFactor"] = change["requireTwoFactor"]?.DeepClone() ?? found["requireTwoFactor"]!.DeepClone();
            found["grants"] = Normalized(change["grants"]!.AsArray());
        }
        else if (method == HttpMethod.Delete)
        {
            Roles.Remove(found);
            return NoContent();
        }

        return Json(found.DeepClone());
    }

    // As the server answers a grant: null constraints for none.
    private static JsonArray Normalized(JsonArray grants) =>
        [.. grants.Select(grant => (JsonNode)new JsonObject { ["permission"] = grant!["permission"]!.DeepClone(), ["constraints"] = grant["constraints"]?.DeepClone() })];

    // The administration assembly is in the test's process already.
    private sealed class Loader : IAdminAssemblyLoader
    {
        public Task<Assembly> LoadAsync(string assemblyName, CancellationToken cancellationToken) => Task.FromResult(typeof(CommonResources).Assembly);
    }
}
