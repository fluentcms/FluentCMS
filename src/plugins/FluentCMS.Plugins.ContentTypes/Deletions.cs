using System.Text.Json;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.ContentTypes;

// A deletion for good as it was asked for. Names are kept, since what they name leaves the definitions. Replaces is the failed
// job that it was asked for again after, Failed the error of the job that failed since, and Ended when it was first seen done.
internal sealed record KeptDeletion(
    string TypeId,
    string Type,
    SchemaTypeKind Kind,
    string? FieldId,
    string? Field,
    Guid JobId,
    Guid? By,
    DateTimeOffset At,
    long Entries,
    Guid? Replaces = null,
    string? Failed = null,
    DateTimeOffset? Ended = null)
{
    public string Id => FieldId ?? TypeId;
}

// The deletions that were asked for and have not ended long ago, in the plugin store: a value for each, and a list of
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

    // Earlier is the job kept before this one was queued. Nothing more is done when another request has kept the deletion
    // since, with this job or with one that followed it.
    public async Task KeepAsync(KeptDeletion deletion, Guid? earlier, CancellationToken cancellationToken)
    {
        var value = JsonSerializer.Serialize(deletion);
        while (await store.TryAddAsync(Key(deletion.Id), value, cancellationToken) is null)
        {
            if (await store.GetAsync(Key(deletion.Id), cancellationToken) is not { } kept)
            {
                continue;
            }

            var job = JsonSerializer.Deserialize<KeptDeletion>(kept.Value)!.JobId;
            if (job == deletion.JobId || job != earlier)
            {
                return;
            }

            if (await store.TrySetAsync(Key(deletion.Id), value, kept.Version, cancellationToken) is not null)
            {
                break;
            }
        }

        await ChangeListAsync(ids => [.. ids.Where(id => id != deletion.Id).Append(deletion.Id).TakeLast(MaxListed)], cancellationToken);
    }

    // Nothing is written when the deletion was asked for again or forgotten meanwhile.
    public async Task NoteAsync(string id, Guid jobId, Func<KeptDeletion, KeptDeletion> note, CancellationToken cancellationToken)
    {
        if (await store.GetAsync(Key(id), cancellationToken) is { } kept && JsonSerializer.Deserialize<KeptDeletion>(kept.Value) is { } deletion && deletion.JobId == jobId)
        {
            await store.TrySetAsync(Key(id), JsonSerializer.Serialize(note(deletion)), kept.Version, cancellationToken);
        }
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
