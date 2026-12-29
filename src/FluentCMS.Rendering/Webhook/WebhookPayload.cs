using System.Text.Json;

namespace FluentCMS.Rendering;

// What the receiver reads of a delivery's body: its event, and of the data what names a change.
internal sealed record WebhookPayload(string Event, string? Type, Guid? DocumentId, IReadOnlyList<string>? Tags, IReadOnlyList<string>? Types)
{
    // Null unless the body is a JSON object with an event.
    public static WebhookPayload? Parse(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (Text(document.RootElement, "event") is not { } name)
            {
                return null;
            }

            var data = Property(document.RootElement, "data");
            return new WebhookPayload(name, Text(data, "type"), Guid.TryParse(Text(data, "documentId"), out var id) ? id : null, Texts(data, "tags"), Texts(data, "types"));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that is not valid UTF-8 or UTF-16, which is found only when it is read.
            return null;
        }
    }

    private static JsonElement Property(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement node, string name) =>
        Property(node, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;

    private static string[]? Texts(JsonElement node, string name) =>
        Property(node, name) is { ValueKind: JsonValueKind.Array } values
            ? [.. values.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
            : null;
}
