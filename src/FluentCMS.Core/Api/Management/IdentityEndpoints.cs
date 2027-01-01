using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Api.OpenApi;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Api.Management;

// The identity group of spec 4.10: users with their sessions, external logins and two-factor reset, invitations, roles,
// the permission catalogue with the row rules a grant may name, and API keys. The routes read the request and the
// services decide who may do what (users.manage, roles.manage, apikeys.manage, and no grant above the caller's own reach).
internal static class IdentityEndpoints
{
    private static readonly string Prefix = FluentCmsEndpointGroups.Prefixes.Single(item => item.Group == FluentCmsEndpointGroup.Management).Prefix;

    public static IServiceCollection AddManagementIdentityApi(this IServiceCollection services) =>
        services.AddFluentCmsEndpoints(FluentCmsEndpointGroup.Management, Map);

    private static void Map(RouteGroupBuilder management)
    {
        var users = management.MapGroup("/users").WithFluentCmsOperation(Origin.Api).RequireManagementScope();
        users.MapGet("", ListUsersAsync)
            .Query([QueryParameter.Text("search", "Only the users whose user name or email address contains this, in any case. At most 256 characters."), .. ManagementQuery.Paging])
            .Produces<ItemPage<UserInfo>>();
        users.MapGet("/{id}", GetUserAsync).Produces<UserInfo>();
        users.MapPatch("/{id}", UpdateUserAsync).Takes<UserChange>().Produces<UserInfo>();
        users.MapPost("/{id}/deactivate", DeactivateAsync).Produces<UserInfo>();
        users.MapPost("/{id}/reactivate", ReactivateAsync).Produces<UserInfo>();
        users.MapPut("/{id}/roles/{roleId}", AddRoleAsync).Produces<UserInfo>();
        users.MapDelete("/{id}/roles/{roleId}", RemoveRoleAsync).Produces<UserInfo>();
        users.MapGet("/{id}/sessions", SessionsAsync).Produces<ItemList<UserSession>>();
        users.MapDelete("/{id}/sessions", EndSessionsAsync).Produces(StatusCodes.Status204NoContent);
        users.MapDelete("/{id}/sessions/{sessionId}", RevokeSessionAsync).Produces(StatusCodes.Status204NoContent);
        users.MapGet("/{id}/logins", LoginsAsync).Produces<ItemList<UserLogin>>();
        users.MapDelete("/{id}/logins/{provider}", RemoveLoginAsync).Produces(StatusCodes.Status204NoContent);
        users.MapPost("/{id}/two-factor/reset", ResetTwoFactorAsync).Produces<UserInfo>();

        var invitations = management.MapGroup("/invitations").WithFluentCmsOperation(Origin.Api).RequireManagementScope();
        invitations.MapGet("", ListInvitationsAsync).Produces<ItemList<InvitationInfo>>();
        invitations.MapPost("", InviteAsync).Takes<InvitationRequest>().Produces<InvitationSent>(StatusCodes.Status201Created);
        invitations.MapDelete("/{id}", RevokeInvitationAsync).Produces(StatusCodes.Status204NoContent);

        var roles = management.MapGroup("/roles").WithFluentCmsOperation(Origin.Api).RequireManagementScope();
        roles.MapGet("", ListRolesAsync).Produces<ItemList<RoleResponse>>();
        roles.MapPost("", CreateRoleAsync).Takes<RoleCreateRequest>().Produces<RoleResponse>(StatusCodes.Status201Created);
        roles.MapGet("/{id}", GetRoleAsync).Produces<RoleResponse>();
        roles.MapPut("/{id}", UpdateRoleAsync).Takes<RoleUpdateRequest>().Produces<RoleResponse>();
        roles.MapDelete("/{id}", DeleteRoleAsync).Produces(StatusCodes.Status204NoContent);

        var permissions = management.MapGroup("/permissions").WithFluentCmsOperation(Origin.Api).RequireManagementScope();
        permissions.MapGet("", PermissionsAsync).Produces<ItemList<PermissionEntry>>();
        permissions.MapGet("/row-rules", RowRulesAsync).Produces<ItemList<RowRuleEntry>>();

        var keys = management.MapGroup("/api-keys").WithFluentCmsOperation(Origin.Api).RequireManagementScope();
        keys.MapGet("", ListKeysAsync).Produces<ItemList<ApiKeyInfo>>();
        keys.MapPost("", CreateKeyAsync).Takes<ApiKeyCreateRequest>().Produces<CreatedApiKeyResponse>(StatusCodes.Status201Created);
        keys.MapGet("/{id}", GetKeyAsync).Produces<ApiKeyInfo>();
        keys.MapDelete("/{id}", RevokeKeyAsync).Produces(StatusCodes.Status204NoContent);
        keys.MapPost("/{id}/expire", ExpireKeyAsync).Takes<ApiKeyExpireRequest>(optional: true).Produces<ApiKeyInfo>();
        keys.MapPost("/{id}/rotate", RotateKeyAsync).Takes<ApiKeyRotateRequest>(optional: true).Produces<CreatedApiKeyResponse>();
        keys.MapPut("/{id}/allowed-addresses", SetKeyAddressesAsync).Takes<ApiKeyAllowedAddressesRequest>().Produces<ApiKeyInfo>();
    }

    private static async Task<IResult> ListUsersAsync(HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        var (page, pageSize) = ManagementQuery.Page(httpContext.Request);
        var found = await users.ListAsync(ManagementQuery.Text(httpContext.Request, "search"), page, pageSize, httpContext.RequestAborted);
        return AdminJson.Page(found.Items, found.Total, found.Page, found.PageSize);
    }

    private static async Task<IResult> GetUserAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Ok(await users.GetAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> UpdateUserAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        var userId = ManagementQuery.RouteId(id, nameof(id));
        var body = await BodyReader.ReadAsync(httpContext.Request, "userName", "email", "mustChangePassword");
        var change = new UserChange { UserName = body.String("userName"), Email = body.String("email"), MustChangePassword = body.Boolean("mustChangePassword") };
        body.ThrowIfInvalid();
        return AdminJson.Ok(await users.UpdateAsync(userId, change, httpContext.RequestAborted));
    }

    private static async Task<IResult> DeactivateAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Ok(await users.DeactivateAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> ReactivateAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Ok(await users.ReactivateAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> AddRoleAsync(string id, string roleId, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        var (user, role) = (ManagementQuery.RouteId(id, nameof(id)), ManagementQuery.RouteId(roleId, nameof(roleId)));
        return AdminJson.Ok(await users.AddRoleAsync(user, role, httpContext.RequestAborted));
    }

    private static async Task<IResult> RemoveRoleAsync(string id, string roleId, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        var (user, role) = (ManagementQuery.RouteId(id, nameof(id)), ManagementQuery.RouteId(roleId, nameof(roleId)));
        return AdminJson.Ok(await users.RemoveRoleAsync(user, role, httpContext.RequestAborted));
    }

    private static async Task<IResult> SessionsAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await users.SessionsAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> EndSessionsAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        await users.EndSessionsAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.User.FindFirst(CmsClaimTypes.Session)?.Value, httpContext.User.FindFirst(CmsClaimTypes.Token)?.Value, httpContext.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeSessionAsync(string id, string sessionId, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        var (user, session) = (ManagementQuery.RouteId(id, nameof(id)), ManagementQuery.RouteId(sessionId, nameof(sessionId)));
        await users.RevokeSessionAsync(user, session, httpContext.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> LoginsAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await users.LoginsAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> RemoveLoginAsync(string id, string provider, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        await users.RemoveLoginAsync(ManagementQuery.RouteId(id, nameof(id)), provider, httpContext.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> ResetTwoFactorAsync(string id, HttpContext httpContext, [FromServices] UserAdministration users)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Ok(await users.ResetTwoFactorAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted));
    }

    private static async Task<IResult> ListInvitationsAsync(HttpContext httpContext, [FromServices] InvitationService invitations)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await invitations.ListPendingAsync(httpContext.RequestAborted));
    }

    private static async Task<IResult> InviteAsync(HttpContext httpContext, [FromServices] InvitationService invitations, [FromServices] PublicOrigin origin)
    {
        ManagementQuery.Only(httpContext.Request);
        var body = await BodyReader.ReadAsync(httpContext.Request, "email", "roleIds");
        var email = body.String("email", required: true);
        var roleIds = body.Ids("roleIds") ?? [];
        body.ThrowIfInvalid();

        var accept = origin.Link(httpContext.Request, HostedPagePaths.AcceptInvitation);
        var sent = await invitations.InviteAsync(email!, [.. roleIds], accept, httpContext.RequestAborted);
        return AdminJson.Ok(sent, StatusCodes.Status201Created);
    }

    private static async Task<IResult> RevokeInvitationAsync(string id, HttpContext httpContext, [FromServices] InvitationService invitations)
    {
        ManagementQuery.Only(httpContext.Request);
        var invitationId = ManagementQuery.RouteId(id, nameof(id));
        if (!await invitations.RevokeAsync(invitationId, httpContext.RequestAborted))
        {
            throw new ValidationException([new ValidationError("id", IdentityErrorCodes.InvitationNotFound, $"There is no pending invitation {invitationId:D}.")]);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ListRolesAsync(HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items((await roles.ListAsync(httpContext.RequestAborted)).Select(RoleResponse.From));
    }

    private static async Task<IResult> GetRoleAsync(string id, HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Ok(RoleResponse.From(await roles.GetAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted)));
    }

    private static async Task<IResult> CreateRoleAsync(HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        var body = await BodyReader.ReadAsync(httpContext.Request, "name", "description", "siteId", "requireTwoFactor", "grants");
        var request = RoleRequest(body) with { SiteId = body.Id("siteId") };
        body.ThrowIfInvalid();

        var created = await roles.CreateAsync(request, httpContext.RequestAborted);
        httpContext.Response.Headers.Location = $"{httpContext.Request.PathBase}{Prefix}/roles/{created.Id:D}";
        return AdminJson.Ok(RoleResponse.From(created), StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateRoleAsync(string id, HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        var roleId = ManagementQuery.RouteId(id, nameof(id));
        var body = await BodyReader.ReadAsync(httpContext.Request, "name", "description", "requireTwoFactor", "grants");
        var request = RoleRequest(body);
        body.ThrowIfInvalid();
        return AdminJson.Ok(RoleResponse.From(await roles.UpdateAsync(roleId, request, httpContext.RequestAborted)));
    }

    private static async Task<IResult> DeleteRoleAsync(string id, HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        await roles.DeleteAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> PermissionsAsync(HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await roles.CatalogueAsync(httpContext.RequestAborted));
    }

    private static async Task<IResult> RowRulesAsync(HttpContext httpContext, [FromServices] RoleService roles)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await roles.RowRulesAsync(httpContext.RequestAborted));
    }

    private static async Task<IResult> ListKeysAsync(HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        return AdminJson.Items(await keys.ListAsync(httpContext.RequestAborted));
    }

    private static async Task<IResult> GetKeyAsync(string id, HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        var keyId = ManagementQuery.RouteId(id, nameof(id));
        return AdminJson.Ok(await keys.FindAsync(keyId, httpContext.RequestAborted) ?? throw KeyNotFound(keyId));
    }

    private static async Task<IResult> CreateKeyAsync(HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        var body = await BodyReader.ReadAsync(httpContext.Request, "name", "class", "roleId", "siteIds", "typeNames", "expiresAt", "rateLimit", "allowedAddresses");
        var name = body.String("name", required: true);
        var keyClass = ClassOf(body);
        var roleId = body.Id("roleId", required: true);
        var request = new ApiKeyRequest(name ?? "", keyClass ?? ApiKeyClass.Delivery, roleId ?? Guid.Empty)
        {
            SiteIds = body.Ids("siteIds"),
            TypeNames = body.Strings("typeNames"),
            ExpiresAt = body.Moment("expiresAt"),
            RateLimit = body.Integer("rateLimit"),
            AllowedAddresses = body.Strings("allowedAddresses"),
        };
        body.ThrowIfInvalid();

        var created = await keys.CreateAsync(request, httpContext.RequestAborted);
        httpContext.Response.Headers.Location = $"{httpContext.Request.PathBase}{Prefix}/api-keys/{created.Key.Id:D}";
        return AdminJson.Ok(CreatedApiKeyResponse.From(created), StatusCodes.Status201Created);
    }

    // A revoked key stays, so that the log and the list still name it.
    private static async Task<IResult> RevokeKeyAsync(string id, HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        await keys.RevokeAsync(ManagementQuery.RouteId(id, nameof(id)), httpContext.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> ExpireKeyAsync(string id, HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        var keyId = ManagementQuery.RouteId(id, nameof(id));
        var body = httpContext.Request.ContentLength is 0 or null && !httpContext.Request.HasJsonContentType()
            ? null
            : await BodyReader.ReadAsync(httpContext.Request, "at");
        var at = body?.Moment("at");
        body?.ThrowIfInvalid();

        await keys.ExpireAsync(keyId, at, httpContext.RequestAborted);
        return AdminJson.Ok(await keys.FindAsync(keyId, httpContext.RequestAborted) ?? throw KeyNotFound(keyId));
    }

    // The new secret is in this answer only, as on create.
    private static async Task<IResult> RotateKeyAsync(string id, HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        var keyId = ManagementQuery.RouteId(id, nameof(id));
        var body = httpContext.Request.ContentLength is 0 or null && !httpContext.Request.HasJsonContentType()
            ? null
            : await BodyReader.ReadAsync(httpContext.Request, "overlapSeconds");
        var seconds = body?.Integer("overlapSeconds");
        body?.ThrowIfInvalid();

        var rotated = await keys.RotateAsync(keyId, seconds is { } value ? TimeSpan.FromSeconds(value) : null, httpContext.RequestAborted);
        return AdminJson.Ok(CreatedApiKeyResponse.From(rotated));
    }

    private static async Task<IResult> SetKeyAddressesAsync(string id, HttpContext httpContext, [FromServices] ApiKeyService keys)
    {
        ManagementQuery.Only(httpContext.Request);
        var keyId = ManagementQuery.RouteId(id, nameof(id));
        var body = await BodyReader.ReadAsync(httpContext.Request, "allowedAddresses");
        var addresses = body.Element("allowedAddresses", required: true) is { ValueKind: not JsonValueKind.Null } ? body.Strings("allowedAddresses") : null;
        body.ThrowIfInvalid();

        return AdminJson.Ok(await keys.SetAllowedAddressesAsync(keyId, addresses, httpContext.RequestAborted));
    }

    private static RoleRequest RoleRequest(BodyReader body)
    {
        var name = body.String("name", required: true);
        var description = body.String("description");
        List<PermissionGrant> grants = [];
        if (body.Element("grants", required: true) is { } array)
        {
            if (array.ValueKind != JsonValueKind.Array)
            {
                body.Error("grants", "'grants' is an array of { permission, constraints }.");
            }
            else
            {
                var index = 0;
                foreach (var item in array.EnumerateArray())
                {
                    if (Grant(item, $"grants[{index++}]", body) is { } grant)
                    {
                        grants.Add(grant);
                    }
                }
            }
        }

        return new RoleRequest(name ?? "", description, grants) { RequireTwoFactor = body.Boolean("requireTwoFactor") };
    }

    private static PermissionGrant? Grant(JsonElement item, string path, BodyReader body)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            body.Error(path, "A grant is an object with a permission and optional constraints.");
            return null;
        }

        var grant = new BodyReader(item, "permission", "constraints");
        var permission = grant.String("permission", required: true);
        var constraints = PermissionConstraints.None;
        if (grant.Element("constraints") is { ValueKind: not JsonValueKind.Null } value)
        {
            try
            {
                constraints = value.ValueKind == JsonValueKind.Object ? PermissionConstraints.FromJson(value.GetRawText()) : throw new JsonException();
            }
            catch (JsonException)
            {
                body.Error(path + ".constraints", "The constraints are an object of sites, locales, fields, rowRule and resources, and nothing else.");
            }
        }

        try
        {
            grant.ThrowIfInvalid();
        }
        catch (ValidationException exception)
        {
            foreach (var error in exception.Errors)
            {
                body.Error($"{path}.{error.Path}", error.Message);
            }

            return null;
        }

        return new PermissionGrant(permission!, constraints);
    }

    private static ApiKeyClass? ClassOf(BodyReader body) => body.String("class", required: true) switch
    {
        null => null,
        "delivery" => ApiKeyClass.Delivery,
        "preview" => ApiKeyClass.Preview,
        "management" => ApiKeyClass.Management,
        _ => Invalid(body),
    };

    private static ApiKeyClass? Invalid(BodyReader body)
    {
        body.Error("class", "The class is delivery, preview or management.");
        return null;
    }

    private static ValidationException KeyNotFound(Guid id) =>
        new([new ValidationError("id", ApiKeyErrorCodes.NotFound, $"There is no API key {id:D}.")]);
}
