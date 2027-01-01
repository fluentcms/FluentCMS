using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Schema;

namespace FluentCMS.Plugins.AiAssist;

// Whether an entry, as the caller read it, refers to an image: by a media field or a media node of rich text, its own or one
// of a component, a block or an inline block at any depth. The fields are those of the schema the caller reads, so a hidden
// one, a retired block type and a JSON field, which may hold any text, tie nothing.
internal sealed class AiEntryImages(SchemaModel schema, Guid mediaId)
{
    // The names core gives its field types, and the nodes of rich text; its constants are internal.
    public const string MediaField = "media";
    public const string RichTextField = "richText";
    private const string ComponentField = "component";
    private const string BlocksField = "blocks";
    private const string InlineBlock = "inlineBlock";

    // Core stores rich text up to 128 levels deep, past the reader's default of 64; its constant is internal to core.
    private static readonly JsonDocumentOptions RichTextJson = new() { MaxDepth = 128 };

    public static IEnumerable<SchemaField> FieldsOf(SchemaType type) =>
        type.Fields.Where(field => !field.Hidden && field.FieldType is MediaField or RichTextField or ComponentField or BlocksField);

    public bool In(SchemaType owner, ContentDocument values) =>
        FieldsOf(owner).Any(field => values.TryGetValue(field.Name, out var value) && In(field, value));

    private bool In(SchemaType? owner, JsonObject values) =>
        owner is not null && FieldsOf(owner).Any(field => In(field, values[field.Name]));

    // A media field reads as { "id", "type" }, or a list of them, rich text as its document and a single component as its
    // values; what is inside a block list or a repeated component is JSON, where a media field is the id alone.
    private bool In(SchemaField field, object? value) => value switch
    {
        ContentDocument media when field.FieldType == MediaField => media.TryGetValue("id", out var held) && held is Guid found && found == mediaId,
        ContentDocument group when ComponentOf(field) is { } component => In(component, group),
        IEnumerable<ContentDocument> many => many.Any(item => In(field, item)),
        RichText document => InRichText(JsonNode.Parse(document.Json, documentOptions: RichTextJson)),
        JsonArray items => items.Any(item => In(field, item)),
        JsonObject media when field.FieldType == MediaField => IsImage(media["id"]),
        JsonObject document when field.FieldType == RichTextField => InRichText(document),
        JsonObject group when field.FieldType == ComponentField => In(ComponentOf(field), group),
        JsonObject block when field.FieldType == BlocksField => In(BlockOf(block["type"]), block),
        JsonValue id when field.FieldType == MediaField => IsImage(id),
        _ => false,
    };

    private bool InRichText(JsonNode? node) =>
        node is JsonObject item
        && ((item["attrs"] is JsonObject attributes && Text(item["type"]) switch
            {
                MediaField => IsImage(attributes["mediaId"]),
                InlineBlock => attributes["data"] is JsonObject data && In(BlockOf(attributes["blockType"]), data),
                _ => false,
            })
            || (item["content"] is JsonArray children && children.Any(InRichText)));

    private SchemaType? ComponentOf(SchemaField field) =>
        field.Settings.TryGetValue(FieldSettings.Component, out var name) && name is string component ? schema.FindComponent(component) : null;

    private SchemaType? BlockOf(JsonNode? name) => Text(name) is { } block ? schema.FindBlock(block) : null;

    private bool IsImage(JsonNode? id) => Guid.TryParse(Text(id), out var found) && found == mediaId;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
