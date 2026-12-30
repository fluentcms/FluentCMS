using FluentCMS.Core.Schema;
using FluentCMS.Schema;

namespace FluentCMS.Core.Storage;

// The one place that says which types have tables of their own, and so which the EF model is built from and keyed on. Every
// type has one today, so this is the whole schema.
internal static class TableTypes
{
    public static SchemaSnapshot SnapshotOf(SchemaModel schema) => SchemaSnapshot.Of(schema);
}
