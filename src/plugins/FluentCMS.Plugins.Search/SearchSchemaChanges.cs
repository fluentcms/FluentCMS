using System.Threading.Channels;
using FluentCMS.Jobs;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Search;

// Queues search.rebuild for a type, in every site where the plugin is enabled, when a change of the schema changes which of
// its fields are searched. Each instance queues its own when the change reaches it, since a job may run on an instance that
// has not heard of the change yet; the last to hear queues one that every instance can run, and a rebuild with nothing to do
// writes nothing. A type that is gone or retired queues none: its rows are not served, and are there when it is restored.
internal sealed class SearchSchemaChanges(
    ISchemaAccessor schemas,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<SearchSchemaChanges> logger) : BackgroundService
{
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(30);

    private readonly Channel<string> _types = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _gate = new();

    private Dictionary<string, string> _searched = [];
    private IDisposable? _changes;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _searched = Searched(schemas.Current);
        _changes = schemas.OnChange(_ => Compare());

        // For a change between the two lines above.
        Compare();
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _changes?.Dispose();
        return base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        _changes?.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _types.Reader.WaitToReadAsync(stoppingToken))
            {
                HashSet<string> types = new(StringComparer.Ordinal);
                while (_types.Reader.TryRead(out var type))
                {
                    types.Add(type);
                }

                while (!await TryQueueAsync(types, stoppingToken))
                {
                    await Task.Delay(Retry, time, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void Compare()
    {
        lock (_gate)
        {
            var now = Searched(schemas.Current);
            foreach (var (type, fields) in now)
            {
                if (fields != _searched.GetValueOrDefault(type, ""))
                {
                    _types.Writer.TryWrite(type);
                }
            }

            _searched = now;
        }
    }

    // The searched fields of each type, which is empty for a type with none.
    private static Dictionary<string, string> Searched(SchemaModel schema) => schema.ContentTypes.ToDictionary(
        type => type.Name,
        type => string.Join(' ', SearchText.Fields(type).Select(field => field.Name).Order(StringComparer.Ordinal)),
        StringComparer.Ordinal);

    // Removes from the set each type that is queued in every site, so that another try goes on from there.
    private async Task<bool> TryQueueAsync(HashSet<string> types, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var plugins = scope.ServiceProvider.GetRequiredService<IPluginState>();
            var scheduler = scope.ServiceProvider.GetRequiredService<IJobScheduler>();
            var sites = await scope.ServiceProvider.GetRequiredService<ISiteDirectory>().ListAsync(cancellationToken);
            foreach (var type in types.ToList())
            {
                foreach (var site in sites)
                {
                    if (await plugins.IsEnabledAsync(SearchPlugin.Name, site, cancellationToken))
                    {
                        var job = await scheduler.EnqueueAsync<SearchRebuildJob, SearchRebuildPayload>(new SearchRebuildPayload(type), SearchRebuildJob.Options(site.Value), cancellationToken);
                        SearchLog.TypeRebuildQueued(logger, type, site.Value, job);
                    }
                }

                types.Remove(type);
            }

            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            SearchLog.TypeRebuildNotQueued(logger, exception);
            return false;
        }
    }
}
