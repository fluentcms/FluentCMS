using System.Collections;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Schema;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.ContentTypes;

// Holds an entry of a runtime type to MaxEntryBytes when its draft is saved. A field validator is the one contract that says
// which type an entry has and runs on every write, an import and a restored version included. A run counts once, at its first
// field of the entry itself. A publish writes what a draft already holds, so it is not refused.
internal sealed class EntrySizeValidator(IOptions<ContentTypesOptions> options) : IFieldValidator<object>
{
    private const int ScalarBytes = 24;

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256 };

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
        if (Size(context.Values, max) > max)
        {
            context.AddError("", ContentTypesErrorCodes.EntryTooLarge, $"The entry is larger than {max} bytes, the most an entry of '{context.Type.Name}' may hold.");
        }

        return ValueTask.CompletedTask;
    }

    // About the bytes of the value as JSON. It stops once the count is over max.
    internal static long Size(object? value, long max)
    {
        switch (value)
        {
            case null:
                return 4;
            case string text:
                return Encoding.UTF8.GetByteCount(text) + 2;
            case RichText document:
                return Encoding.UTF8.GetByteCount(document.Json);
            case JsonNode node:
                return Encoding.UTF8.GetByteCount(node.ToJsonString(Relaxed));
            case JsonElement element:
                return Encoding.UTF8.GetByteCount(element.GetRawText());
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                var fields = 2L;
                foreach (var (name, inner) in pairs)
                {
                    fields += name.Length + 4 + Size(inner, max - fields);
                    if (fields > max)
                    {
                        break;
                    }
                }

                return fields;
            case IEnumerable items:
                var list = 2L;
                foreach (var item in items)
                {
                    list += 1 + Size(item, max - list);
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
