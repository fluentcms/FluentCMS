using FluentCMS.Content;
using FluentCMS.Schema;
using HotChocolate;
using HotChocolate.Configuration;
using HotChocolate.Execution;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.GraphQL;

// Builds the GraphQL schema from the content schema in force. HotChocolate asks for it when the host starts and again after
// each change of the content schema; meanwhile, and when a build fails, the schema before it goes on serving.
internal sealed class GraphQLSchemaBuilds(
    ISchemaAccessor schemas,
    IFieldTypeRegistry fieldTypes,
    IServiceScopeFactory scopes,
    ILogger<GraphQLPlugin> logger)
{
    private volatile bool _started;
    private bool _hostTypesOnly;

    // A failure of the first build stops the host, which reports it.
    public void Started() => _started = true;

    public bool HasRuntimeTypes => Runtime(schemas.Current).Count > 0;

    // For the next build alone, so that the one after a later change of the content schema tries every type again.
    public void LeaveOutRuntimeTypes(Exception exception)
    {
        GraphQLLog.RuntimeTypesLeftOut(logger, exception);
        _hostTypesOnly = true;
    }

    public void Build(HotChocolate.ISchemaBuilder schema)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var pageSize = services.GetRequiredService<IContentSurface>().DefaultPageSize;
            var model = Model(schemas.Current, pageSize);
            new ContentSchema(model, pageSize).AddTo(schema);

            var contributors = services.GetServices<IGraphQLSchemaContributor>().ToList();
            contributors.ForEach(contributor => contributor.Configure(schema));
            var contentTypes = model.ContentTypes.Count();
            var persisted = services.GetRequiredService<PersistedQueries>().Count;
            GraphQLLog.SchemaBuilt(logger, contentTypes, contributors.Count, persisted);
        }
        catch (Exception exception)
        {
            Failed(exception);
            throw;
        }

        schema.TryAddTypeInterceptor(new Failures(this));
    }

    // HotChocolate drops the exception of a build that replaces a schema.
    private void Failed(Exception exception)
    {
        if (_started)
        {
            GraphQLLog.SchemaNotRebuilt(logger, exception);
        }
    }

    // A type defined at run time whose names give a GraphQL name that is taken is left out, since it must neither stop the
    // host at its next start nor keep the schema from following a change. Two types of the host still stop it.
    private ContentModel Model(SchemaModel schema, int pageSize)
    {
        var runtime = Runtime(schema);
        if (_hostTypesOnly)
        {
            _hostTypesOnly = false;
            return new ContentModel(schema, fieldTypes, runtime.ToHashSet());
        }

        if (runtime.Count == 0 || Conflict(schema, pageSize, []) is null)
        {
            return new ContentModel(schema, fieldTypes);
        }

        HashSet<SchemaType> leftOut = [.. runtime];
        if (Conflict(schema, pageSize, leftOut) is null)
        {
            foreach (var type in runtime)
            {
                leftOut.Remove(type);
                if (Conflict(schema, pageSize, leftOut) is { } conflict)
                {
                    leftOut.Add(type);
                    GraphQLLog.TypeLeftOut(logger, type.Name, conflict);
                }
            }
        }

        return new ContentModel(schema, fieldTypes, leftOut);
    }

    private static List<SchemaType> Runtime(SchemaModel schema) =>
        [.. schema.ContentTypes.Concat(schema.Components).Concat(schema.Blocks).Where(type => type.Origin == SchemaOrigin.Runtime)];

    private string? Conflict(SchemaModel schema, int pageSize, HashSet<SchemaType> leftOut)
    {
        try
        {
            new ContentSchema(new ContentModel(schema, fieldTypes, leftOut), pageSize).AddTo(SchemaBuilder.New());
            return null;
        }
        catch (PluginException exception) when (exception.Code == GraphQLErrorCodes.SchemaConflict)
        {
            return exception.Message;
        }
    }

    // What fails after the types are handed over, such as a type of a contributor named like one of the content schema.
    private sealed class Failures(GraphQLSchemaBuilds builds) : TypeInterceptor
    {
        public override void OnCreateSchemaError(IDescriptorContext context, Exception error) => builds.Failed(error);
    }
}

// Builds the schema when the host starts, so that options that are not valid, a folder that is missing or a name the
// host's types give twice stop the host and not the first request. A type defined at run time never does: when the first
// build fails with such types, it runs once more without them. From then on each change of the content schema has it
// built again, in the background: the requests that are running end on the schema they began with.
internal sealed class GraphQLStartup(
    IRequestExecutorManager executors,
    GraphQLSchemaBuilds builds,
    ISchemaAccessor schemas,
    IOptions<GraphQLOptions> options) : IHostedService, IDisposable
{
    private IDisposable? _changes;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _ = options.Value;

        // Before the first build, so that a change while it runs is not missed.
        _changes = schemas.OnChange(_ => executors.EvictExecutor(GraphQLPlugin.SchemaName));
        try
        {
            await executors.GetExecutorAsync(GraphQLPlugin.SchemaName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && builds.HasRuntimeTypes)
        {
            builds.LeaveOutRuntimeTypes(exception);
            await executors.GetExecutorAsync(GraphQLPlugin.SchemaName, cancellationToken);
        }

        builds.Started();
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _changes?.Dispose();
}
