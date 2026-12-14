using FluentCMS.Core.Authorization;
using FluentCMS.Core.IntegrationTests.Diagnostics;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Authorization;

// A locale limit on a grant outside content is refused since FCMS3053; a role saved before keeps it, and each start names
// the role (#3997).
public sealed class LocaleLimitStartupCheckTests
{
    private const string Locales = """{"locales":["fr"]}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AStartNamesTheRolesWithALocaleLimitOutsideContentAndChangesNothing()
    {
        await InDatabaseFileAsync(async file =>
        {
            await using (var first = new FluentCmsTestHost().UseSqlite(file))
            {
                await AddRoleAsync(first, "Media translators", null, ("media.read", Locales), ("content.*.read", null));
                await AddRoleAsync(first, "Settings translators", DefaultSite.Id, ("settings.*", Locales));
                await AddRoleAsync(first, "Content translators", null, ("content.*.update", Locales), ("*", Locales));
            }

            var logs = new LogCapture();
            await using var second = new FluentCmsTestHost().UseSqlite(file).WithServices(services => services.AddLogging(logging => logging.AddProvider(logs)));
            _ = second.Services;

            var warning = logs.Entries.Where(entry => entry.EventId.Id == AuthorizationLog.LocaleLimitsOutsideContentId).ShouldHaveSingleItem();
            warning.Level.ShouldBe(LogLevel.Warning);
            warning.State["Roles"].ShouldBe($"Media translators, Settings translators (site {DefaultSite.Id:D})");
            warning.Message.ShouldContain("The grant is kept and gives nothing");
            warning.Message.ShouldContain("the role cannot be saved until the grant or its limit is removed. Removing the limit gives the permission to the holders of the role.");

            await using var scope = second.Services.CreateAsyncScope();
            var grants = scope.ServiceProvider.GetRequiredService<CmsDbContext>().Set<RoleGrant>().Where(grant => grant.Constraints == Locales).Count();
            grants.ShouldBe(4);
        });
    }

    [Fact]
    public async Task AStartWithLocaleLimitsOnContentOnlyWarnsOfNothing()
    {
        await InDatabaseFileAsync(async file =>
        {
            await using (var first = new FluentCmsTestHost().UseSqlite(file))
            {
                await AddRoleAsync(first, "Content translators", null, ("content.*.update", Locales), ("media.read", null));
            }

            var logs = new LogCapture();
            await using var second = new FluentCmsTestHost().UseSqlite(file).WithServices(services => services.AddLogging(logging => logging.AddProvider(logs)));
            _ = second.Services;

            logs.Entries.ShouldNotContain(entry => entry.EventId.Id == AuthorizationLog.LocaleLimitsOutsideContentId);
        });
    }

    // Written past RoleService, as a role saved before FCMS3053 was.
    private static async Task AddRoleAsync(FluentCmsTestHost host, string name, Guid? siteId, params (string Permission, string? Constraints)[] grants)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var role = new Role { Id = Guid.CreateVersion7(), Name = name, SiteId = siteId };
        context.Set<Role>().Add(role);
        context.Set<RoleGrant>().AddRange(grants.Select(grant => new RoleGrant { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = grant.Permission, Constraints = grant.Constraints }));
        await context.SaveChangesAsync(Token);
    }

    private static async Task InDatabaseFileAsync(Func<string, Task> test)
    {
        var directory = Directory.CreateTempSubdirectory("fluentcms-locale-limits-");
        try
        {
            await test(Path.Combine(directory.FullName, "cms.db"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}
