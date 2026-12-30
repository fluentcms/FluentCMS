using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Schema;

// The model a scope works on: the one in force when the scope first asked, so that a request or a job that a swap falls into
// ends on the model it began with.
internal sealed class ScopeSchema(ISchemaAccessor schemas)
{
    public SchemaModel Model { get; } = schemas.Current;
}

// Tells the root container, which has no model of its own to keep, from a scope. A singleton is always given the provider of
// the root container, while a provider asked for itself answers itself.
internal sealed class RootServices(IServiceProvider root)
{
    public bool Is(IServiceProvider services) => ReferenceEquals(services.GetRequiredService<IServiceProvider>(), root);
}
