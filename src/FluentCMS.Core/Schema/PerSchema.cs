using System.Runtime.CompilerServices;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// Keeps what is built from a model with that model: built once for each, and gone when the model is.
internal sealed class PerSchema<T>(ISchemaAccessor schemas, Func<SchemaModel, T> create)
    where T : class
{
    private readonly ConditionalWeakTable<SchemaModel, T> _built = [];

    public T Current => _built.GetValue(schemas.Current, model => create(model));
}
