using System.Globalization;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Storage;
using FluentCMS.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;

namespace FluentCMS.Core.Commands;

// A client the options registered and no longer list: the host deletes it at its next start unless the options list none
// of the operator's own, and then keeps it and warns at each start (event 9003), as after a change of AdminClientId with
// no client of the operator's listed (#3997).
internal sealed record StaleClient(string ClientId, string? DisplayName, int Authorizations, int Tokens);

internal static class StaleClients
{
    public static async Task<IReadOnlyList<StaleClient>> ListAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        var listed = services.GetRequiredService<ClientOptions>().Applications;
        List<StaleClient> stale = [];
        await foreach (var application in applications.ListAsync(count: null, offset: null, cancellationToken))
        {
            if (await applications.GetClientIdAsync(application, cancellationToken) is { } clientId
                && !listed.ContainsKey(clientId)
                && await FromOptionsAsync(applications, application, cancellationToken))
            {
                stale.Add(await DescribeAsync(services, application, clientId, cancellationToken));
            }
        }

        return [.. stale.OrderBy(client => client.ClientId, StringComparer.Ordinal)];
    }

    public static async Task<bool> FromOptionsAsync(IOpenIddictApplicationManager applications, object application, CancellationToken cancellationToken) =>
        (await applications.GetPropertiesAsync(application, cancellationToken)).ContainsKey(AuthorizationServer.FromOptionsProperty);

    public static async Task<StaleClient> DescribeAsync(IServiceProvider services, object application, string clientId, CancellationToken cancellationToken)
    {
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        var database = services.GetRequiredService<SystemDbContext>();
        var id = Guid.Parse(await applications.GetIdAsync(application, cancellationToken) ?? "", CultureInfo.InvariantCulture);
        var authorizations = await database.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().CountAsync(authorization => authorization.Application!.Id == id, cancellationToken);
        var tokens = await database.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().CountAsync(token => token.Application!.Id == id, cancellationToken);
        return new StaleClient(clientId, await applications.GetDisplayNameAsync(application, cancellationToken), authorizations, tokens);
    }

    public static string Line(StaleClient client) =>
        $"{client.ClientId}{(client.DisplayName is { } name && name != client.ClientId ? $" ({name})" : "")}: {client.Authorizations} sessions and consents, {client.Tokens} tokens";
}

internal sealed class ClientsListStaleCommand : HostCommand
{
    public override string Name => "clients list-stale";

    public override string Description => "Lists the OAuth clients that the options registered and no longer list, such as the admin's client under an old AdminClientId, with the count of their sessions, consents and tokens; 'clients remove-stale' removes one.";

    public override async Task<int> RunAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var stale = await StaleClients.ListAsync(context.Services, cancellationToken);
        if (stale.Count == 0)
        {
            await context.Output.WriteLineAsync("No client that the options registered is missing from them; nothing to remove.");
            return CommandExitCodes.Success;
        }

        await context.Output.WriteLineAsync($"{stale.Count} clients were registered from the options, which no longer list them:");
        foreach (var client in stale)
        {
            await context.Output.WriteLineAsync($"  {StaleClients.Line(client)}");
        }

        await context.Output.WriteLineAsync("Run 'fluentcms clients remove-stale <client-id>' to see what removing one ends, and add --yes to remove it.");
        return CommandExitCodes.Success;
    }
}

// Removes one stale client with its sessions, consents and tokens, which the store deletes with it. Nothing goes without
// --yes, and a client the options list, the admin's among them, or one registered some other way, such as an MCP client,
// is refused before anything is read.
internal sealed class ClientsRemoveStaleCommand : HostCommand
{
    public const string Yes = "--yes";

    public const string Action = "oidc.client_removed";

    public override string Name => "clients remove-stale";

    public override string Description => $"Removes an OAuth client that the options registered and no longer list, such as the admin's client under an old AdminClientId, with its sessions, consents and tokens, so that the host no longer warns of it; without {Yes} it only says what the removal ends. Refuses a client the options list and one registered some other way.";

    public override IReadOnlyList<string> Arguments { get; } = ["client-id"];

    public override IReadOnlyList<CommandOption> Options { get; } =
    [
        new(Yes, "Removes the client. Without it the command removes nothing."),
    ];

    public override async Task<int> RunAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var clientId = context.Arguments.Positional[0];
        var clients = context.Services.GetRequiredService<ClientOptions>();
        // The admin's client is refused even when these options do not list it, as under a configuration with the admin off:
        // the instance that serves the admin may still list it.
        if (clientId == clients.AdminClientId || clients.Applications.ContainsKey(clientId))
        {
            var which = clientId == clients.AdminClientId ? "the admin's client" : "a client the options list";
            throw new CommandException(
                CommandErrorCodes.ClientConfigured,
                $"'{clientId}' is {which}, so it is not removed; take it out of FluentCms:Clients first, and the next start deletes it",
                CommandExitCodes.BadUsage);
        }

        var applications = context.Services.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(clientId, cancellationToken)
            ?? throw new CommandException(CommandErrorCodes.UnknownClient, $"there is no client '{clientId}'; 'fluentcms clients list-stale' lists the ones to remove");
        if (!await StaleClients.FromOptionsAsync(applications, application, cancellationToken))
        {
            throw new CommandException(
                CommandErrorCodes.ClientNotFromOptions,
                $"'{clientId}' was not registered from the options, as an MCP client is not, so this command does not remove it",
                CommandExitCodes.BadUsage);
        }

        var client = await StaleClients.DescribeAsync(context.Services, application, clientId, cancellationToken);
        await context.Output.WriteLineAsync($"The client {StaleClients.Line(client)}. The options registered it and no longer list it.");
        if (!context.Arguments.Has(Yes))
        {
            throw new CommandException(
                CommandErrorCodes.ClientRemovalNotConfirmed,
                $"nothing was removed. Removing the client ends its {client.Authorizations} sessions and consents and its {client.Tokens} tokens, and an application still signed in with it is signed out; run 'fluentcms clients remove-stale {clientId} {Yes}' to remove it");
        }

        try
        {
            await applications.DeleteAsync(application, cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            throw new CommandException(
                CommandErrorCodes.ClientRemovalFailed,
                $"the client '{clientId}' was not removed, and nothing of it was: the database refused the delete ({exception.GetBaseException().Message}), as when a running instance still signs in with it and writes a token meanwhile; stop the instances that list it, or try again");
        }

        var logger = context.Services.GetRequiredService<ILogger<ClientsRemoveStaleCommand>>();
        OidcLog.StaleClientRemoved(logger, clientId, client.Authorizations, client.Tokens);

        // Written after the delete commits, as every activity row is: the log refuses a write inside a transaction, since the
        // write it records may still roll back. Event 9026 above is the record when this write fails.
        var operation = context.Services.GetRequiredService<IOperationContextAccessor>().Current;
        var source = (operation is null ? EventSource.FromSystem(context.Services.GetRequiredService<TimeProvider>().GetUtcNow()) : EventSource.From(operation)) with { SiteId = Guid.Empty };
        await context.Services.GetRequiredService<IActivityLog>().WriteAsync(
            new ActivityEntry(Action)
            {
                TargetType = "oidc_client",
                TargetId = clientId,
                TargetLabel = client.DisplayName ?? clientId,
                Details = new Dictionary<string, string?>
                {
                    ["sessions"] = client.Authorizations.ToString(CultureInfo.InvariantCulture),
                    ["tokens"] = client.Tokens.ToString(CultureInfo.InvariantCulture),
                },
            },
            source,
            cancellationToken);

        await context.Output.WriteLineAsync($"Removed the client '{clientId}' with its {client.Authorizations} sessions and consents and {client.Tokens} tokens.");
        return CommandExitCodes.Success;
    }
}
