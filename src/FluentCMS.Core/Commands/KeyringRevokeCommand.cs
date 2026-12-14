using System.Globalization;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Events;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.KeyManagement.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Commands;

// Revokes keys of the Data Protection key ring through the key manager, which adds a revocation element to the ring and
// keeps the keys' rows (#4112). One key by id, or every key stored unencrypted and not revoked, as the startup report counts
// them. The default key is refused, since a new one would only be made by the next instance that reads the ring, and nothing
// is revoked without --yes.
internal sealed class KeyringRevokeCommand : HostCommand
{
    public const string Key = "--key";

    public const string Unencrypted = "--unencrypted";

    public const string Yes = "--yes";

    public const string Action = "data_protection.keys_revoked";

    public override string Name => "keyring revoke";

    public override string Description => $"Revokes a key of the Data Protection key ring, named by {Key}, or every key stored unencrypted and not revoked with {Unencrypted}, so that nothing protected under it is accepted any more; without {Yes} it only names the keys. Refuses the default key. Run 'keyring reprotect' until it ends with exit code 0 first.";

    public override IReadOnlyList<CommandOption> Options { get; } =
    [
        new(Key, "The id of the key to revoke.", "key-id"),
        new(Unencrypted, "Every key stored unencrypted and not revoked, as the startup report counts them."),
        new(Yes, "Revokes the keys. Without it the command revokes nothing."),
    ];

    public override async Task<int> RunAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var named = context.Arguments.Value(Key);
        var unencrypted = context.Arguments.Has(Unencrypted);
        if ((named is null) == !unencrypted)
        {
            throw new CommandException(CommandErrorCodes.BadUsage, $"name the keys to revoke with {Key} <key-id> or {Unencrypted}, one of them", CommandExitCodes.BadUsage);
        }

        var keys = context.Services.GetRequiredService<IKeyManager>();
        var all = keys.GetAllKeys().ToDictionary(key => key.KeyId);
        List<IKey> chosen;
        if (named is not null)
        {
            if (!Guid.TryParse(named, out var id) || !all.TryGetValue(id, out var key))
            {
                throw new CommandException(CommandErrorCodes.UnknownRingKey, $"the key ring has no key '{named}'");
            }

            chosen = key.IsRevoked ? [] : [key];
        }
        else
        {
            var repository = context.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;
            var plaintext = repository is null ? [] : StoredKeyRing.PlaintextKeys(repository.GetAllElements());
            chosen = [.. plaintext.Where(all.ContainsKey).Select(id => all[id]).Where(key => !key.IsRevoked)];
        }

        if (chosen.Count == 0)
        {
            await context.Output.WriteLineAsync(named is null ? "No key of the key ring is stored unencrypted and not revoked; nothing to revoke." : $"The key {named} is already revoked; nothing to revoke.");
            return CommandExitCodes.Success;
        }

        chosen = [.. chosen.OrderBy(key => key.CreationDate)];
        var defaultKey = context.Services.GetRequiredService<IKeyRingProvider>().GetCurrentKeyRing().DefaultKeyId;
        if (chosen.Any(key => key.KeyId == defaultKey))
        {
            throw new CommandException(
                CommandErrorCodes.DefaultRingKey,
                $"the key {defaultKey:D} is the default key of the key ring, so nothing was revoked; wait until a newer key is the default, which 'fluentcms keyring reprotect' names, and run 'fluentcms keyring reprotect' until it ends with exit code 0",
                CommandExitCodes.BadUsage);
        }

        foreach (var key in chosen)
        {
            await context.Output.WriteLineAsync($"  {key.KeyId:D}: made {Moment(key.CreationDate)} UTC, expires {Moment(key.ExpirationDate)} UTC");
        }

        if (!context.Arguments.Has(Yes))
        {
            var options = named is null ? Unencrypted : $"{Key} {named}";
            throw new CommandException(
                CommandErrorCodes.RingKeyRevocationNotConfirmed,
                $"nothing was revoked. Revoking these {chosen.Count} keys ends every sign-in cookie, reset link and other value Data Protection protected under them, and a stored value 'fluentcms keyring reprotect' did not protect again under the default key can no longer be read; run 'fluentcms keyring revoke {options} {Yes}' to revoke them");
        }

        foreach (var key in chosen)
        {
            keys.RevokeKey(key.KeyId, "fluentcms keyring revoke");
        }

        var ids = string.Join(',', chosen.Select(key => key.KeyId.ToString("D")));
        OidcLog.RingKeysRevoked(context.Services.GetRequiredService<ILogger<KeyringRevokeCommand>>(), chosen.Count, ids);

        var operation = context.Services.GetRequiredService<IOperationContextAccessor>().Current;
        var source = (operation is null ? EventSource.FromSystem(context.Services.GetRequiredService<TimeProvider>().GetUtcNow()) : EventSource.From(operation)) with { SiteId = Guid.Empty };
        await context.Services.GetRequiredService<IActivityLog>().WriteAsync(
            new ActivityEntry(Action)
            {
                TargetType = "data_protection_keys",
                TargetLabel = named is null ? "unencrypted" : named,
                Details = new Dictionary<string, string?>
                {
                    ["revoked"] = ids,
                    ["count"] = chosen.Count.ToString(CultureInfo.InvariantCulture),
                },
            },
            source,
            cancellationToken);

        await context.Output.WriteLineAsync($"Revoked {chosen.Count} keys of the key ring. Restart every instance now: one that is not restarted keeps the ring it read for up to 24 hours, and accepts what these keys protected until then.");
        return CommandExitCodes.Success;
    }

    private static string Moment(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
