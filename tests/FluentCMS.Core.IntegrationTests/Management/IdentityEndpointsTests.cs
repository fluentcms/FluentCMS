using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.IntegrationTests.Identity;
using FluentCMS.Core.IntegrationTests.Members;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// Users, invitations, roles with grants and API keys over HTTP on SQLite (#2786), and the rule that no caller hands out more
// than it holds.
public sealed class IdentityEndpointsTests(AdminFixture fixture) : IClassFixture<AdminFixture>
{
    [Fact]
    public async Task ARoleWithGrantsIsCreatedReadChangedAndDeleted()
    {
        var created = await fixture.PostAsync("roles", """
            { "name": "Reviewer", "description": "Reads pages", "grants": [
              { "permission": "content.page.read", "constraints": { "locales": ["EN"], "fields": ["title"] } },
              { "permission": "schema.read" } ] }
            """);

        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        var id = created.Json["id"]!.GetValue<string>();
        created.Headers.Location!.ToString().ShouldBe($"{AdminFixture.Root}roles/{id}");
        created.Json["builtIn"]!.GetValue<bool>().ShouldBeFalse();
        var grant = created.Json["grants"]!.AsArray()[0]!;
        grant["permission"]!.GetValue<string>().ShouldBe("content.page.read");
        grant["constraints"]!["locales"]!.AsArray().Select(locale => locale!.GetValue<string>()).ShouldBe(["en"]);
        created.Json["grants"]!.AsArray()[1]!["constraints"].ShouldBeNull();

        (await fixture.GetAsync($"roles/{id}")).Json["description"]!.GetValue<string>().ShouldBe("Reads pages");

        var updated = await fixture.PutAsync($"roles/{id}", """{ "name": "Reader", "grants": [ { "permission": "content.*.read" } ] }""");
        updated.Status.ShouldBe(HttpStatusCode.OK, updated.Body?.ToJsonString());
        updated.Json["name"]!.GetValue<string>().ShouldBe("Reader");
        updated.Json["description"].ShouldBeNull();
        updated.Json["grants"]!.AsArray().ShouldHaveSingleItem()!["permission"]!.GetValue<string>().ShouldBe("content.*.read");

        // role.updated says which grants came and went.
        var changed = Details(await RoleActivityAsync("role.updated", id));
        changed["added"].ShouldBe("content.*.read");
        changed["removed"]!.ShouldStartWith("content.page.read {");
        changed["removed"]!.ShouldContain("\"en\"");
        changed["removed"]!.ShouldEndWith("; schema.read");

        var listed = (await fixture.GetAsync("roles")).Json["items"]!.AsArray().Select(item => item!["name"]!.GetValue<string>()).ToList();
        listed.ShouldContain("Reader");
        listed.ShouldContain(BuiltInRoles.SuperAdminName);

        // The grants of a deleted role leave the cache of this instance.
        var cache = fixture.Host.Services.GetRequiredService<EffectiveGrantCache>();
        cache.Set(Guid.Parse(id), 1, []);
        (await fixture.DeleteAsync($"roles/{id}")).Status.ShouldBe(HttpStatusCode.NoContent);
        cache.TryGet(Guid.Parse(id), 1, out _).ShouldBeFalse();
        var gone = await fixture.GetAsync($"roles/{id}");
        gone.Status.ShouldBe(HttpStatusCode.NotFound);
        gone.Json["code"]!.GetValue<string>().ShouldBe("FCMS3040");
    }

    // Only a check of content passes a locale, so a locale limit on a grant that names no content permission is refused
    // (#3609); one whose pattern matches content as well is taken.
    [Fact]
    public async Task ALocaleLimitOnAGrantOutsideContentIsRefused()
    {
        var refused = await fixture.PostAsync("roles", """
            { "name": "Translators", "grants": [
              { "permission": "content.page.read", "constraints": { "locales": ["en"] } },
              { "permission": "users.manage", "constraints": { "locales": ["en"] } },
              { "permission": "schema.read", "constraints": { "locales": ["en"] } } ] }
            """);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.Json["errors"]!.AsArray().Select(error => (error!["path"]!.GetValue<string>(), error["code"]!.GetValue<string>()))
            .ShouldBe([("grants[1].constraints.locales", "FCMS3053"), ("grants[2].constraints.locales", "FCMS3053")], ignoreOrder: true);

        var taken = await fixture.PostAsync("roles", """
            { "name": "Translators", "grants": [
              { "permission": "content.*.read", "constraints": { "locales": ["en"] } },
              { "permission": "*", "constraints": { "locales": ["en"] } } ] }
            """);
        taken.Status.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task ARoleIsRefusedForAConstraintWithTheCharacterU0000()
    {
        var refused = await fixture.PostAsync("roles", """
            { "name": "Desk", "grants": [
              { "permission": "content.page.read", "constraints": { "fields": ["title", "a\u0000b"] } },
              { "permission": "content.page.read", "constraints": { "resources": ["a\u0000b"] } } ] }
            """);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.Json["errors"]!.AsArray().Select(error => (error!["path"]!.GetValue<string>(), error["code"]!.GetValue<string>()))
            .ShouldBe([("grants[0].constraints.fields", "FCMS3042"), ("grants[1].constraints.resources", "FCMS3042")], ignoreOrder: true);
    }

    [Fact]
    public async Task ARoleIsRefusedForWhatTheCatalogueAndTheRowRulesDoNotHave()
    {
        var refused = await fixture.PostAsync("roles", """
            { "name": "Broken", "grants": [
              { "permission": "nothing.here" },
              { "permission": "content.page.update", "constraints": { "rowRule": "no-such-rule" } },
              { "permission": "content.page.read", "constraints": { "sites": [] } },
              { "permission": "content.page.read", "constraints": { "resources": [] } } ] }
            """);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS3042");
        refused.Json["errors"]!.AsArray().Select(error => error!["path"]!.GetValue<string>())
            .ShouldBe(["grants[0].permission", "grants[1].constraints.rowRule", "grants[2].constraints.sites", "grants[3].constraints.resources"], ignoreOrder: true);

        var unknown = await fixture.PostAsync("roles", """{ "name": "Broken", "grants": [ { "permission": "content.page.read", "constraints": { "colour": "red" } } ] }""");
        unknown.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknown.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["path"]!.GetValue<string>().ShouldBe("grants[0].constraints");

        var superAdmin = await fixture.PutAsync($"roles/{BuiltInRoles.SuperAdmin:D}", """{ "name": "Super Admin", "grants": [] }""");
        superAdmin.Status.ShouldBe(HttpStatusCode.Conflict);
        superAdmin.Json["code"]!.GetValue<string>().ShouldBe("FCMS3043");

        var renamed = await fixture.PutAsync($"roles/{BuiltInRoles.Editor:D}", """{ "name": "Writer", "grants": [] }""");
        renamed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        renamed.Json["code"]!.GetValue<string>().ShouldBe("FCMS3041");

        (await fixture.DeleteAsync($"roles/{BuiltInRoles.Author:D}")).Json["code"]!.GetValue<string>().ShouldBe("FCMS3043");
    }

    // #3417: the rules a grant may name, read by whoever reads the catalogue, and refused as the catalogue refuses.
    [Theory]
    [InlineData(CorePermissions.RolesManage)]
    [InlineData(CorePermissions.UsersManage)]
    [InlineData(CorePermissions.ApiKeysManage)]
    [InlineData(CorePermissions.MembersManage)]
    public async Task EachReaderOfTheCatalogueReadsTheRowRules(string permission)
    {
        using var reader = await fixture.ClientWithAsync(permission);

        var rules = await fixture.GetAsync("permissions/row-rules", reader);

        rules.Status.ShouldBe(HttpStatusCode.OK, rules.Body?.ToJsonString());
        rules.Json.ToJsonString().ShouldBe($$"""{"items":[{"name":"{{AdminFixture.NamedRule}}","typeNames":["page","person"]},{"name":"{{AdminFixture.NewsRule}}","typeNames":["page"]},{"name":"{{BuiltInRoles.OwnEntriesRule}}","typeNames":null}]}""");
        (await fixture.GetAsync("permissions", reader)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ACallerWhoMayNotReadTheCatalogueIsRefusedTheRowRulesAlike()
    {
        using var reader = await fixture.ClientWithAsync(CorePermissions.SchemaRead, CorePermissions.SitesManage, "content.*.read");

        var catalogue = await fixture.GetAsync("permissions", reader);
        var rules = await fixture.GetAsync("permissions/row-rules", reader);

        catalogue.Status.ShouldBe(HttpStatusCode.Forbidden);
        rules.Status.ShouldBe(catalogue.Status, rules.Body?.ToJsonString());
        rules.Json["code"]!.GetValue<string>().ShouldBe(catalogue.Json["code"]!.GetValue<string>());
        rules.Json["items"].ShouldBeNull();
    }

    // #3443: a grant limited to another site, or of a role of another site, reads neither list in this site, and both in its own.
    [Fact]
    public async Task AGrantLimitedToAnotherSiteReadsTheCatalogueAndTheRowRulesOnlyThere()
    {
        Guid other;
        string slug;
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var site = await scope.ServiceProvider.GetRequiredService<SiteManager>().CreateAsync("Other", $"o-{Guid.NewGuid():N}", "en", TestContext.Current.CancellationToken);
            (other, slug) = (site.Id, site.Slug);
        }

        var limited = await fixture.CreateRoleAsync($$"""{ "name": "limited-{{Guid.NewGuid():N}}", "grants": [ { "permission": "roles.manage", "constraints": { "sites": ["{{other}}"] } } ] }""");
        var ofSite = await fixture.CreateRoleAsync($$"""{ "name": "of-site-{{Guid.NewGuid():N}}", "siteId": "{{other}}", "grants": [ { "permission": "roles.manage" } ] }""");
        foreach (var role in (string[])[limited, ofSite])
        {
            var user = await fixture.Host.CreateUserAsync(await fixture.RoleWithAsync(), cancellationToken: TestContext.Current.CancellationToken);
            (await fixture.PutAsync($"users/{user.Id:D}/roles/{role}")).Status.ShouldBe(HttpStatusCode.OK);
            using var caller = await fixture.Host.AsUserAsync(user);

            foreach (var path in (string[])["permissions", "permissions/row-rules"])
            {
                var here = await fixture.GetAsync(path, caller);
                here.Status.ShouldBe(HttpStatusCode.Forbidden, $"{path}: {here.Body?.ToJsonString()}");
                here.Json["code"]!.GetValue<string>().ShouldBe("FCMS3103");
            }

            caller.DefaultRequestHeaders.Add("X-Cms-Site", slug);
            foreach (var path in (string[])["permissions", "permissions/row-rules"])
            {
                var there = await fixture.GetAsync(path, caller);
                there.Status.ShouldBe(HttpStatusCode.OK, $"{path}: {there.Body?.ToJsonString()}");
                there.Json["items"]!.AsArray().ShouldNotBeEmpty();
            }
        }
    }

    // #3443: a row rule limits content rows, so it is refused beside any other permission, and on a content permission of a
    // type it is not registered for, which a pattern of every type is unless the rule is registered for each type.
    [Fact]
    public async Task ARowRuleIsRefusedBesideAPermissionItDoesNotLimit()
    {
        var refused = await fixture.PostAsync("roles", $$"""
            { "name": "Misfit {{Guid.NewGuid():N}}", "grants": [
              { "permission": "content.person.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "content.*.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "content.*.*", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "users.manage", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } },
              { "permission": "*", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } },
              { "permission": "*.*.update", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } },
              { "permission": "settings.mail.manage", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } } ] }
            """);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body?.ToJsonString());
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS3042");
        var errors = refused.Json["errors"]!.AsArray();
        errors.Select(error => error!["path"]!.GetValue<string>()).ShouldBe([.. Enumerable.Range(0, 7).Select(index => $"grants[{index}].constraints.rowRule")]);
        errors[1]!["message"]!.GetValue<string>().ShouldContain("'person'");
        errors[1]!["message"]!.GetValue<string>().ShouldNotContain("'page'");

        var fitting = await fixture.CreateRoleAsync($$"""
            { "name": "Fitting {{Guid.NewGuid():N}}", "grants": [
              { "permission": "content.page.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "content.page.*", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "content.*.read", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } },
              { "permission": "content.*.*", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } } ] }
            """);

        var changed = await fixture.PutAsync($"roles/{fitting}", $$"""{ "name": "Fitting {{Guid.NewGuid():N}}", "grants": [ { "permission": "content.person.read", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } } ] }""");
        changed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, changed.Body?.ToJsonString());
        changed.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["path"]!.GetValue<string>().ShouldBe("grants[0].constraints.rowRule");
        (await fixture.GetAsync($"roles/{fitting}")).Json["grants"]!.AsArray().Count.ShouldBe(4);
    }

    // A rule registered for each type by a rule of its own, and none on ContentItem, fits a pattern of every type.
    [Fact]
    public async Task ARowRuleRegisteredForEachTypeFitsAPatternOfEveryType()
    {
        var created = await fixture.PostAsync("roles", $$"""
            { "name": "Every type {{Guid.NewGuid():N}}", "grants": [
              { "permission": "content.*.update", "constraints": { "rowRule": "{{AdminFixture.NamedRule}}" } },
              { "permission": "content.*.*", "constraints": { "rowRule": "{{AdminFixture.NamedRule}}" } },
              { "permission": "content.person.read", "constraints": { "rowRule": "{{AdminFixture.NamedRule}}" } } ] }
            """);

        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        created.Json["grants"]!.AsArray().ShouldAllBe(grant => grant!["constraints"]!["rowRule"]!.GetValue<string>() == AdminFixture.NamedRule);
    }

    // A rule that does not fit is refused where an unknown one is: after the check of roles.manage, and before the check that
    // the caller holds what the role grants, so that neither tells a caller more than the other.
    [Fact]
    public async Task ARowRuleThatDoesNotFitIsRefusedInTheOrderOfAnUnknownOne()
    {
        using var outsider = await fixture.ClientWithAsync(CorePermissions.UsersManage, "content.*.*");
        using var manager = await fixture.ClientWithAsync(CorePermissions.RolesManage);

        foreach (var grant in (string[])[
            $$"""{ "permission": "content.person.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } }""",
            $$"""{ "permission": "users.manage", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } }""",
            """{ "permission": "content.page.update", "constraints": { "rowRule": "no-such-rule" } }"""])
        {
            var role = $$"""{ "name": "Ordered {{Guid.NewGuid():N}}", "grants": [ {{grant}} ] }""";
            var notManaging = await fixture.PostAsync("roles", role, outsider);
            notManaging.Status.ShouldBe(HttpStatusCode.Forbidden, grant);
            notManaging.Json["code"]!.GetValue<string>().ShouldBe("FCMS3103");
            var managing = await fixture.PostAsync("roles", role, manager);
            managing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, grant);
            managing.Json["code"]!.GetValue<string>().ShouldBe("FCMS3042");
        }

        var beyond = await fixture.PostAsync("roles", $$"""{ "name": "Beyond {{Guid.NewGuid():N}}", "grants": [ { "permission": "content.page.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } } ] }""", manager);
        beyond.Status.ShouldBe(HttpStatusCode.Forbidden);
        beyond.Json["code"]!.GetValue<string>().ShouldBe("FCMS3103");
    }

    // A grant stored before roles refused its rule is still read, gives its holder no permission beside content, and is kept
    // through an edit only by dropping it or its rule.
    [Fact]
    public async Task ARoleWithAStoredRowRuleThatDoesNotFitIsReadAndChangedOnlyWithoutIt()
    {
        var name = $"Stored {Guid.NewGuid():N}";
        var id = Guid.CreateVersion7();
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
            context.Add(new Role { Id = id, Name = name });
            context.AddRange(
                new RoleGrant { Id = Guid.CreateVersion7(), RoleId = id, Permission = CorePermissions.UsersManage, Constraints = new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule }.ToJson() },
                new RoleGrant { Id = Guid.CreateVersion7(), RoleId = id, Permission = "content.person.update", Constraints = new PermissionConstraints { RowRule = AdminFixture.NewsRule }.ToJson() },
                new RoleGrant { Id = Guid.CreateVersion7(), RoleId = id, Permission = "content.page.read" });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var read = await fixture.GetAsync($"roles/{id:D}");
        read.Status.ShouldBe(HttpStatusCode.OK, read.Body?.ToJsonString());
        read.Json["grants"]!.AsArray().Select(grant => grant!["constraints"]?["rowRule"]?.GetValue<string>()).ShouldBe([BuiltInRoles.OwnEntriesRule, AdminFixture.NewsRule, null], ignoreOrder: true);
        (await fixture.GetAsync("roles")).Json["items"]!.AsArray().ShouldContain(item => item!["id"]!.GetValue<string>() == id.ToString("D"));

        using var holder = await fixture.ClientForAsync(name);
        var users = await fixture.GetAsync("users", holder);
        users.Status.ShouldBe(HttpStatusCode.Forbidden, users.Body?.ToJsonString());
        (await fixture.GetAsync("content/page", holder)).Status.ShouldBe(HttpStatusCode.OK);

        var kept = await fixture.PutAsync($"roles/{id:D}", $$"""
            { "name": "{{name}}", "grants": [
              { "permission": "users.manage", "constraints": { "rowRule": "{{BuiltInRoles.OwnEntriesRule}}" } },
              { "permission": "content.person.update", "constraints": { "rowRule": "{{AdminFixture.NewsRule}}" } },
              { "permission": "content.page.read" } ] }
            """);
        kept.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, kept.Body?.ToJsonString());
        kept.Json["errors"]!.AsArray().Select(error => error!["path"]!.GetValue<string>()).ShouldBe(["grants[0].constraints.rowRule", "grants[1].constraints.rowRule"]);

        var dropped = await fixture.PutAsync($"roles/{id:D}", $$"""{ "name": "{{name}}", "grants": [ { "permission": "content.page.read" } ] }""");
        dropped.Status.ShouldBe(HttpStatusCode.OK, dropped.Body?.ToJsonString());
    }

    [Fact]
    public async Task AnInvitedUserGetsItsRolesAndIsManagedEndToEnd()
    {
        var roleId = await fixture.CreateRoleAsync("""{ "name": "Page editor", "grants": [ { "permission": "content.page.*" } ] }""");
        var email = $"{Guid.NewGuid():N}@example.com";

        var sent = await fixture.PostAsync("invitations", $$"""{ "email": "{{email}}", "roleIds": ["{{roleId}}"] }""");
        sent.Status.ShouldBe(HttpStatusCode.Created, sent.Body?.ToJsonString());
        sent.Json["email"]!.GetValue<string>().ShouldBe(email);
        var pending = (await fixture.GetAsync("invitations")).Json["items"]!.AsArray().Single(item => item!["email"]!.GetValue<string>() == email)!;
        pending["roleIds"]!.AsArray().Select(role => role!.GetValue<string>()).ShouldBe([roleId]);

        var message = fixture.Email.Sent.Last(item => item.To == email);
        message.TextBody.ShouldContain("/account/accept-invitation?token=");
        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var accepted = await scope.ServiceProvider.GetRequiredService<InvitationService>()
                .AcceptAsync(AdminFixture.TokenOf(message), email, "Correct-horse-battery-1", TestContext.Current.CancellationToken);
            accepted.Succeeded.ShouldBeTrue();
        }

        var found = await fixture.GetAsync($"users?search={Uri.EscapeDataString(email)}");
        found.Json["total"]!.GetValue<long>().ShouldBe(1);
        var user = found.Json["items"]!.AsArray().ShouldHaveSingleItem()!;
        var userId = user["id"]!.GetValue<string>();
        RoleIds(user).ShouldBe([roleId]);

        var changed = await fixture.PatchAsync($"users/{userId}", """{ "mustChangePassword": true }""");
        changed.Json["mustChangePassword"]!.GetValue<bool>().ShouldBeTrue();

        RoleIds((await fixture.DeleteAsync($"users/{userId}/roles/{roleId}")).Json).ShouldBeEmpty();
        RoleIds((await fixture.PutAsync($"users/{userId}/roles/{roleId}")).Json).ShouldBe([roleId]);
        (await fixture.PutAsync($"users/{userId}/roles/{roleId}")).Json["code"]!.GetValue<string>().ShouldBe("FCMS3050");

        (await fixture.PostAsync($"users/{userId}/deactivate")).Json["deactivatedAt"].ShouldNotBeNull();
        (await fixture.PostAsync($"users/{userId}/reactivate")).Json["deactivatedAt"].ShouldBeNull();
        (await fixture.GetAsync("invitations")).Json["items"]!.AsArray().ShouldNotContain(item => item!["email"]!.GetValue<string>() == email);
    }

    [Fact]
    public async Task ASearchForUsersWithTheCharacterU0000IsRefused()
    {
        var refused = await fixture.GetAsync("users?search=a%00b");
        refused.Status.ShouldBe(HttpStatusCode.BadRequest, refused.Body?.ToJsonString());
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS2204");
        refused.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["path"]!.GetValue<string>().ShouldBe("search");
    }

    // Identity's normalizer refuses a name or address of more than 256 characters that is not all ASCII (#3952): one
    // given to a user or an invitation is invalid. One test per path, so that each fails on
    // its own without the guard.
    private static readonly string TooLong = new('é', 300);

    // #4351: a search has at most as many characters as a name or an address.
    [Theory]
    [InlineData('é')]
    [InlineData('y')]
    public async Task ASearchForUsersOverTheLimitIsRefused(char character)
    {
        var refused = await fixture.GetAsync($"users?search={Uri.EscapeDataString(new string(character, 257))}");
        refused.Status.ShouldBe(HttpStatusCode.BadRequest, refused.Body?.ToJsonString());
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS2207");
        refused.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["path"]!.GetValue<string>().ShouldBe("search");
        (await fixture.GetAsync($"users?search={Uri.EscapeDataString(new string(character, 256))}")).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnInvitationToAnAddressTooLongToNormalizeIsRefusedAsInvalid()
    {
        var invited = await fixture.PostAsync("invitations", $$"""{ "email": "{{TooLong}}@example.com" }""");
        invited.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, invited.Body?.ToJsonString());
        invited.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(IdentityErrorCodes.InvalidEmail);
    }

    [Fact]
    public async Task AUserNameTooLongToNormalizeIsRefusedAsInvalid()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        var name = (await fixture.GetAsync($"users/{user.Id:D}")).Json["userName"]!.GetValue<string>();
        var renamed = await fixture.PatchAsync($"users/{user.Id:D}", $$"""{ "userName": "{{TooLong}}" }""");
        renamed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, renamed.Body?.ToJsonString());
        renamed.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["path"]!.GetValue<string>().ShouldBe("userName");
        (await fixture.GetAsync($"users/{user.Id:D}")).Json["userName"]!.GetValue<string>().ShouldBe(name);
    }

    [Fact]
    public async Task AUsersAddressTooLongToNormalizeIsRefusedAsInvalid()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        var readdressed = await fixture.PatchAsync($"users/{user.Id:D}", $$"""{ "email": "{{TooLong}}@example.com" }""");
        readdressed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, readdressed.Body?.ToJsonString());
        readdressed.Json["errors"]!.AsArray().ShouldHaveSingleItem()!["code"]!.GetValue<string>().ShouldBe(IdentityErrorCodes.InvalidEmail);
        (await fixture.GetAsync($"users/{user.Id:D}")).Json["email"]!.GetValue<string>().ShouldBe(user.Email);
    }

    [Fact]
    public async Task AnInvitationIsRevoked()
    {
        var sent = await fixture.PostAsync("invitations", $$"""{ "email": "{{Guid.NewGuid():N}}@example.com" }""");
        var id = sent.Json["id"]!.GetValue<string>();

        (await fixture.DeleteAsync($"invitations/{id}")).Status.ShouldBe(HttpStatusCode.NoContent);
        var again = await fixture.DeleteAsync($"invitations/{id}");
        again.Status.ShouldBe(HttpStatusCode.NotFound);
        again.Json["code"]!.GetValue<string>().ShouldBe("FCMS3048");
    }

    [Fact]
    public async Task ARoleIsNotDeletedWhileAUserOrAKeyThatIsNotRevokedHoldsIt()
    {
        var name = $"Holder {Guid.NewGuid():N}";
        var roleId = await fixture.CreateRoleAsync($$"""{ "name": "{{name}}", "grants": [ { "permission": "content.page.read" } ] }""");
        var user = await fixture.Host.CreateUserAsync(name, cancellationToken: TestContext.Current.CancellationToken);
        var key = await fixture.PostAsync("api-keys", $$"""{ "name": "Reader", "class": "delivery", "roleId": "{{roleId}}" }""");
        var keyId = key.Json["id"]!.GetValue<string>();

        var held = await fixture.DeleteAsync($"roles/{roleId}");
        held.Status.ShouldBe(HttpStatusCode.Conflict);
        held.Json["code"]!.GetValue<string>().ShouldBe("FCMS3044");

        (await fixture.DeleteAsync($"users/{user.Id:D}/roles/{roleId}")).Status.ShouldBe(HttpStatusCode.OK);
        (await fixture.DeleteAsync($"roles/{roleId}")).Status.ShouldBe(HttpStatusCode.Conflict);
        (await fixture.DeleteAsync($"api-keys/{keyId}")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.DeleteAsync($"roles/{roleId}")).Status.ShouldBe(HttpStatusCode.NoContent);

        // The holder lost the role with its event, and the key was revoked with its own, before the role went.
        await DrainOutboxAsync();
        var roleChanged = await fixture.GetAsync($"activity?action=user.role_changed&targetId={user.Id:D}");
        roleChanged.Json["items"]!.AsArray().ShouldContain(item => item!["details"]!["removed"]!.GetValue<string>() == roleId);
        (await fixture.GetAsync($"activity?action=api_key.revoked&targetId={keyId}")).Json["items"]!.AsArray().ShouldHaveSingleItem();
        (await fixture.GetAsync($"activity?action=role.deleted&targetId={roleId}")).Json["items"]!.AsArray().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AnApiKeyIsCreatedOnceListedUsedAndRevoked()
    {
        var created = await fixture.PostAsync("api-keys", $$"""
            { "name": "Site reader", "class": "delivery", "roleId": "{{BuiltInRoles.Editor:D}}", "siteIds": ["{{DefaultSite.Id:D}}"], "rateLimit": 100 }
            """);

        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        var id = created.Json["id"]!.GetValue<string>();
        var secret = created.Json["secret"]!.GetValue<string>();
        secret.ShouldStartWith("fcms_dk_");
        created.Json["class"]!.GetValue<string>().ShouldBe("delivery");

        var read = await fixture.GetAsync($"api-keys/{id}");
        read.Json["secret"].ShouldBeNull();
        read.Json["siteIds"]!.AsArray().Select(site => site!.GetValue<string>()).ShouldBe([DefaultSite.Id.ToString("D")]);
        (await fixture.GetAsync("api-keys")).Json["items"]!.AsArray().ShouldContain(item => item!["id"]!.GetValue<string>() == id);

        using var delivery = fixture.Host.CreateClient();
        delivery.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", secret);
        (await delivery.GetAsync(new Uri("/api/delivery/v1/page", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var expired = await fixture.PostAsync($"api-keys/{id}/expire", """{ "at": "2099-01-01T00:00:00Z" }""");
        expired.Json["expiresAt"]!.GetValue<DateTimeOffset>().ShouldBe(new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero));

        (await fixture.DeleteAsync($"api-keys/{id}")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await delivery.GetAsync(new Uri("/api/delivery/v1/page", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.GetAsync($"api-keys/{id}")).Json["revokedAt"].ShouldNotBeNull();
    }

    [Fact]
    public async Task AKeyIsLimitedToItsAddressesAndRotatedWithAnOverlap()
    {
        var created = await fixture.PostAsync("api-keys", $$"""
            { "name": "Office reader", "class": "delivery", "roleId": "{{BuiltInRoles.Editor:D}}", "allowedAddresses": ["203.0.113.0/24"] }
            """);
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body?.ToJsonString());
        var id = created.Json["id"]!.GetValue<string>();
        var secret = created.Json["secret"]!.GetValue<string>();
        created.Json["allowedAddresses"]!.AsArray().Select(item => item!.GetValue<string>()).ShouldBe(["203.0.113.0/24"]);

        (await DeliveryAsync(secret, "203.0.113.7")).StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var refused = await DeliveryAsync(secret, "192.0.2.7"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("FCMS3016");
        }

        var invalid = await fixture.PutAsync($"api-keys/{id}/allowed-addresses", """{ "allowedAddresses": ["192.0.2.1/24"] }""");
        invalid.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        invalid.Body!.ToJsonString().ShouldContain("FCMS3024");
        (await fixture.PutAsync($"api-keys/{id}/allowed-addresses", "{}")).Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var opened = await fixture.PutAsync($"api-keys/{id}/allowed-addresses", """{ "allowedAddresses": null }""");
        opened.Status.ShouldBe(HttpStatusCode.OK, opened.Body?.ToJsonString());
        opened.Json["allowedAddresses"].ShouldBeNull();
        (await DeliveryAsync(secret, "192.0.2.7")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var rotated = await fixture.PostAsync($"api-keys/{id}/rotate");
        rotated.Status.ShouldBe(HttpStatusCode.OK, rotated.Body?.ToJsonString());
        var next = rotated.Json["secret"]!.GetValue<string>();
        next.ShouldNotBe(secret);
        rotated.Json["previousKeyExpiresAt"].ShouldNotBeNull();
        (await DeliveryAsync(secret, "192.0.2.7")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await DeliveryAsync(next, "192.0.2.7")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fixture.GetAsync($"api-keys/{id}")).Json["secret"].ShouldBeNull();

        var now = await fixture.PostAsync($"api-keys/{id}/rotate", """{ "overlapSeconds": 0 }""");
        now.Json["previousKeyExpiresAt"].ShouldBeNull();
        (await DeliveryAsync(next, "192.0.2.7")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await DeliveryAsync(now.Json["secret"]!.GetValue<string>(), "192.0.2.7")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var tooLong = await fixture.PostAsync($"api-keys/{id}/rotate", """{ "overlapSeconds": 999999999 }""");
        tooLong.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        tooLong.Body!.ToJsonString().ShouldContain("FCMS3026");

        // The range a rotation takes is in every answer of the key, the list's included: up to RotationOverlap, a day here.
        var longest = (await fixture.GetAsync($"api-keys/{id}")).Json["maxOverlapSeconds"]!.GetValue<int>();
        longest.ShouldBe(86400);
        (await fixture.GetAsync("api-keys")).Json["items"]!.AsArray().Single(item => item!["id"]!.GetValue<string>() == id)!["maxOverlapSeconds"]!.GetValue<int>().ShouldBe(longest);
        (now.Json["maxOverlapSeconds"]!.GetValue<int>(), created.Json["maxOverlapSeconds"]!.GetValue<int>()).ShouldBe((longest, longest));
        (await fixture.PostAsync($"api-keys/{id}/rotate", $$"""{ "overlapSeconds": {{longest}} }""")).Status.ShouldBe(HttpStatusCode.OK);
        (await fixture.PostAsync($"api-keys/{id}/rotate", $$"""{ "overlapSeconds": {{longest + 1}} }""")).Json["code"]!.GetValue<string>().ShouldBe("FCMS3026");

        (await fixture.DeleteAsync($"api-keys/{id}")).Status.ShouldBe(HttpStatusCode.NoContent);
        var revoked = await fixture.PostAsync($"api-keys/{id}/rotate");
        revoked.Status.ShouldBe(HttpStatusCode.Conflict);
        revoked.Json["code"]!.GetValue<string>().ShouldBe("FCMS3025");
    }

    // #3570: a rotation checks apikeys.manage before the overlap it asks for, as a create checks it before the ids it names.
    [Fact]
    public async Task ACallerWithoutThePermissionIsRefusedARotationWhateverOverlapItAsksFor()
    {
        var created = await fixture.PostAsync("api-keys", $$"""{ "name": "Rotated by another", "class": "delivery", "roleId": "{{BuiltInRoles.Editor:D}}" }""");
        using var reader = await fixture.ClientWithAsync("content.page.read");

        foreach (var id in new[] { created.Json["id"]!.GetValue<string>(), Guid.CreateVersion7().ToString("D") })
        {
            var refused = await fixture.PostAsync($"api-keys/{id}/rotate", """{ "overlapSeconds": 999999999 }""", reader);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.Body?.ToJsonString());
            refused.Body!.ToJsonString().ShouldNotContain("FCMS3026");
        }
    }

    [Fact]
    public async Task ACallerWithThePermissionIsRefusedALongerOverlapOnlyForAKeyInItsReach()
    {
        var roleName = await fixture.RoleWithAsync(CorePermissions.ApiKeysManage, "content.page.read");
        var roleId = (await fixture.GetAsync("roles")).Json["items"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == roleName)!["id"]!.GetValue<string>();
        var bound = await fixture.PostAsync("api-keys", $$"""{ "name": "Site key manager", "class": "management", "roleId": "{{roleId}}", "siteIds": ["{{DefaultSite.Id:D}}"] }""");
        var within = await fixture.PostAsync("api-keys", $$"""{ "name": "In the site", "class": "delivery", "roleId": "{{roleId}}", "siteIds": ["{{DefaultSite.Id:D}}"] }""");
        var beyond = await fixture.PostAsync("api-keys", $$"""{ "name": "Of the instance", "class": "delivery", "roleId": "{{roleId}}" }""");
        using var key = fixture.Host.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", bound.Json["secret"]!.GetValue<string>());
        const string tooLong = """{ "overlapSeconds": 999999999 }""";

        var refused = await fixture.PostAsync($"api-keys/{within.Json["id"]!.GetValue<string>()}/rotate", tooLong, key);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body?.ToJsonString());
        refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS3026");

        var hidden = await fixture.PostAsync($"api-keys/{beyond.Json["id"]!.GetValue<string>()}/rotate", tooLong, key);
        hidden.Status.ShouldBe(HttpStatusCode.NotFound, hidden.Body?.ToJsonString());
        hidden.Json["code"]!.GetValue<string>().ShouldBe("FCMS3015");
    }

    private async Task<HttpResponseMessage> DeliveryAsync(string secret, string address)
    {
        var server = (TestServer)fixture.Host.Services.GetRequiredService<IServer>();
        using var client = new HttpClient(server.CreateHandler(context => context.Connection.RemoteIpAddress = IPAddress.Parse(address))) { BaseAddress = server.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/delivery/v1/page", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", secret);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    // A body is described for the OpenAPI document without a media type, so routing leaves another one to the route.
    [Fact]
    public async Task ABodyOfAnotherMediaTypeIsTheRoutesProblemAndAnOptionalOneMayBeLeftOut()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(AdminFixture.Root + "invitations", UriKind.Relative))
        {
            Content = new StringContent("email=ada@example.com", Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        using var refused = await fixture.Admin.SendAsync(request, TestContext.Current.CancellationToken);

        refused.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        refused.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        var key = await fixture.Host.CreateApiKeyAsync(ApiKeyClass.Delivery, BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        var expired = await fixture.PostAsync($"api-keys/{key.Id:D}/expire");
        expired.Status.ShouldBe(HttpStatusCode.OK, expired.Body?.ToJsonString());
        expired.Json["expiresAt"].ShouldNotBeNull();
    }

    [Fact]
    public async Task TheSessionsOfAUserAreListedAndEnded()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        using var client = await fixture.Host.AsUserAsync(user);
        (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.OK);

        var sessions = await fixture.GetAsync($"users/{user.Id:D}/sessions");
        var session = sessions.Json["items"]!.AsArray().ShouldHaveSingleItem()!;
        session["clientId"]!.GetValue<string>().ShouldBe(FluentCmsTestHost.OAuthClientId);
        var sessionId = session["id"]!.GetValue<string>();
        (await fixture.GetAsync("me/sessions", client)).Json["items"]!.AsArray().ShouldHaveSingleItem()!["id"]!.GetValue<string>().ShouldBe(sessionId);

        (await fixture.DeleteAsync($"users/{user.Id:D}/sessions/{sessionId}")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.DeleteAsync($"users/{user.Id:D}/sessions/{sessionId}")).Json["code"]!.GetValue<string>().ShouldBe("FCMS3047");

        // One row for the end, of the administrator, naming the session; the refused second call writes none (#3207).
        var ended = await SessionEndedAsync(user.Id);
        ended.ActorType.ShouldBe(PrincipalKind.AdminUser);
        ended.ActorId.ShouldNotBe(user.Id);
        ended.SiteId.ShouldBeNull();
        Details(ended)["reason"].ShouldBe(SessionEndReasons.Revoked);
        Details(ended)["session"].ShouldBe(sessionId);
    }

    [Fact]
    public async Task AUserEndsItsOwnSession()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.AuthorName, cancellationToken: TestContext.Current.CancellationToken);
        using var client = await fixture.Host.AsUserAsync(user);
        var sessionId = (await fixture.GetAsync("me/sessions", client)).Json["items"]!.AsArray().ShouldHaveSingleItem()!["id"]!.GetValue<string>();

        (await fixture.DeleteAsync($"me/sessions/{sessionId}", client)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.Unauthorized);

        var ended = await SessionEndedAsync(user.Id);
        ended.ActorType.ShouldBe(PrincipalKind.AdminUser);
        ended.ActorId.ShouldBe(user.Id);
        Details(ended)["reason"].ShouldBe(SessionEndReasons.Revoked);
        Details(ended)["session"].ShouldBe(sessionId);
        ended.Details!.ShouldNotContain(client.DefaultRequestHeaders.Authorization!.Parameter!);
    }

    // Every session of the user ends in one call, as one row; ending none is no error and writes none. The user stays active.
    [Fact]
    public async Task EverySessionOfAUserIsEndedAtOnce()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        var path = $"users/{user.Id:D}/sessions";
        (await fixture.DeleteAsync(path)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await SessionsEndedAsync(user.Id)).ShouldBeEmpty();

        using var first = await fixture.Host.AsUserAsync(user);
        using var second = await fixture.Host.AsUserAsync(user);
        (await fixture.GetAsync(path)).Json["items"]!.AsArray().Count.ShouldBe(2);

        (await fixture.DeleteAsync(path)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAsync("me", first)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.GetAsync("me", second)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.GetAsync(path)).Json["items"]!.AsArray().ShouldBeEmpty();
        (await fixture.GetAsync($"users/{user.Id:D}")).Json["deactivatedAt"].ShouldBeNull();

        var ended = await SessionEndedAsync(user.Id);
        ended.ActorType.ShouldBe(PrincipalKind.AdminUser);
        ended.ActorId.ShouldNotBe(user.Id);
        Details(ended)["reason"].ShouldBe(SessionEndReasons.Revoked);
        Details(ended).GetValueOrDefault("session").ShouldBeNull();

        var unknown = await fixture.DeleteAsync($"users/{Guid.NewGuid():D}/sessions");
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        unknown.Json["code"]!.GetValue<string>().ShouldBe("FCMS3046");
    }

    // The browser's sign-in to the hosted pages ends with the sessions, so no client gets new tokens there without the
    // password, and so does a reset link that was mailed. The end is the one row, with its own reason (#4231).
    [Fact]
    public async Task EndingEverySessionOfAUserEndsItsBrowserSignInAndItsResetLink()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        using var browser = new HostedPagesBrowser(fixture.Host, "10.9.0.1");
        browser.SetCookie(await fixture.Host.SignInCookieAsync(user));
        (await AuthorizeSilentlyAsync(browser)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?code=");

        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<CmsUserManager>();
            var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
            var link = await users.GeneratePasswordResetTokenAsync(stored);
            (await fixture.DeleteAsync($"users/{user.Id:D}/sessions")).Status.ShouldBe(HttpStatusCode.NoContent);
            (await AuthorizeSilentlyAsync(browser)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?error=login_required");

            await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Entry(stored).ReloadAsync(TestContext.Current.CancellationToken);
            (await users.ResetPasswordAsync(stored, link, "Correct-Horse-Battery-9")).Errors.ShouldHaveSingleItem().Code.ShouldBe("InvalidToken");
        }

        Details(await SessionEndedAsync(user.Id))["reason"].ShouldBe(SessionEndReasons.Revoked);

        // With nothing live, a sign-in in a browser still ends, and writes no row.
        browser.SetCookie(await fixture.Host.SignInCookieAsync(user));
        (await fixture.DeleteAsync($"users/{user.Id:D}/sessions")).Status.ShouldBe(HttpStatusCode.NoContent);
        (await AuthorizeSilentlyAsync(browser)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?error=login_required");
        (await SessionsEndedAsync(user.Id)).ShouldHaveSingleItem();
    }

    // Ending them needs users.manage and every grant of the user's roles, as ending one does.
    [Fact]
    public async Task EndingEverySessionOfAUserIsRefusedWithoutTheReachOverIt()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: TestContext.Current.CancellationToken);
        using var session = await fixture.Host.AsUserAsync(user);
        using var outsider = await fixture.ClientWithAsync(CorePermissions.RolesManage);
        using var manager = await fixture.ClientWithAsync(CorePermissions.UsersManage);
        using var visitor = fixture.Host.CreateSecureClient();
        var path = $"users/{user.Id:D}/sessions";

        foreach (var caller in (HttpClient[])[outsider, manager])
        {
            var refused = await fixture.DeleteAsync(path, caller);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden);
            refused.Json["code"]!.GetValue<string>().ShouldBe("FCMS3103");
        }

        (await fixture.DeleteAsync(path, visitor)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.GetAsync("me", session)).Status.ShouldBe(HttpStatusCode.OK);
        (await SessionsEndedAsync(user.Id)).ShouldBeEmpty();
    }

    // A caller who ends its own keeps the session its request came with, so the admin it works in stays signed in: its
    // refresh token carries the security stamp, which therefore stays. The sign-in of every other browser ends (#3997).
    [Fact]
    public async Task ACallerWhoEndsItsOwnSessionsKeepsTheOneItCallsWith()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: TestContext.Current.CancellationToken);
        using var other = await fixture.Host.AsUserAsync(user);
        var tokens = await fixture.Host.SignInAsync(user);
        using var self = fixture.Host.CreateSecureClient();
        self.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var browser = new HostedPagesBrowser(fixture.Host, "10.9.0.2");
        browser.SetCookie(await fixture.Host.SignInCookieAsync(user));
        var path = $"users/{user.Id:D}/sessions";
        (await fixture.GetAsync("me/sessions", self)).Json["items"]!.AsArray().Count.ShouldBe(2);

        (await fixture.DeleteAsync(path, self)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAsync("me", self)).Status.ShouldBe(HttpStatusCode.OK);
        (await fixture.GetAsync("me", other)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await fixture.GetAsync(path, self)).Json["items"]!.AsArray().ShouldHaveSingleItem();

        (await fixture.DeleteAsync(path, self)).Status.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAsync("me", self)).Status.ShouldBe(HttpStatusCode.OK);
        var ended = (await SessionsEndedAsync(user.Id)).ShouldHaveSingleItem();
        ended.ActorId.ShouldBe(user.Id);
        Details(ended)["reason"].ShouldBe(SessionEndReasons.Revoked);

        var refreshed = await MemberFixture.TokenAsync(fixture.Host, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = FluentCmsTestHost.OAuthClientId,
            ["refresh_token"] = tokens.RefreshToken!,
        });
        refreshed.Status.ShouldBe(HttpStatusCode.OK, refreshed.Body?.ToJsonString());
        (await AuthorizeSilentlyAsync(browser)).ShouldStartWith(FluentCmsTestHost.OAuthRedirectUri + "?error=login_required");
    }

    // A new security stamp ends every session of the user, and is a row of the administrator with its reason only when a
    // session was live (#3207, #3531): another change of the stamp, a removed login and a deactivation.
    [Fact]
    public async Task TheEndOfEverySessionOfAUserIsARowWithItsReasonOnlyWhenOneWasLive()
    {
        var user = await fixture.Host.CreateUserAsync(BuiltInRoles.EditorName, cancellationToken: TestContext.Current.CancellationToken);
        (await fixture.PatchAsync($"users/{user.Id:D}", $$"""{ "userName": "{{Guid.NewGuid():N}}@example.com" }""")).Status.ShouldBe(HttpStatusCode.OK);
        (await SessionsEndedAsync(user.Id)).ShouldBeEmpty();

        using (var client = await fixture.Host.AsUserAsync(user))
        {
            (await fixture.PatchAsync($"users/{user.Id:D}", $$"""{ "userName": "{{Guid.NewGuid():N}}@example.com" }""")).Status.ShouldBe(HttpStatusCode.OK);
            (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        }

        await using (var scope = fixture.Host.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<CmsUserManager>();
            (await users.AddLoginAsync((await users.FindByIdAsync(user.Id.ToString()))!, new Microsoft.AspNetCore.Identity.UserLoginInfo("corp", Guid.NewGuid().ToString("N"), "Corp"))).Succeeded.ShouldBeTrue();
        }

        using (var client = await fixture.Host.AsUserAsync(user))
        {
            (await fixture.DeleteAsync($"users/{user.Id:D}/logins/corp")).Status.ShouldBe(HttpStatusCode.NoContent);
            (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var client = await fixture.Host.AsUserAsync(user))
        {
            (await fixture.PostAsync($"users/{user.Id:D}/deactivate")).Status.ShouldBe(HttpStatusCode.OK);
            (await fixture.GetAsync("me", client)).Status.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var ended = await SessionsEndedAsync(user.Id);
        ended.Select(row => Details(row)["reason"]).ShouldBe([SessionEndReasons.SecurityChanged, SessionEndReasons.LoginRemoved, SessionEndReasons.Deactivated], ignoreOrder: true);
        ended.ShouldAllBe(row => row.ActorType == PrincipalKind.AdminUser && row.ActorId != user.Id && row.SiteId == null);
    }

    [Fact]
    public async Task ACallerHandsOutNoRoleThatGrantsMoreThanItHolds()
    {
        using var manager = await fixture.ClientWithAsync(CorePermissions.UsersManage, CorePermissions.RolesManage, "content.page.read");

        (await fixture.PostAsync("roles", """{ "name": "Everything", "grants": [ { "permission": "*" } ] }""", manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PostAsync("roles", """{ "name": "Pages, all fields", "grants": [ { "permission": "content.page.update" } ] }""", manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        var narrower = await fixture.CreateRoleAsync($$"""{ "name": "Page reader {{Guid.NewGuid():N}}", "grants": [ { "permission": "content.page.read", "constraints": { "fields": ["title"] } } ] }""", manager);

        var email = $"{Guid.NewGuid():N}@example.com";
        (await fixture.PostAsync("invitations", $$"""{ "email": "{{email}}", "roleIds": ["{{BuiltInRoles.SuperAdmin:D}}"] }""", manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PostAsync("invitations", $$"""{ "email": "{{email}}", "roleIds": ["{{narrower}}"] }""", manager)).Status.ShouldBe(HttpStatusCode.Created);

        var author = await fixture.Host.CreateUserAsync(BuiltInRoles.AuthorName, cancellationToken: TestContext.Current.CancellationToken);
        (await fixture.PutAsync($"users/{author.Id:D}/roles/{BuiltInRoles.SuperAdmin:D}", client: manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PostAsync($"users/{author.Id:D}/deactivate", client: manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PatchAsync($"users/{author.Id:D}", """{ "email": "taken-over@example.com" }""", manager)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PutAsync($"roles/{BuiltInRoles.Editor:D}", """{ "name": "Editor", "grants": [] }""", manager)).Status.ShouldBe(HttpStatusCode.Forbidden);

        var reader = await fixture.Host.CreateUserAsync(BuiltInRoles.PublicName, cancellationToken: TestContext.Current.CancellationToken);
        (await fixture.PutAsync($"users/{reader.Id:D}/roles/{narrower}", client: manager)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AKeyBoundToASiteNeverMintsAWiderKey()
    {
        var roleName = await fixture.RoleWithAsync(CorePermissions.ApiKeysManage, "content.page.read");
        var roleId = (await fixture.GetAsync("roles")).Json["items"]!.AsArray().Single(item => item!["name"]!.GetValue<string>() == roleName)!["id"]!.GetValue<string>();
        var bound = await fixture.PostAsync("api-keys", $$"""{ "name": "Site admin key", "class": "management", "roleId": "{{roleId}}", "siteIds": ["{{DefaultSite.Id:D}}"] }""");
        var unbound = await fixture.PostAsync("api-keys", $$"""{ "name": "Instance key", "class": "delivery", "roleId": "{{roleId}}" }""");
        using var key = fixture.Host.CreateClient();
        key.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", bound.Json["secret"]!.GetValue<string>());

        var wider = await fixture.PostAsync("api-keys", $$"""{ "name": "Wider", "class": "delivery", "roleId": "{{roleId}}" }""", key);
        wider.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await fixture.PostAsync("api-keys", $$"""{ "name": "More", "class": "delivery", "roleId": "{{BuiltInRoles.Editor:D}}", "siteIds": ["{{DefaultSite.Id:D}}"] }""", key))
            .Status.ShouldBe(HttpStatusCode.Forbidden);
        var within = await fixture.PostAsync("api-keys", $$"""{ "name": "Same", "class": "delivery", "roleId": "{{roleId}}", "siteIds": ["{{DefaultSite.Id:D}}"], "typeNames": ["page"] }""", key);
        within.Status.ShouldBe(HttpStatusCode.Created, within.Body?.ToJsonString());

        var listed = (await fixture.GetAsync("api-keys", key)).Json["items"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()).ToList();
        listed.ShouldContain(within.Json["id"]!.GetValue<string>());
        listed.ShouldNotContain(unbound.Json["id"]!.GetValue<string>());
        (await fixture.DeleteAsync($"api-keys/{unbound.Json["id"]!.GetValue<string>()}", key)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task<ActivityRow> RoleActivityAsync(string action, string roleId)
    {
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().AsNoTracking()
            .SingleAsync(row => row.Action == action && row.TargetId == roleId, TestContext.Current.CancellationToken);
    }

    // Where an authorize request with prompt=none sends the browser.
    private static async Task<string> AuthorizeSilentlyAsync(HostedPagesBrowser browser)
    {
        using var response = await browser.GetAsync("/connect/authorize" + MemberPagesTests.AuthorizeRequest.Query(FluentCmsTestHost.OAuthClientId, "openid management") + "&prompt=none");
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return response.Headers.Location!.OriginalString;
    }

    private async Task<ActivityRow> SessionEndedAsync(Guid userId)
    {
        await DrainOutboxAsync();
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().AsNoTracking()
            .SingleAsync(row => row.Action == "user.sessions_ended" && row.TargetId == userId.ToString("D"), TestContext.Current.CancellationToken);
    }

    private async Task<List<ActivityRow>> SessionsEndedAsync(Guid userId)
    {
        await DrainOutboxAsync();
        await using var scope = fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<ActivityRow>().AsNoTracking()
            .Where(row => row.Action == "user.sessions_ended" && row.TargetId == userId.ToString("D"))
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static Dictionary<string, string?> Details(ActivityRow row) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(row.Details ?? "{}")!;

    private static List<string> RoleIds(JsonNode user) => [.. user["roles"]!.AsArray().Select(role => role!["id"]!.GetValue<string>())];

    private async Task DrainOutboxAsync()
    {
        while (true)
        {
            await using var scope = fixture.Host.Services.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<JobExecutor>().RunNextAsync(OutboxDrainJob.Queue, "test", TestContext.Current.CancellationToken))
            {
                return;
            }
        }
    }
}
