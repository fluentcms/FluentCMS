using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// A schema file as the schema tools read it: built and validated, so that a file that is not in the canonical form still
// compares by what it says.
internal static class SchemaFiles
{
    public static SchemaModel Read(string path, IFieldTypeRegistry fieldTypes) => new SchemaBuilder(fieldTypes).LoadSchemaFile(path).Build();

    // The types that have the id of a type defined at run time, in a file that Read took. A component of the host may have
    // the name of a runtime collection.
    public static HashSet<(SchemaTypeKind Kind, string Name)> RuntimeTypesIn(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return
        [
            .. document.RootElement.EnumerateObject()
                .Where(group => group.Value.ValueKind == JsonValueKind.Array)
                .SelectMany(group => group.Value.EnumerateArray(), (group, type) => (Kind: KindOf(group.Name), Type: type))
                .Where(item => item.Type.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && SchemaIds.IsValid(id.GetString()))
                .Select(item => (item.Kind, item.Type.GetProperty("name").GetString()!)),
        ];
    }

    private static SchemaTypeKind KindOf(string group) => group switch
    {
        "singletons" => SchemaTypeKind.Singleton,
        "components" => SchemaTypeKind.Component,
        "blocks" => SchemaTypeKind.Block,
        _ => SchemaTypeKind.Collection,
    };

    // A failure to read the file at all, as opposed to a file with errors, which SchemaValidationException carries.
    public static bool IsUnreadable(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}

// The field types of a process that runs no host, such as the fluentcms tool: core's, and for any other name one that it
// cannot check, since the plugin that registers it is not there. The names it stood in for are kept, so that the tool can
// say which fields a host still has to check.
internal sealed class UncheckedFieldTypes : IFieldTypeRegistry
{
    private readonly SortedSet<string> _unchecked = new(StringComparer.Ordinal);

    public IReadOnlyList<IFieldType> All => FieldTypeRegistry.Core.All;

    public IReadOnlyCollection<string> Unchecked => _unchecked;

    public IFieldType? Find(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (FieldTypeRegistry.Core.Find(name) is { } known)
        {
            return known;
        }

        _unchecked.Add(name);
        return new UncheckedFieldType(name);
    }

    private sealed class UncheckedFieldType(string name) : IFieldType
    {
        public string Name { get; } = name;

        public IReadOnlyList<Type> ClrTypes => [];

        public IReadOnlySet<FilterOperator> FilterOperators { get; } = new HashSet<FilterOperator>();

        public IReadOnlyList<FieldSettingDescriptor> Settings => [];

        public bool AcceptsAnySetting => true;

        public bool SupportsMultiple => true;

        public bool Sortable(SchemaField field) => false;

        public bool Indexable(SchemaField field) => true;

        public FieldStorageKind StorageKind(SchemaField field) => FieldStorageKind.Json;

        public bool TryCoerce(object? value, SchemaField field, out object? result, out string? message)
        {
            result = value;
            message = null;
            return true;
        }

        public JsonObject OpenApiSchema(SchemaField field) => [];
    }
}
