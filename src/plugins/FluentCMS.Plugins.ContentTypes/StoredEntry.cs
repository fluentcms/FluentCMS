using FluentCMS.Content;
using FluentCMS.Hooks;

namespace FluentCMS.Plugins.ContentTypes;

// The stored values of the entry that is validated next in the scope, which a validator is not told; null for a new one.
internal sealed class StoredEntry
{
    public ContentDocument? Values { get; set; }
}

// Runs last, so that no hook writes another entry between it and the validation.
[HookOrder(int.MaxValue)]
internal sealed class StoredEntryHook(StoredEntry stored) : IBeforeValidateHook<ContentDocument>
{
    public ValueTask BeforeValidateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        stored.Values = context.Previous;
        return ValueTask.CompletedTask;
    }
}
