using System.Text.Json;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// A deletion for good as it was asked for. Names are kept, since what they name leaves the definitions.
internal sealed record KeptDeletion(string TypeId, string Type, SchemaTypeKind Kind, string? FieldId, string? Field, Guid JobId, Guid? By, DateTimeOffset At, long Entries)
{
    public string Id => FieldId ?? TypeId;
}

// The deletions that were asked for and are not known to have ended, in the plugin store: a value for each, and a list of
// their ids, since the store lists no keys.
internal sealed class Deletions(IPluginStore<ContentTypesPlugin> store)
{
    private const string List = "deletions";

    // As many ids as a value of the store holds. An older one is left out of the list and still found by its id.
    private const int MaxListed = 300;

    public async Task<KeptDeletion?> FindAsync(string id, CancellationToken cancellationToken) =>
        await store.GetAsync(Key(id), cancellationToken) is { } kept ? JsonSerializer.Deserialize<KeptDeletion>(kept.Value) : null;

    public async Task<List<KeptDeletion>> ReadAsync(CancellationToken cancellationToken)
    {
        List<KeptDeletion> found = [];
        foreach (var id in Ids(await store.GetAsync(List, cancellationToken)))
        {
            if (await FindAsync(id, cancellationToken) is { } deletion)
            {
                found.Add(deletion);
            }
        }

        return found;
    }

    public async Task KeepAsync(KeptDeletion deletion, CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Serialize(deletion);
        while (await store.TryAddAsync(Key(deletion.Id), value, cancellationToken) is null)
        {
            if (await store.GetAsync(Key(deletion.Id), cancellationToken) is { } kept && await store.TrySetAsync(Key(deletion.Id), value, kept.Version, cancellationToken) is not null)
            {
                break;
            }
        }

        await ChangeListAsync(ids => [.. ids.Where(id => id != deletion.Id).Append(deletion.Id).TakeLast(MaxListed)], cancellationToken);
    }

    public async Task ForgetAsync(IReadOnlyCollection<string> ended, CancellationToken cancellationToken)
    {
        await ChangeListAsync(ids => [.. ids.Except(ended)], cancellationToken);
        foreach (var id in ended)
        {
            await store.DeleteAsync(Key(id), cancellationToken: cancellationToken);
        }
    }

    private async Task ChangeListAsync(Func<List<string>, List<string>> change, CancellationToken cancellationToken)
    {
        while (true)
        {
            var listed = await store.GetAsync(List, cancellationToken);
            var value = JsonSerializer.Serialize(change(Ids(listed)));
            var written = listed is null ? await store.TryAddAsync(List, value, cancellationToken) : await store.TrySetAsync(List, value, listed.Version, cancellationToken);
            if (written is not null)
            {
                return;
            }
        }
    }

    private static List<string> Ids(PluginStoreValue? listed) => listed is null ? [] : JsonSerializer.Deserialize<List<string>>(listed.Value)!;

    private static string Key(string id) => "deletion:" + id;
}
