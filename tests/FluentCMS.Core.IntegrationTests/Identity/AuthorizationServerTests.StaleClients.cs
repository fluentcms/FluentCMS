using FluentCMS.Core.Commands;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.IntegrationTests.Diagnostics;
using FluentCMS.Core.Storage;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Identity;

// 'fluentcms clients': the billing client is registered from the options of a first host, and the tool's host lists it no
// more, as a host whose AdminClientId changed no longer lists the admin's old client (#3997).
public sealed partial class AuthorizationServerTests
{
    private const string ElsewhereClientId = "registered-elsewhere";

    [Fact]
    public async Task ClientsListStaleNamesOnlyTheClientsTheOptionsRegisteredAndNoLongerList()
    {
        await InDatabaseFileAsync(async file =>
        {
            await RegisterStaleClientAsync(file);
            await using var tool = NewHost(withServiceClient: false).UseSqlite(file);

            var listed = await tool.RunCommandAsync("clients", "list-stale");

            listed.ExitCode.ShouldBe(CommandExitCodes.Success, listed.Error);
            listed.Output.ShouldContain("1 clients were registered from the options, which no longer list them:");
            listed.Output.ShouldContain($"  {ServiceClientId} (Billing service): 0 sessions and consents, ");
            listed.Output.ShouldNotContain(TestClientId);
            listed.Output.ShouldNotContain(ElsewhereClientId);
            listed.Output.ShouldContain("fluentcms clients remove-stale <client-id>");
        });
    }

    [Fact]
    public async Task ClientsListStaleSaysSoWhenNoClientIsStale()
    {
        await InDatabaseFileAsync(async file =>
        {
            await RegisterStaleClientAsync(file);
            await using var tool = NewHost().UseSqlite(file);

            var listed = await tool.RunCommandAsync("clients", "list-stale");

            (listed.ExitCode, listed.Error).ShouldBe((CommandExitCodes.Success, ""));
            listed.Output.ShouldContain("nothing to remove");
        });
    }

    [Fact]
    public async Task ClientsRemoveStaleWithoutYesRemovesNothingAndWithYesRemovesTheClientAndItsTokens()
    {
        await InDatabaseFileAsync(async file =>
        {
            await RegisterStaleClientAsync(file);
            var logs = new LogCapture();
            await using var tool = NewHost(withServiceClient: false).UseSqlite(file).WithServices(services => services.AddLogging(logging => logging.AddProvider(logs)));

            var dry = await tool.RunCommandAsync("clients", "remove-stale", ServiceClientId);

            dry.ExitCode.ShouldBe(CommandExitCodes.Failure);
            dry.Output.ShouldContain($"The client {ServiceClientId} (Billing service): 0 sessions and consents, ");
            dry.Error.ShouldContain($"{CommandErrorCodes.ClientRemovalNotConfirmed}: nothing was removed.");
            dry.Error.ShouldContain($"fluentcms clients remove-stale {ServiceClientId} --yes");

            var removed = await tool.RunCommandAsync("clients", "remove-stale", ServiceClientId, "--yes");

            removed.ExitCode.ShouldBe(CommandExitCodes.Success, removed.Error);
            removed.Output.ShouldContain($"Removed the client '{ServiceClientId}' with its 0 sessions and consents and ");
            var logged = logs.Entries.Where(entry => entry.EventId.Id == OidcLog.StaleClientRemovedId).ShouldHaveSingleItem();
            logged.State["ClientId"].ShouldBe(ServiceClientId);

            (await tool.RunCommandAsync("clients", "list-stale")).Output.ShouldNotContain(ServiceClientId);
            await using var scope = tool.Services.CreateAsyncScope();
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            (await applications.FindByClientIdAsync(ServiceClientId, Token)).ShouldBeNull();
            (await scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<OpenIddictEntityFrameworkCoreToken<Guid>>().CountAsync(Token)).ShouldBe(0);
            (await applications.FindByClientIdAsync(ElsewhereClientId, Token)).ShouldNotBeNull();
        });
    }

    [Theory]
    [InlineData(TestClientId, CommandExitCodes.BadUsage, CommandErrorCodes.ClientConfigured)]
    [InlineData(ElsewhereClientId, CommandExitCodes.BadUsage, CommandErrorCodes.ClientNotFromOptions)]
    [InlineData("never-registered", CommandExitCodes.Failure, CommandErrorCodes.UnknownClient)]
    public async Task ClientsRemoveStaleRefusesAListedClientOneRegisteredElsewhereAndAnUnknownOne(string clientId, int exitCode, string code)
    {
        await InDatabaseFileAsync(async file =>
        {
            await RegisterStaleClientAsync(file);
            await using var tool = NewHost(withServiceClient: false).UseSqlite(file);

            var refused = await tool.RunCommandAsync("clients", "remove-stale", clientId, "--yes");

            refused.ExitCode.ShouldBe(exitCode);
            refused.Output.ShouldBeEmpty();
            refused.Error.ShouldContain($"{code}: ");
            var listed = await tool.RunCommandAsync("clients", "list-stale");
            listed.Output.ShouldContain(ServiceClientId);
            await using var scope = tool.Services.CreateAsyncScope();
            var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
            (await applications.FindByClientIdAsync(TestClientId, Token)).ShouldNotBeNull();
            (await applications.FindByClientIdAsync(ElsewhereClientId, Token)).ShouldNotBeNull();
        });
    }

    [Fact]
    public async Task ClientsRemoveStaleNamesTheAdminClientWhenItIsRefused()
    {
        await InDatabaseFileAsync(async file =>
        {
            await RegisterStaleClientAsync(file);
            await using var tool = NewHost(withServiceClient: false).UseSqlite(file).Configure(cms => cms.Clients.AdminClientId = TestClientId);

            var refused = await tool.RunCommandAsync("clients", "remove-stale", TestClientId);

            refused.ExitCode.ShouldBe(CommandExitCodes.BadUsage);
            refused.Error.ShouldContain($"{CommandErrorCodes.ClientConfigured}: '{TestClientId}' is the admin's client, so it is not removed");
        });
    }

    // The billing client with a token of its own, and a client registered some other way.
    private static async Task RegisterStaleClientAsync(string file)
    {
        await using var first = NewHost().UseSqlite(file);
        using var client = first.CreateSecureClient();
        await TokenAsync(client, ClientCredentials("management"), Token);

        await using var scope = first.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>().CreateAsync(
            new OpenIddictApplicationDescriptor { ClientId = ElsewhereClientId, ClientType = OpenIddictConstants.ClientTypes.Public },
            Token);
    }
}
