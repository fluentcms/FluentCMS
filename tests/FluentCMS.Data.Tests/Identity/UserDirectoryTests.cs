using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Sites;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// The admin users a plugin may read, on every provider. The directory is asked outside any operation, as a job may ask it.
public sealed class UserDirectoryTests : IDisposable
{
    private const string Approve = "workflows.editorial.approve";

    private static readonly SiteId SiteA = ServiceDatabase.SiteA;
    private static readonly SiteId SiteB = ServiceDatabase.SiteB;

    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task FindGivesTheActiveUsersAskedForOldestFirst()
    {
        var ann = await UserAsync("ann");
        var bob = await UserAsync("bob");
        var gone = await UserAsync("gone");
        await UserAsync("unasked");
        await DeactivateAsync(gone);
        await ChangeAsync(bob, user => user.Email = null);

        var found = await FindAsync(bob.Id, gone.Id, ann.Id, bob.Id, Guid.CreateVersion7());

        found.ShouldBe(
        [
            new DirectoryUser { Id = ann.Id, DisplayName = "ann", Email = "ann@example.com" },
            new DirectoryUser { Id = bob.Id, DisplayName = "bob" },
        ]);
    }

    // More ids than SQL Server takes parameters in one command.
    [Fact]
    public async Task FindTakesNoIdsUnknownIdsAndManyIds()
    {
        var ann = await UserAsync("ann");

        (await FindAsync()).ShouldBeEmpty();
        (await FindAsync(Guid.Empty, Guid.CreateVersion7())).ShouldBeEmpty();
        Names(await FindAsync([.. Enumerable.Range(0, 2500).Select(_ => Guid.CreateVersion7()), ann.Id])).ShouldBe(["ann"]);
    }

    [Fact]
    public async Task MembersAndApiKeysAreInNoAnswer()
    {
        var ann = await UserAsync("ann", BuiltInRoles.Editor);
        var member = new CmsMember { Email = "mia@example.com" };
        await _fixture.WithAsync(async services =>
        {
            Succeeded(await services.GetRequiredService<UserManager<CmsMember>>().CreateAsync(member));
            return true;
        });
        await _fixture.WithAsync(services =>
        {
            var context = services.GetRequiredService<SystemDbContext>();
            var group = new MemberGroup { Id = Guid.CreateVersion7(), Name = "editors", RoleId = BuiltInRoles.Editor, CreatedAt = Start };
            context.AddRange(group, new MemberGroupMember { GroupId = group.Id, MemberId = member.Id });
            return context.SaveChangesAsync(Token);
        });
        var key = await _fixture.WithAsync(services => services.GetRequiredService<ApiKeyService>()
            .CreateAsync(new ApiKeyRequest("key", ApiKeyClass.Management, BuiltInRoles.Editor), Token));

        Names(await FindAsync(ann.Id, member.Id, key.Key.Id)).ShouldBe(["ann"]);
        Names(await HoldersAsync("content.article.publish", SiteA, "en")).ShouldBe(["ann"]);
    }

    // A key made with a key is traced to the first of them, a revoked one too, and what is no key has no maker.
    [Fact]
    public async Task KeyMakersFollowsAKeyToWhomMadeIt()
    {
        var ann = await UserAsync("ann", BuiltInRoles.SuperAdmin);
        var byAnn = await KeyAsync(PrincipalOf(ann));
        var byKey = await KeyAsync(new Principal(PrincipalKind.ApiKey, byAnn, "key", PrincipalOf(ann).Claims));
        var byKeyOfKey = await KeyAsync(new Principal(PrincipalKind.ApiKey, byKey, "key", PrincipalOf(ann).Claims));
        var bySystem = await KeyAsync(Principal.System);
        await _fixture.WithAsync(async services =>
        {
            await services.GetRequiredService<ApiKeyService>().RevokeAsync(byKey, Token);
            return true;
        });

        var makers = await MakersAsync([byAnn, byKey, byKeyOfKey, bySystem, ann.Id, byAnn, .. Enumerable.Range(0, 2500).Select(_ => Guid.CreateVersion7())]);

        makers.ShouldBe(
            new Dictionary<Guid, Guid> { [byAnn] = ann.Id, [byKey] = ann.Id, [byKeyOfKey] = ann.Id, [bySystem] = Guid.Empty },
            ignoreOrder: true);
        (await MakersAsync([])).ShouldBeEmpty();
    }

    [Fact]
    public async Task HoldersLeavesOutADeactivatedUserAndOneWithoutThePermission()
    {
        var approver = Role("Approver", null, (Approve, null));
        await UserAsync("ann", approver);
        var gone = await UserAsync("gone", approver);
        await UserAsync("editor", BuiltInRoles.Editor);
        await UserAsync("none");
        await DeactivateAsync(gone);

        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["ann"]);
        (await HoldersAsync("workflows.editorial.reject", SiteA, "en")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ARoleOfASiteAndAGrantLimitedToSitesCountInTheirSitesOnly()
    {
        await UserAsync("roleOfA", Role("Of A", SiteA, (Approve, null)));
        await UserAsync("roleOfB", Role("Of B", SiteB, (Approve, null)));
        await UserAsync("grantInB", Role("In B", null, (Approve, new PermissionConstraints { Sites = [SiteB] })));
        await UserAsync("everywhere", Role("Everywhere", null, (Approve, null)));

        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["roleOfA", "everywhere"]);
        Names(await HoldersAsync(Approve, SiteB, "en")).ShouldBe(["roleOfB", "grantInB", "everywhere"]);
        Names(await HoldersAsync(Approve, null, "en")).ShouldBe(["everywhere"]);
    }

    [Fact]
    public async Task AGrantLimitedToLocalesCountsInThoseOnly()
    {
        await UserAsync("french", Role("French", null, (Approve, new PermissionConstraints { Locales = ["fr", "fr-CA"] })));
        await UserAsync("every", Role("Every", null, (Approve, null)));

        Names(await HoldersAsync(Approve, SiteA, "fr")).ShouldBe(["french", "every"]);
        Names(await HoldersAsync(Approve, SiteA, "FR-ca")).ShouldBe(["french", "every"]);
        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["every"]);
        Names(await HoldersAsync(Approve, SiteA, null)).ShouldBe(["every"]);
        Names(await HoldersAsync(Approve, SiteA, "")).ShouldBe(["every"]);
    }

    [Fact]
    public async Task AWildcardCountsForThePermissionsItMatches()
    {
        await UserAsync("root", BuiltInRoles.SuperAdmin);
        await UserAsync("workflows", Role("Workflows", null, ("workflows.*.approve", null)));
        await UserAsync("shorter", Role("Shorter", null, ("workflows.*", null)));
        await UserAsync("editor", BuiltInRoles.Editor);

        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["root", "workflows"]);
        Names(await HoldersAsync("content.article.publish", SiteA, "en")).ShouldBe(["root", "editor"]);
    }

    [Fact]
    public async Task AUserWithSeveralRolesThatHoldItIsListedOnceAndTheLimitHoldsTheOldest()
    {
        var first = Role("First", null, (Approve, null));
        var second = Role("Second", SiteA, (Approve, null));
        await UserAsync("ann", first, second);
        await UserAsync("bob", second);
        await UserAsync("cat", first);

        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["ann", "bob", "cat"]);
        Names(await HoldersAsync(Approve, SiteA, "en", limit: 2)).ShouldBe(["ann", "bob"]);
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => HoldersAsync(Approve, SiteA, "en", limit: 0));
    }

    // The limit counts the holders among those asked about, and not those before them.
    [Fact]
    public async Task HoldersAmongUsersAreThoseAskedAboutAlone()
    {
        var approver = Role("Approver", null, (Approve, null));
        await UserAsync("ann", approver);
        var bob = await UserAsync("bob", approver);
        var cat = await UserAsync("cat", approver);
        var none = await UserAsync("none");
        var gone = await UserAsync("gone", approver);
        await DeactivateAsync(gone);

        Names(await HoldersAsync(Approve, SiteA, "en", limit: 1, among: [bob.Id])).ShouldBe(["bob"]);
        Names(await HoldersAsync(Approve, SiteA, "en", among: [.. Enumerable.Range(0, 2500).Select(_ => Guid.CreateVersion7()), cat.Id, gone.Id, bob.Id, none.Id, cat.Id])).ShouldBe(["bob", "cat"]);
        (await HoldersAsync(Approve, SiteA, "en", among: [])).ShouldBeEmpty();
    }

    // A user made in the admin, invited or signed in through a provider has its address as its name.
    [Fact]
    public async Task AUserPrintsNoEmailAddress()
    {
        var ann = await UserAsync("ann");
        await ChangeAsync(ann, user => user.UserName = user.Email);

        var found = (await FindAsync(ann.Id)).ShouldHaveSingleItem();

        found.DisplayName.ShouldBe("ann@example.com");
        found.Email.ShouldBe("ann@example.com");
        found.ToString().ShouldBe($"DirectoryUser {{ Id = {ann.Id} }}");
    }

    [Fact]
    public async Task ARoleThatChangesIsReadAgain()
    {
        var role = Role("Approver", null);
        await UserAsync("ann", role);
        (await HoldersAsync(Approve, SiteA, "en")).ShouldBeEmpty();

        _fixture.Database.Database.GrantForTest(role, Approve);

        Names(await HoldersAsync(Approve, SiteA, "en")).ShouldBe(["ann"]);
    }

    // The holders are those whom the evaluator allows the permission when they ask themselves, a type's own rule included:
    // a write of the global type "tag" needs a grant that no site limits.
    [Theory]
    [InlineData("content.article.update")]
    [InlineData("content.article.read")]
    [InlineData("content.tag.update")]
    [InlineData("content.tag.read")]
    [InlineData("media.read")]
    [InlineData(Approve)]
    public async Task HoldersAgreeWithTheEvaluator(string permission)
    {
        CmsUser[] users =
        [
            await UserAsync("root", BuiltInRoles.SuperAdmin),
            await UserAsync("author", BuiltInRoles.Author),
            await UserAsync("ofSite", Role("Of site", SiteA, ("*", null))),
            await UserAsync("inSite", Role("In site", null, ("*", new PermissionConstraints { Sites = [SiteA] }))),
            await UserAsync("inLocale", Role("In locale", null, ("*", new PermissionConstraints { Locales = ["fr"] }))),
            await UserAsync("folders", Role("Folders", null, ("*", new PermissionConstraints { Resources = ["folder-1"] }))),
            await UserAsync("fields", Role("Fields", null, ("content.*.*", new PermissionConstraints { Fields = ["title"] }))),
            await UserAsync("ruled", Role("Ruled", null, ("*", new PermissionConstraints { RowRule = BuiltInRoles.OwnEntriesRule }))),
        ];

        foreach (var (site, locale) in new (SiteId, string?)[] { (SiteA, "en"), (SiteA, "fr"), (SiteB, "fr"), (SiteB, null) })
        {
            List<string> allowed = [];
            foreach (var user in users)
            {
                if (await AllowsAsync(user, permission, new AccessTarget(site, locale)))
                {
                    allowed.Add(user.UserName!);
                }
            }

            Names(await HoldersAsync(permission, site, locale)).ShouldBe(allowed, $"{permission} in {site} and {locale ?? "no locale"}");
        }
    }

    private Task<bool> AllowsAsync(CmsUser user, string permission, AccessTarget target) => _fixture.WithAsync(async services =>
    {
        var operation = new OperationContext(PrincipalOf(user), Origin.Api, target.Site!.Value, target.Locale ?? "", null, "test", Start);
        var permissions = await services.GetRequiredService<IAuthorizationEvaluator>().ResolveAsync(operation, Token);
        var parts = permission.Split('.');
        return parts[0] == Permission.ContentPrefix
            ? permissions.Allows(ServiceDatabase.Schema.FindContentType(parts[1])!, Enum.Parse<ContentOperation>(parts[2], ignoreCase: true), target)
            : permissions.Allows(permission, target);
    });

    private static List<string> Names(IReadOnlyList<DirectoryUser> users) => [.. users.Select(user => user.DisplayName)];

    private Task<IReadOnlyList<DirectoryUser>> FindAsync(params Guid[] ids) => AskAsync(directory => directory.FindAsync(ids, Token));

    private Task<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, int limit = 100, IEnumerable<Guid>? among = null) =>
        AskAsync(directory => directory.HoldersAsync(permission, site, locale, limit, among, Token));

    private async Task<IReadOnlyList<DirectoryUser>> AskAsync(Func<IUserDirectory, ValueTask<IReadOnlyList<DirectoryUser>>> ask)
    {
        using var scope = _fixture.Database.Database.NewScope();
        return await ask(scope.ServiceProvider.GetRequiredService<IUserDirectory>());
    }

    private async Task<IReadOnlyDictionary<Guid, Guid>> MakersAsync(Guid[] ids)
    {
        using var scope = _fixture.Database.Database.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IUserDirectory>().KeyMakersAsync(ids, Token);
    }

    private async Task<Guid> KeyAsync(Principal maker) => await _fixture.WithAsync(async services =>
    {
        services.GetRequiredService<IOperationContextAccessor>().Current = new OperationContext(maker, maker.IsSystem ? Origin.Seed : Origin.Api, SiteA, "en", null, "test", Start);
        return (await services.GetRequiredService<ApiKeyService>().CreateAsync(new ApiKeyRequest("key", ApiKeyClass.Management, BuiltInRoles.SuperAdmin), Token)).Key.Id;
    });

    private Guid Role(string name, SiteId? site, params (string Permission, PermissionConstraints? Constraints)[] grants) =>
        _fixture.Database.Database.AddRoleForTest(name, site?.Value, grants);

    // Each user is a minute younger than the one before.
    private Task<CmsUser> UserAsync(string name, params Guid[] roles)
    {
        _fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        return _fixture.CreateUserAsync(name, password: null, roles);
    }

    private Task<bool> DeactivateAsync(CmsUser user) => _fixture.UsersAsync(async users =>
    {
        Succeeded(await users.DeactivateAsync((await users.FindByIdAsync(user.Id.ToString("D")))!));
        return true;
    });

    private Task<int> ChangeAsync(CmsUser user, Action<CmsUser> change) => _fixture.WithAsync(async services =>
    {
        var context = services.GetRequiredService<SystemDbContext>();
        change(await context.Set<CmsUser>().SingleAsync(row => row.Id == user.Id, Token));
        return await context.SaveChangesAsync(Token);
    });
}
