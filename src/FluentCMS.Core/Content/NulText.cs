using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// PostgreSQL holds no U+0000 in a text or in jsonb and fails on a parameter with one, where SQLite and SQL Server take it.
// So that every database gives one answer, no text that holds it is looked for or stored (#4356).
internal static class NulText
{
    public const string Problem = "holds the character U+0000, which no text can hold";

    public static bool In(string? text) => text is not null && text.Contains('\0', StringComparison.Ordinal);

    // For a text of a request that a query looks for.
    public static void Refuse(string path, string? text)
    {
        if (In(text))
        {
            throw new ValidationException([new ValidationError(path, QueryErrorCodes.InvalidValue, $"The text {Problem}.")]);
        }
    }

    // Where a value holds such a text, as the end of an error path: empty for the value itself, or null when nowhere. A place
    // inside JSON or rich text is not named, because a key of it can be any text.
    public static string? PathIn(object? value)
    {
        switch (value)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Undefined }:
                return null;
            case string text:
                return In(text) ? "" : null;
            case JsonNode node:
                return In(node) ? "" : null;
            case RichText document:
                return InJson(document.Json) ? "" : null;
            case IEnumerable<KeyValuePair<string, object?>> values:
                foreach (var (name, item) in values)
                {
                    if (PathIn(item) is { } inside)
                    {
                        return $".{name}{inside}";
                    }
                }

                return null;
            case IDictionary:
                return In(EntryJson.ToNode(value)) ? "" : null;
            case IEnumerable items:
                var index = 0;
                foreach (var item in items)
                {
                    if (PathIn(item) is { } inner)
                    {
                        return $"[{index}]{inner}";
                    }

                    index++;
                }

                return null;
            default:
                return (value is JsonElement || !value.GetType().IsValueType) && In(EntryJson.ToNode(value)) ? "" : null;
        }
    }

    // Every other way to write the character is not JSON, so a document without this escape needs no parse. One that cannot
    // be read is for its own rule to refuse.
    public static bool InJson(string json)
    {
        if (!json.Contains("\\u0000", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return In(JsonDepth.Parse(json));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool In(JsonNode? node) => node switch
    {
        JsonObject properties => properties.Any(property => In(property.Key) || In(property.Value)),
        JsonArray items => items.Any(In),
        JsonValue value => value.TryGetValue<string>(out var text) && In(text),
        _ => false,
    };
}
