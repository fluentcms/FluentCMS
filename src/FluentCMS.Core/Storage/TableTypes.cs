using FluentCMS.Core.Schema;
using FluentCMS.Schema;

namespace FluentCMS.Core.Storage;

// The one place that says which types have tables of their own: the EF model is keyed on them and carries them as its
// annotation. Every type has a table today, so this is the whole schema, and ContentModelBuilder maps every type without
// asking here; a type without a table has to be left out there too.
internal static class TableTypes
{
    public static SchemaSnapshot SnapshotOf(SchemaModel schema) => SchemaSnapshot.Of(schema);
}
