using System.Runtime.CompilerServices;
using FluentCMS.Core.Schema;
using FluentCMS.Schema;

namespace FluentCMS.Core.Storage;

// The one place that says which types have tables of their own: the content model, its cache key and its annotation, the
// content migrations, the schema diff and the schema history all work on these. A type without a table of its own changes
// none of them.
internal static class TableTypes
{
    private static readonly ConditionalWeakTable<SchemaModel, SchemaModel> Narrowed = [];

    // The model itself when every type has tables, so that what hangs off the instance is not made twice.
    public static SchemaModel Of(SchemaModel schema) => Narrowed.GetValue(schema, static model =>
    {
        List<SchemaType> types = [.. model.ContentTypes, .. model.Components, .. model.Blocks];
        return types.TrueForAll(HasTable) ? model : new SchemaModel(types.Where(HasTable), model.FieldTypes);
    });

    public static SchemaSnapshot SnapshotOf(SchemaModel schema) => SchemaSnapshot.Of(Of(schema));

    private static bool HasTable(SchemaType type) => type.Storage == SchemaStorage.Table;
}
