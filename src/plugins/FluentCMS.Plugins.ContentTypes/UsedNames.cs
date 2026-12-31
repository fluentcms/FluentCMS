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

    // False when the name was kept already.
    public async Task<bool> KeepAsync(string name, string typeId, CancellationToken cancellationToken) =>
        await store.TryAddAsync(Key(name), JsonSerializer.Serialize(new UsedName(typeId)), cancellationToken) is not null;

    public Task ForgetAsync(string name, CancellationToken cancellationToken) => store.DeleteAsync(Key(name), cancellationToken: cancellationToken);

    private static string Key(string name) => "used-name:" + name;

    private sealed record UsedName(string TypeId);
}
