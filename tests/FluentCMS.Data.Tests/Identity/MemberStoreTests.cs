using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Authorization;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Events;
using FluentCMS.Sites;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FluentCMS.Data.Tests.Identity;

// The member tables on every provider: Identity's store over them, what the database keeps unique and removes with a
// member, the search of the member list, and the one query in which the evaluator reads a member's groups and roles.
public sealed class MemberStoreTests : IDisposable
{
    private static readonly AccessTarget InSiteA = new(ServiceDatabase.SiteA, null);
    private static readonly AccessTarget InSiteB = new(ServiceDatabase.SiteB, null);

    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task AMemberWithItsLoginsAndTokensRoundTripsApartFromTheAdminUsers()
    {
        var member = await CreateMemberAsync("mia@example.com", Password);
        var admin = await _fixture.CreateUserAsync("mia");
        await MembersAsync(async members =>
        {
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            Succeeded(await members.AddLoginAsync(stored, new UserLoginInfo("google", "mia-key", "Google")));
            Succeeded(await members.SetAuthenticationTokenAsync(stored, "google", "refresh", "opaque"));
            return true;
        });

        // The same provider and key on an admin user is another row, of another table.
        await _fixture.UsersAsync(async users =>
        {
            Succeeded(await users.AddLoginAsync((await users.FindByIdAsync(admin.Id.ToString("D")))!, new UserLoginInfo("google", "mia-key", "Google")));
            return true;
        });

        await MembersAsync(async members =>
        {
            var read = (await members.FindByEmailAsync("Mia@Example.com")).ShouldNotBeNull();
            read.Id.ShouldBe(member.Id);
            read.CreatedAt.ShouldBe(Start);
            read.UserName.ShouldBe("mia@example.com");
            read.LockoutEnabled.ShouldBeTrue();
            read.TwoFactorEnabled.ShouldBeFalse();
            read.EmailConfirmed.ShouldBeFalse();
            (await members.FindByNameAsync("MIA@example.com")).ShouldNotBeNull().Id.ShouldBe(member.Id);
            (await members.FindByLoginAsync("google", "mia-key")).ShouldNotBeNull().Id.ShouldBe(member.Id);
            (await members.CheckPasswordAsync(read, Password)).ShouldBeTrue();
            (await members.GetLoginsAsync(read)).ShouldHaveSingleItem().ProviderDisplayName.ShouldBe("Google");
            (await members.GetAuthenticationTokenAsync(read, "google", "refresh")).ShouldBe("opaque");
            (await members.GetClaimsAsync(read)).ShouldBeEmpty();
            (await members.FindByEmailAsync("mia")).ShouldBeNull();
            return true;
        });

        _fixture.Read(context => context.Set<CmsMemberLogin>().Count()).ShouldBe(1);
        _fixture.Read(context => context.Set<IdentityUserLogin<Guid>>().Single().UserId).ShouldBe(admin.Id);
        (await _fixture.UsersAsync(users => users.FindByEmailAsync("mia@example.com"))).ShouldNotBeNull().Id.ShouldBe(admin.Id);
    }

    // #2993: a member's external logins. Linking and removing are events with activity rows, a login is one member's, and
    // the removal of several is one save with one new security stamp.
    [Fact]
    public async Task LinkingAndRemovingALoginAreEventsAndARemovalGivesANewSecurityStamp()
    {
        using var fixture = new IdentityFixture(activity: true);
        var member = new CmsMember { Email = "lin@example.com", EmailConfirmed = true };
        var other = new CmsMember { Email = "leo@example.com" };
        var stamp = await fixture.WithAsync(async services =>
        {
            var members = services.GetRequiredService<MemberManager>();
            Succeeded(await members.CreateAsync(member));
            Succeeded(await members.CreateAsync(other));
            Succeeded(await members.AddLoginAsync(member, new UserLoginInfo("google", "lin-google", "Google")));
            Succeeded(await members.AddLoginAsync(member, new UserLoginInfo("github", "lin-github", "GitHub")));

            // The login is the first member's: the key of the table refuses it to another.
            (await members.AddLoginAsync(other, new UserLoginInfo("google", "lin-google", "Google"))).Succeeded.ShouldBeFalse();
            return (await members.FindByIdAsync(member.Id.ToString("D")))!.SecurityStamp;
        });

        await fixture.WithAsync(async services =>
        {
            var members = services.GetRequiredService<MemberManager>();
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            Succeeded(await members.RemoveLoginsAsync(stored, await members.GetLoginsAsync(stored)));
            stored.SecurityStamp.ShouldNotBe(stamp);
            (await members.GetLoginsAsync(stored)).ShouldBeEmpty();
            (await members.FindByLoginAsync("google", "lin-google")).ShouldBeNull();
            return true;
        });

        fixture.Read(context => context.Set<CmsMemberLogin>().Count()).ShouldBe(0);
        await fixture.WithAsync(services => services.GetRequiredService<OutboxDrainer>().DrainAsync(Token));
        var rows = fixture.ActivityRows().Where(row => row.TargetId == member.Id.ToString("D")).ToList();
        rows.Where(row => row.Action == "member.login_linked").Select(Provider).ShouldBe(["google", "github"], ignoreOrder: true);
        rows.Where(row => row.Action == "member.login_unlinked").Select(Provider).ShouldBe(["google", "github"], ignoreOrder: true);
        rows.ShouldAllBe(row => row.SiteId == null && row.TargetType == "member");
    }

    // #4239: a change that ends the sessions revokes them with every token of the member in its transaction, so a change that
    // is rolled back ends none. Another member's, and those of a change that ends none, are left.
    [Theory]
    [InlineData(SessionEndReasons.Deactivated)]
    [InlineData(SessionEndReasons.Deleted)]
    public async Task AChangeThatEndsTheSessionsAndTheirEndAreOneTransaction(string reason)
    {
        using var fixture = new IdentityFixture(activity: true);
        var member = new CmsMember { Email = "mia@example.com", EmailConfirmed = true };
        var other = new CmsMember { Email = "ann@example.com", EmailConfirmed = true };
        await fixture.WithAsync(async services =>
        {
            var members = services.GetRequiredService<MemberManager>();
            Succeeded(await members.CreateAsync(member));
            Succeeded(await members.CreateAsync(other));
            return true;
        });
        await SessionAsync(fixture, member);
        await SessionAsync(fixture, other);

        await fixture.WithAsync(async services =>
        {
            var members = services.GetRequiredService<MemberManager>();
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            stored.DisplayName = "Mia";
            Succeeded(await members.UpdateAsync(stored));
            return true;
        });
        (await StatusesAsync(fixture, member)).ShouldBe([Statuses.Valid, Statuses.Valid, Statuses.Valid]);

        await Should.ThrowAsync<TimeoutException>(() => fixture.WithAsync(services => services.GetRequiredService<IdentityChanges>().RunAsync<bool>(
            async () =>
            {
                await ChangeAsync(services);
                throw new TimeoutException("Rolls back for the test.");
            },
            Token)));
        (await StatusesAsync(fixture, member)).ShouldBe([Statuses.Valid, Statuses.Valid, Statuses.Valid]);
        fixture.Read(context => context.Set<CmsMember>().Count(row => row.DeactivatedAt == null)).ShouldBe(2);

        await fixture.WithAsync(ChangeAsync);

        (await StatusesAsync(fixture, member)).ShouldBe([Statuses.Revoked, Statuses.Revoked, Statuses.Revoked]);
        (await StatusesAsync(fixture, other)).ShouldBe([Statuses.Valid, Statuses.Valid, Statuses.Valid]);
        await fixture.WithAsync(services => services.GetRequiredService<OutboxDrainer>().DrainAsync(Token));
        var ended = fixture.ActivityRows().Where(row => row.Action == "member.sessions_ended").ShouldHaveSingleItem();
        ended.TargetId.ShouldBe(member.Id.ToString("D"));
        Detail(ended, "reason").ShouldBe(reason);

        async Task<bool> ChangeAsync(IServiceProvider services)
        {
            var members = services.GetRequiredService<MemberManager>();
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            Succeeded(reason == SessionEndReasons.Deleted
                ? await members.DeleteAsync(stored)
                : await members.EndingSessionsAsync(reason, () => members.DeactivateAsync(stored)));
            return true;
        }
    }

    // The end of every session whose save loses to another save of the member is made again, sessions included, and its row is
    // written once.
    [Fact]
    public async Task TheEndOfEverySessionThatLosesItsSaveIsMadeAgainAsOne()
    {
        using var fixture = new IdentityFixture(activity: true);
        var member = new CmsMember { Email = "mia@example.com", EmailConfirmed = true };
        await fixture.WithAsync(async services =>
        {
            Succeeded(await services.GetRequiredService<MemberManager>().CreateAsync(member));
            return true;
        });
        await SessionAsync(fixture, member);

        await fixture.WithAsync(async services =>
        {
            var members = services.GetRequiredService<MemberManager>();
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            fixture.Read(context => context.Set<CmsMember>().Where(row => row.Id == member.Id).ExecuteUpdate(setters => setters
                .SetProperty(row => row.DisplayName, "Mia")
                .SetProperty(row => row.ConcurrencyStamp, "another-request"))).ShouldBe(1);
            Succeeded(await members.EndingSessionsAsync(SessionEndReasons.Revoked, () => members.EndSignInsAsync(stored)));
            return true;
        });

        (await StatusesAsync(fixture, member)).ShouldBe([Statuses.Revoked, Statuses.Revoked, Statuses.Revoked]);
        var after = fixture.Read(context => context.Set<CmsMember>().Single(row => row.Id == member.Id));
        after.DisplayName.ShouldBe("Mia");
        after.SecurityStamp.ShouldNotBe(member.SecurityStamp);
        await fixture.WithAsync(services => services.GetRequiredService<OutboxDrainer>().DrainAsync(Token));
        fixture.ActivityRows().Count(row => row.Action == "member.sessions_ended").ShouldBe(1);
    }

    private static string? Provider(ActivityRow row) => Detail(row, "provider");

    // The details are JSON, which each database writes its own way, so they are read and not compared as text.
    private static string? Detail(ActivityRow row, string name)
    {
        using var details = JsonDocument.Parse(row.Details ?? "{}");
        return details.RootElement.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    // A sign-in through the browser, with an authorization and its token, and a direct login, a token alone.
    private static Task<bool> SessionAsync(IdentityFixture fixture, CmsMember member) =>
        fixture.WithAsync(async services =>
        {
            var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
            var subject = member.Id.ToString("D");
            var authorization = await authorizations.CreateAsync(
                new OpenIddictAuthorizationDescriptor { Subject = subject, Status = Statuses.Valid, Type = AuthorizationTypes.AdHoc, CreationDate = Start },
                Token);
            foreach (var id in new[] { await authorizations.GetIdAsync(authorization, Token), null })
            {
                await tokens.CreateAsync(
                    new OpenIddictTokenDescriptor { AuthorizationId = id, Subject = subject, Status = Statuses.Valid, Type = TokenTypeHints.AccessToken, CreationDate = Start, ExpirationDate = Start.AddHours(1) },
                    Token);
            }

            return true;
        });

    // The status of the authorization, then of the two tokens.
    private static Task<List<string?>> StatusesAsync(IdentityFixture fixture, CmsMember member) =>
        fixture.WithAsync(async services =>
        {
            var authorizations = services.GetRequiredService<IOpenIddictAuthorizationManager>();
            var tokens = services.GetRequiredService<IOpenIddictTokenManager>();
            List<string?> statuses = [];
            await foreach (var authorization in authorizations.FindBySubjectAsync(member.Id.ToString("D"), Token))
            {
                statuses.Add(await authorizations.GetStatusAsync(authorization, Token));
            }

            await foreach (var token in tokens.FindBySubjectAsync(member.Id.ToString("D"), Token))
            {
                statuses.Add(await tokens.GetStatusAsync(token, Token));
            }

            return statuses;
        });

    [Fact]
    public async Task AnAddressIsOneMemberAndADeletedMemberTakesItsLoginsTokensAndGroupsAlong()
    {
        var member = await CreateMemberAsync("sam@example.com", Password);
        var other = await CreateMemberAsync("ann@example.com", null);
        var group = AddGroup("early", BuiltInRoles.Member);
        AddToGroup(group, member.Id);
        AddToGroup(group, other.Id);
        await MembersAsync(async members =>
        {
            var stored = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            Succeeded(await members.AddLoginAsync(stored, new UserLoginInfo("github", "sam-key", "GitHub")));
            Succeeded(await members.SetAuthenticationTokenAsync(stored, "github", "refresh", "opaque"));

            // The same address in another case is the same member, by the validator and by the index.
            (await members.CreateAsync(new CmsMember { Email = "SAM@example.com" })).Errors.ShouldContain(error => error.Code == nameof(IdentityErrorDescriber.DuplicateEmail));
            return true;
        });

        Should.Throw<DbUpdateException>(() => _fixture.Read(context =>
        {
            context.Add(new CmsMember { Email = "x@example.com", NormalizedEmail = "SAM@EXAMPLE.COM", CreatedAt = Start });
            return context.SaveChanges();
        }));
        Should.Throw<DbUpdateException>(() => AddGroup("early", BuiltInRoles.Member));
        Should.Throw<DbUpdateException>(() => AddToGroup(group, member.Id));

        await MembersAsync(async members =>
        {
            Succeeded(await members.DeleteAsync((await members.FindByIdAsync(member.Id.ToString("D")))!));
            return true;
        });

        _fixture.Read(context => context.Set<CmsMember>().Select(row => row.Id).ToList()).ShouldBe([other.Id]);
        _fixture.Read(context => context.Set<CmsMemberLogin>().Count()).ShouldBe(0);
        _fixture.Read(context => context.Set<CmsMemberToken>().Count()).ShouldBe(0);
        _fixture.Read(context => context.Set<MemberGroupMember>().Select(row => row.MemberId).ToList()).ShouldBe([other.Id]);

        // A group that is deleted takes its memberships along, and leaves its members.
        _fixture.Read(context => context.Set<MemberGroup>().Where(row => row.Id == group).ExecuteDelete()).ShouldBe(1);
        _fixture.Read(context => context.Set<MemberGroupMember>().Count()).ShouldBe(0);
        _fixture.Read(context => context.Set<CmsMember>().Count()).ShouldBe(1);
    }

    [Fact]
    public async Task TheEvaluatorGivesAMemberThePublicRoleTheMemberRoleAndTheRolesOfItsGroups()
    {
        var database = _fixture.Database.Database;
        database.GrantForTest(BuiltInRoles.Public, "content.bulletin.read");
        database.GrantForTest(BuiltInRoles.Member, "content.perk.read");
        var insider = database.AddRoleForTest("Insider", ("content.dossier.read", null));
        var local = database.AddRoleForTest("Local", ServiceDatabase.SiteB.Value, ("content.leaflet.read", null));
        var insiders = AddGroup("insiders", insider);
        var locals = AddGroup("locals", local);
        AddGroup("empty", insider);

        var plain = await CreateMemberAsync("plain@example.com", null);
        var grouped = await CreateMemberAsync("grouped@example.com", null);
        AddToGroup(insiders, grouped.Id);
        AddToGroup(locals, grouped.Id);

        var none = await PermissionsAsync(plain.Id, ServiceDatabase.SiteA);
        none.Allows("content.bulletin.read", InSiteA).ShouldBeTrue();
        none.Allows("content.perk.read", InSiteA).ShouldBeTrue();
        none.Allows("content.dossier.read", InSiteA).ShouldBeFalse();

        var inSiteA = await PermissionsAsync(grouped.Id, ServiceDatabase.SiteA);
        inSiteA.Allows("content.bulletin.read", InSiteA).ShouldBeTrue();
        inSiteA.Allows("content.perk.read", InSiteA).ShouldBeTrue();
        inSiteA.Allows("content.dossier.read", InSiteA).ShouldBeTrue();
        inSiteA.Allows("content.leaflet.read", InSiteA).ShouldBeFalse();

        // The role of a site holds in its site alone.
        var inSiteB = await PermissionsAsync(grouped.Id, ServiceDatabase.SiteB);
        inSiteB.Allows("content.leaflet.read", InSiteB).ShouldBeTrue();
        inSiteB.Allows("content.dossier.read", InSiteB).ShouldBeTrue();

        // Whatever a grant says, a member's token manages nothing, and a roles claim on a member is not read.
        database.GrantForTest(insider, "*");
        var managing = await PermissionsAsync(grouped.Id, ServiceDatabase.SiteA, new Dictionary<string, string> { [ClaimPrincipalRoles.Claim] = BuiltInRoles.SuperAdmin.ToString("D") });
        managing.CanManage.ShouldBeFalse();
        managing.Allows("content.anything.read", InSiteA).ShouldBeTrue();
        managing.Allows("content.anything.update", InSiteA).ShouldBeFalse();
        managing.Allows(CorePermissions.MembersManage, new AccessTarget(null, null)).ShouldBeFalse();
        var claimed = await PermissionsAsync(plain.Id, ServiceDatabase.SiteA, new Dictionary<string, string> { [ClaimPrincipalRoles.Claim] = BuiltInRoles.SuperAdmin.ToString("D") });
        claimed.Allows("content.anything.read", InSiteA).ShouldBeFalse();

        // A change holds from the next request: out of the group, and then deactivated.
        _fixture.Read(context => context.Set<MemberGroupMember>().Where(row => row.MemberId == grouped.Id && row.GroupId == insiders).ExecuteDelete()).ShouldBe(1);
        (await PermissionsAsync(grouped.Id, ServiceDatabase.SiteA)).Allows("content.dossier.read", InSiteA).ShouldBeFalse();

        await MembersAsync(async members =>
        {
            Succeeded(await ((MemberManager)members).DeactivateAsync((await members.FindByIdAsync(plain.Id.ToString("D")))!));
            return true;
        });
        var deactivated = await PermissionsAsync(plain.Id, ServiceDatabase.SiteA);
        deactivated.Allows("content.bulletin.read", InSiteA).ShouldBeFalse();
        deactivated.Allows("content.perk.read", InSiteA).ShouldBeFalse();
        (await PermissionsAsync(Guid.CreateVersion7(), ServiceDatabase.SiteA)).Allows("content.bulletin.read", InSiteA).ShouldBeFalse();
    }

    // #3012: search reads a part of the display name, without regard to case as the database compares text, or a part of the
    // address. What a LIKE pattern gives a meaning is literal, and each such search has a member it would find otherwise.
    [Fact]
    public async Task TheListFindsAMemberByAPartOfItsDisplayNameOrOfItsAddressInAnyCase()
    {
        await MembersAsync(async members =>
        {
            (string Email, string? Name)[] pool =
            [
                ("zq@example.com", "Zoë Quinn"),
                ("ann@example.com", "Ann_Marie O'Neil"),
                ("x1@example.com", "AnnXMarie"),
                ("deals@example.org", "50% Off [Sales]"),
                ("club@example.com", "500 Club"),
                ("quinn.fan@example.net", null),
                ("slash@example.com", @"Back\Slash"),
            ];
            foreach (var (email, name) in pool)
            {
                Succeeded(await members.CreateAsync(new CmsMember { Email = email, DisplayName = name }));
            }

            return true;
        });

        (await SearchAsync("quinn")).ShouldBe(["zq@example.com", "quinn.fan@example.net"], ignoreOrder: true);
        (await SearchAsync(" QUINN ")).ShouldBe(["zq@example.com", "quinn.fan@example.net"], ignoreOrder: true);
        (await SearchAsync("zoë")).ShouldBe(["zq@example.com"]);
        (await SearchAsync("n_m")).ShouldBe(["ann@example.com"]);
        (await SearchAsync("50%")).ShouldBe(["deals@example.org"]);
        (await SearchAsync("[sales]")).ShouldBe(["deals@example.org"]);
        (await SearchAsync(@"\")).ShouldBe(["slash@example.com"]);
        (await SearchAsync("EXAMPLE.ORG")).ShouldBe(["deals@example.org"]);
        (await SearchAsync("nobody")).ShouldBeEmpty();

        // The list stays paged, and its total counts every member found.
        var page = await _fixture.WithAsync(services => services.GetRequiredService<MemberAdministration>().ListAsync(new MemberFilter("example"), 3, 3, Token));
        page.Total.ShouldBe(7);
        page.Items.ShouldHaveSingleItem();
    }

    // #4351: SQL Server fails on a LIKE pattern of more than 4,000 characters, with a wildcard counted twice.
    [Theory]
    [InlineData('y')]
    [InlineData('%')]
    [InlineData('_')]
    [InlineData('[')]
    public async Task ASearchOfMembersLongerThanTheLimitIsRefused(char character)
    {
        (await SearchAsync($" {new string(character, 256)} ")).ShouldBeEmpty();
        foreach (var length in new[] { 257, 4000 })
        {
            var refused = await Should.ThrowAsync<ValidationException>(() => SearchAsync(new string(character, length)));
            var error = refused.Errors.ShouldHaveSingleItem();
            (error.Path, error.Code).ShouldBe(("search", QueryErrorCodes.LimitExceeded));
            error.Message.ShouldContain("at most 256");
        }
    }

    [Fact]
    public async Task ARoleIsNotDeletedWhileAMemberGroupIsBoundToIt()
    {
        var role = _fixture.Database.Database.AddRoleForTest("Bound", ("content.dossier.read", null));
        var group = AddGroup("bound", role);

        var refused = await Should.ThrowAsync<ValidationException>(() => _fixture.WithAsync(async services =>
        {
            await services.GetRequiredService<RoleService>().DeleteAsync(role, Token);
            return true;
        }));
        refused.Errors.ShouldHaveSingleItem().Code.ShouldBe("FCMS3044");

        _fixture.Read(context => context.Set<MemberGroup>().Where(row => row.Id == group).ExecuteDelete()).ShouldBe(1);
        await _fixture.WithAsync(async services =>
        {
            await services.GetRequiredService<RoleService>().DeleteAsync(role, Token);
            return true;
        });
        _fixture.Read(context => context.Set<Role>().Count(row => row.Id == role)).ShouldBe(0);
    }

    private async Task<List<string>> SearchAsync(string search)
    {
        var page = await _fixture.WithAsync(services => services.GetRequiredService<MemberAdministration>().ListAsync(new MemberFilter(search), 1, 50, Token));
        return [.. page.Items.Select(member => member.Email)];
    }

    private Task<T> MembersAsync<T>(Func<UserManager<CmsMember>, Task<T>> work) =>
        _fixture.WithAsync(services => work(services.GetRequiredService<UserManager<CmsMember>>()));

    private async Task<CmsMember> CreateMemberAsync(string email, string? password)
    {
        var member = new CmsMember { Email = email };
        await MembersAsync(async members =>
        {
            Succeeded(password is null ? await members.CreateAsync(member) : await members.CreateAsync(member, password));
            return true;
        });
        return member;
    }

    private Guid AddGroup(string name, Guid role) => _fixture.Read(context =>
    {
        var group = new MemberGroup { Id = Guid.CreateVersion7(), Name = name, RoleId = role, CreatedAt = Start };
        context.Add(group);
        context.SaveChanges();
        return group.Id;
    });

    private void AddToGroup(Guid group, Guid member) => _fixture.Read(context =>
    {
        context.Add(new MemberGroupMember { GroupId = group, MemberId = member });
        return context.SaveChanges();
    });

    private async Task<EffectivePermissions> PermissionsAsync(Guid memberId, SiteId site, Dictionary<string, string>? claims = null)
    {
        var principal = new Principal(PrincipalKind.Member, memberId, "member", claims);
        using var scope = _fixture.Database.Database.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IAuthorizationEvaluator>().ResolveAsync(AuthorizationDatabase.Operation(principal, Origin.Api, site), Token);
    }
}
