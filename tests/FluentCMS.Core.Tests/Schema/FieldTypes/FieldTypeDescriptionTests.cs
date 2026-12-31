using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Schema;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Schema.FieldTypes;

// What a schema builder is told of a field type besides its settings, for the types of Core and those a plugin adds.
public class FieldTypeDescriptionTests
{
    [Theory]
    [InlineData("text", FieldStorageKind.Column, "String", true, true, true)]
    [InlineData("longText", FieldStorageKind.Column, "String", true, false, true)]
    [InlineData("richText", FieldStorageKind.Json, null, false, false, false)]
    [InlineData("integer", FieldStorageKind.Column, "Integer", true, true, false)]
    [InlineData("decimal", FieldStorageKind.Column, "Decimal", true, true, false)]
    [InlineData("boolean", FieldStorageKind.Column, "Boolean", true, true, false)]
    [InlineData("date", FieldStorageKind.Column, "String", true, true, false)]
    [InlineData("dateTime", FieldStorageKind.Column, "String", true, true, false)]
    [InlineData("json", FieldStorageKind.Json, null, false, true, false)]
    [InlineData("relation", FieldStorageKind.Reference, null, false, false, false)]
    [InlineData("component", FieldStorageKind.Column, null, false, false, false)]
    [InlineData("blocks", FieldStorageKind.Json, null, false, true, true)]
    public void ATypeOfCoreSaysWhatItsFieldsCanHave(string name, FieldStorageKind storage, string? kind, bool unique, bool indexed, bool length) =>
        Said(TestFields.Type(name)).ShouldBe((storage, kind, unique, indexed, length));

    [Theory]
    [InlineData(typeof(int), FieldStorageKind.Column, "Integer", true, false)]
    [InlineData(typeof(double?), FieldStorageKind.Column, "Decimal", true, false)]
    [InlineData(typeof(bool?), FieldStorageKind.Column, "Boolean", true, false)]
    [InlineData(typeof(string), FieldStorageKind.Column, "String", true, true)]
    [InlineData(typeof(Guid), FieldStorageKind.Column, "String", true, false)]
    [InlineData(typeof(Version), FieldStorageKind.Column, null, true, false)]
    [InlineData(typeof(string), FieldStorageKind.Json, null, false, false)]
    [InlineData(typeof(Guid), FieldStorageKind.Reference, null, false, false)]
    public void ATypeOfAPluginSaysItByItsStorageAndClrTypes(Type clrType, FieldStorageKind storage, string? kind, bool unique, bool length) =>
        Said(new PluginType(clrType, storage)).ShouldBe((storage, kind, unique, true, length));

    private static (FieldStorageKind? Storage, string? Kind, bool? Unique, bool? Indexed, bool? Length) Said(IFieldType type)
    {
        var said = FieldTypeDescription.Of(type).WithValueOf(type);
        return (said.Storage, said.ValueKind?.ToString(), said.SupportsUnique, said.SupportsIndexed, said.SupportsLength);
    }

    private sealed class PluginType(Type clrType, FieldStorageKind storage) : IFieldType
    {
        public string Name => "acme.value";

        public IReadOnlyList<Type> ClrTypes { get; } = [clrType];

        public IReadOnlySet<FilterOperator> FilterOperators { get; } = new HashSet<FilterOperator>();

        public IReadOnlyList<FieldSettingDescriptor> Settings { get; } = [];

        public bool Sortable(SchemaField field) => false;

        public bool Indexable(SchemaField field) => true;

        public FieldStorageKind StorageKind(SchemaField field) => storage;

        public bool TryCoerce(object? value, SchemaField field, out object? result, out string? message)
        {
            (result, message) = (value, null);
            return true;
        }

        public JsonObject OpenApiSchema(SchemaField field) => [];
    }
}
