using FluentCMS.Agents;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Events;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Sites;
using FluentCMS.Data.Tests.Content;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// #4356: PostgreSQL fails on a text with a U+0000, so the services refuse one on every provider, in a list they search as in
// a name they store.
public sealed class NulNameTests : IDisposable
{
    private const string Text = "a\0b";

    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<string, string> Searches => new()
    {
        { "users", "search" }, { "members", "search" }, { "job type", "type" }, { "job queue", "queue" }, { "event handler", "handler" },
    };

    [Theory]
    [MemberData(nameof(Searches))]
    public async Task ASearchForItIsRefused(string list, string path)
    {
        var error = await RefusedAsync(services => list switch
        {
            "users" => services.GetRequiredService<UserAdministration>().ListAsync(Text, 1, 50, Token),
            "members" => services.GetRequiredService<MemberAdministration>().ListAsync(new MemberFilter { Search = Text }, 1, 50, Token),
            "job type" => services.GetRequiredService<JobAdministration>().ListAsync(new JobFilter(null, Text, null), 1, 50, Token),
            "job queue" => services.GetRequiredService<JobAdministration>().ListAsync(new JobFilter(null, null, Text), 1, 50, Token),
            _ => services.GetRequiredService<EventAdministration>().PurgeAsync(Text, Token),
        });

        (error.Path, error.Code).ShouldBe((path, QueryErrorCodes.InvalidValue));
        error.Message.ShouldContain("U+0000");
    }

    [Theory]
    [InlineData("role", "name", RoleErrorCodes.InvalidRole)]
    [InlineData("role description", "description", RoleErrorCodes.InvalidRole)]
    [InlineData("api key", "name", ApiKeyErrorCodes.InvalidName)]
    [InlineData("site", "name", SiteErrorCodes.InvalidSite)]
    [InlineData("site change", "name", SiteErrorCodes.InvalidSite)]
    public async Task ANameWithItIsRefused(string kind, string path, string code)
    {
        var error = await RefusedAsync(services => kind switch
        {
            "role" => services.GetRequiredService<RoleService>().CreateAsync(new RoleRequest(Text, null, []), Token),
            "role description" => services.GetRequiredService<RoleService>().CreateAsync(new RoleRequest("Desk", Text, []), Token),
            "api key" => services.GetRequiredService<ApiKeyService>().CreateAsync(new ApiKeyRequest(Text, ApiKeyClass.Delivery, BuiltInRoles.Public)),
            "site" => services.GetRequiredService<SiteManager>().CreateAsync(Text, "nul", "en", Token),
            _ => services.GetRequiredService<SiteManager>().UpdateAsync(ServiceDatabase.SiteA.Value, new SiteChange { Name = Text }, Token),
        });

        (error.Path, error.Code).ShouldBe((path, code));
        error.Message.ShouldContain("U+0000");
    }

    [Theory]
    [InlineData("fields")]
    [InlineData("resources")]
    public async Task AGrantWithItIsRefusedHoweverItIsWritten(string constraint)
    {
        var grant = constraint == "fields"
            ? new PermissionGrant("content.article.read", new PermissionConstraints { Fields = ["title", Text] })
            : new PermissionGrant("content.article.read", new PermissionConstraints { Resources = ["a", Text] });
        var role = await _fixture.WithAsync(services => services.GetRequiredService<RoleService>().CreateAsync(new RoleRequest("Desk", null, []), Token));

        foreach (var write in new Func<RoleService, Task>[]
        {
            roles => roles.CreateAsync(new RoleRequest("Other", null, [grant]), Token),
            roles => roles.UpdateAsync(role.Id, new RoleRequest("Desk", null, [grant]), Token),
            roles => roles.ImportAsync(new RoleInfo(Guid.NewGuid(), ServiceDatabase.SiteA.Value, "Imported", null, false, false, [grant]), ServiceDatabase.SiteA.Value, false, Caller, Token),
        })
        {
            var error = await RefusedAsync(services => write(services.GetRequiredService<RoleService>()));
            (error.Path, error.Code).ShouldBe(($"grants[0].constraints.{constraint}", RoleErrorCodes.InvalidGrant));
            error.Message.ShouldContain("U+0000");
        }
    }

    private static OperationContext Caller { get; } = new(Principal.System, Origin.Cli, ServiceDatabase.SiteA, "en", null, "c", Start);

    // The address of the consent page names the client, and the approval of an MCP client its role.
    [Fact]
    public async Task ItNamesNoClientAndNoRole()
    {
        await _fixture.WithAsync(async services =>
        {
            (await services.GetRequiredService<ClientConsents>().DescribeAsync(Text, [], cancellationToken: Token)).ShouldBeNull();
            (await services.GetRequiredService<IMcpClients>().RegisterAsync(new McpClientRegistration("Agent", ["https://agent.example/callback"], Text), Token)).Outcome.ShouldBe(McpClientChangeOutcome.UnknownRole);
            return true;
        });
    }

    [Fact]
    public async Task AUserIsNotRenamedToItOrGivenAnAddressWithIt()
    {
        var ann = await _fixture.CreateUserAsync("ann");

        foreach (var (change, code) in new[]
        {
            (new UserChange { UserName = Text }, IdentityErrorCodes.InvalidUser),
            (new UserChange { Email = $"{Text}@example.com" }, IdentityErrorCodes.InvalidEmail),
        })
        {
            (await RefusedAsync(services => services.GetRequiredService<UserAdministration>().UpdateAsync(ann.Id, change, Token))).Code.ShouldBe(code);
        }

        var stored = await _fixture.FindAsync(ann.Id);
        (stored.UserName, stored.Email).ShouldBe(("ann", "ann@example.com"));
    }

    // Nobody has such an address: a reset sends nothing and says nothing.
    [Fact]
    public async Task AResetOfThePasswordOfSuchAnAddressIsOneOfAnUnknownAddress()
    {
        await _fixture.WithAsync(async services =>
        {
            await services.GetRequiredService<PasswordResetService>().SendAsync($"{Text}@example.com", new Uri("https://cms.example/reset"), Token);
            await services.GetRequiredService<PasswordResetService>().RequestAsync($"{Text}@example.com", new Uri("https://cms.example/reset"), Token);
            (await services.GetRequiredService<UserAdministration>().FindByEmailAsync($"{Text}@example.com", Token)).ShouldBeNull();
            return true;
        });

        _fixture.Email.Sent.ShouldBeEmpty();
        _fixture.Read(context => context.Set<Core.Storage.Entities.Job>().Count(job => job.Type == PasswordResetMailJob.Type)).ShouldBe(0);
    }

    // The invitation is checked before the name, so it takes a real one.
    [Fact]
    public async Task AnInvitationIsNotAcceptedUnderSuchAName()
    {
        await _fixture.WithAsync(services => services.GetRequiredService<InvitationService>().InviteAsync("bob@example.com", [], AcceptUrl, Token));
        var token = TokenOf(_fixture.Email.Sent.ShouldHaveSingleItem());

        var accepted = await _fixture.WithAsync(services => services.GetRequiredService<InvitationService>().AcceptAsync(token, Text, Password, Token));

        accepted.Succeeded.ShouldBeFalse();
        accepted.Errors.ShouldContain(error => error.Code == "InvalidUserName");
    }

    private async Task<ValidationError> RefusedAsync(Func<IServiceProvider, Task> work)
    {
        var refused = await Should.ThrowAsync<ValidationException>(() => _fixture.WithAsync(async services =>
        {
            await work(services);
            return true;
        }));
        return refused.Errors.ShouldHaveSingleItem();
    }
}
