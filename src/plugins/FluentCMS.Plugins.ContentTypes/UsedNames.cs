using System.Text.Json;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// The names of content types that were deleted for good or renamed. Role permissions, API keys, webhook subscriptions and
// workflow settings name a type and outlive it, so they would hold for a later type of that name: only a request that says so
// takes such a name again. Components and blocks are named by none of them.
internal sealed class UsedNames(IPluginStore<ContentTypesPlugin> store)
{
    public static bool Covers(SchemaTypeKind kind) => kind is SchemaTypeKind.Collection or SchemaTypeKind.Singleton;

    // Whether another type than this one had the name.
    public async Task<bool> WasUsedAsync(string name, string? typeId, CancellationToken cancellationToken) =>
        await store.GetAsync(Key(name), cancellationToken) is { } used && JsonSerializer.Deserialize<UsedName>(used.Value)?.TypeId != typeId;

    // The last type that had the name is the one that may take it back. False when it was kept for that type already.
    public async Task<bool> KeepAsync(string name, string typeId, CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Serialize(new UsedName(typeId));
        while (await store.TryAddAsync(Key(name), value, cancellationToken) is null)
        {
            if (await store.GetAsync(Key(name), cancellationToken) is not { } kept)
            {
                continue;
            }

            if (kept.Value == value)
            {
                return false;
            }

            if (await store.TrySetAsync(Key(name), value, kept.Version, cancellationToken) is not null)
            {
                break;
            }
        }

        return true;
    }

    public Task ForgetAsync(string name, CancellationToken cancellationToken) => store.DeleteAsync(Key(name), cancellationToken: cancellationToken);

    // The version of what is kept of a name, or null when nothing is.
    public async Task<long?> VersionAsync(string name, CancellationToken cancellationToken) => (await store.GetAsync(Key(name), cancellationToken))?.Version;

    // Nothing is forgotten when the name was kept for another type since.
    public Task ForgetAsync(string name, long version, CancellationToken cancellationToken) => store.DeleteAsync(Key(name), version, cancellationToken);

    private static string Key(string name) => "used-name:" + name;

    private sealed record UsedName(string TypeId);
}
