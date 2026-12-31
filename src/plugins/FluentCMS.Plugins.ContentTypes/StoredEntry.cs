using FluentCMS.Content;
using FluentCMS.Hooks;

namespace FluentCMS.Plugins.ContentTypes;

// The stored values of the entries that are being saved in the scope, which a validator is not told. A hook may save another
// entry before the one it runs for is validated again, so each is found by its id and locale.
internal sealed class StoredEntry
{
    // More than are ever saved inside one another. A scope may save any number after another.
    private const int MaxKept = 100;

    private readonly List<(object? Id, string Locale, ContentDocument? Values)> _kept = [];

    public void Keep(ContentDocument entry, OperationContext operation, ContentDocument? values)
    {
        if (_kept.Count == MaxKept)
        {
            _kept.RemoveAt(0);
        }

        _kept.Add((entry.GetValueOrDefault("id"), operation.Locale, values));
    }

    // Null for a new entry.
    public ContentDocument? Find(ValidationContext context)
    {
        var id = context.Values.GetValueOrDefault("id");
        return _kept.FindLast(kept => Equals(kept.Id, id) && kept.Locale == context.Operation.Locale).Values;
    }
}

// Runs last, so that it is not kept before the entries that other hooks save.
[HookOrder(int.MaxValue)]
internal sealed class StoredEntryHook(StoredEntry stored) : IBeforeValidateHook<ContentDocument>
{
    public ValueTask BeforeValidateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        stored.Keep(context.Entry, context.Operation, context.Previous);
        return ValueTask.CompletedTask;
    }
}
