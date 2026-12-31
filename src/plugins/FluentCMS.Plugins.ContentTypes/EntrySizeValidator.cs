using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Schema;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.ContentTypes;

// Holds an entry of a runtime type to MaxEntryBytes when its draft is saved. A field validator is the one contract that says
// which type an entry has and runs on every write, an import and a restored version included. A run counts once, at its first
// field of the entry itself. A publish writes what a draft already holds, so it is not refused, and neither is a save of an
// entry over the limit that does not grow.
internal sealed class EntrySizeValidator(IOptions<ContentTypesOptions> options, StoredEntry stored) : IFieldValidator<object>
{
    private const int ScalarBytes = 24;

    private static readonly JsonDocumentOptions Deep = new() { MaxDepth = 256 };

    private IReadOnlyList<ValidatedField>? _run;

    public ValueTask ValidateAsync(object? value, ValidationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Type.Origin != SchemaOrigin.Runtime || context.Mode != ValidationMode.Draft || !ReferenceEquals(context.Container, context.Type)
            || context.Fields.Count == 0 || ReferenceEquals(context.Fields, _run))
        {
            return ValueTask.CompletedTask;
        }

        _run = context.Fields;
        var max = options.Value.MaxEntryBytes;
        if (Size(context.Values, max) > max && !IsNoLarger(context))
        {
            context.AddError("", ContentTypesErrorCodes.EntryTooLarge, $"The entry is larger than {max} bytes, the most an entry of '{context.Type.Name}' may hold.");
        }

        return ValueTask.CompletedTask;
    }

    private bool IsNoLarger(ValidationContext context) => stored.Find(context) is { } values
        && Size(context.Values, long.MaxValue) <= Size(values.Where(value => context.Type.FindField(value.Key) is not null || context.Values.ContainsKey(value.Key)), long.MaxValue);

    // About the bytes of the value as JSON, without the fields that have none, since a stored entry
    // leaves them out. It stops once the count is over max.
    internal static long Size(object? value, long max)
    {
        switch (value)
        {
            case null:
                return 4;
            case string text:
                return Encoding.UTF8.GetByteCount(text) + 2;
            case RichText document:
                return Size(JsonNode.Parse(document.Json, documentOptions: Deep), max);
            case JsonObject node:
                return Size(node.Select(pair => KeyValuePair.Create(pair.Key, (object?)pair.Value)), max);
            case JsonValue node:
                return node.TryGetValue<string>(out var plain) ? Size(plain, max) : ScalarBytes;
            case JsonElement json:
                return Encoding.UTF8.GetByteCount(json.GetRawText());
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                var fields = 2L;
                foreach (var (name, item) in pairs.Where(pair => pair.Value is not null))
                {
                    fields += name.Length + 4 + Size(item, max - fields);
                    if (fields > max)
                    {
                        break;
                    }
                }

                return fields;
            case IEnumerable items:
                var list = 2L;
                foreach (var element in items)
                {
                    list += 1 + Size(element, max - list);
                    if (list > max)
                    {
                        break;
                    }
                }

                return list;
            default:
                return ScalarBytes;
        }
    }
}
