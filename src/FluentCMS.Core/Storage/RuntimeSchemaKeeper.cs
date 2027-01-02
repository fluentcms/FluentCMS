using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Storage;

internal sealed record RuntimeSchemaTimes
{
    // How often an instance reads the version of the definitions.
    public TimeSpan Refresh { get; init; } = TimeSpan.FromSeconds(5);

    // How long a job that removes values waits, so that no instance still works on the model before the change.
    public TimeSpan PurgeDelay { get; init; } = TimeSpan.FromMinutes(1);

    // How long an instance that has seen newer definitions may go on saving by the ones it has in force. A third of the wait
    // above, after which the fill of an index starts, so that it finds what such a save left out.
    public TimeSpan Behind => PurgeDelay / 3;

    // How long a job goes over entries before it hands the rest to the next one, well within the limit of an attempt.
    public TimeSpan Pass { get; init; } = TimeSpan.FromMinutes(20);

    // How long a change waits for another change of the schema.
    public TimeSpan LockWait { get; init; } = TimeSpan.FromSeconds(10);
}

// Keeps the model in force in step with the definitions of cms__schema_source: loads them when the host starts, follows a
// change that another instance applied, and puts one of this instance in force. Every read of the version is made under one
// gate, so that an older version never follows a newer one.
internal sealed class RuntimeSchemaKeeper(IServiceScopeFactory scopes, SchemaAccessor schemas, RuntimeModelChecks checks, EntryIndexes indexes, RuntimeSchemaTimes times, TimeProvider time, ILogger<RuntimeSchemaKeeper> logger) : IDisposable
{
    // The row of cms__schema_source that has the definitions.
    public const string Source = "types";

    // The row that says which index rows of the entries are whole. Its version is its own.
    public const string IndexSource = "indexes";

    private static readonly TimeSpan FailureLogInterval = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _told = new();
    private long _version;
    private long _indexVersion;
    private long _refused;
    private long _taken;
    private long _readAt = long.MinValue;
    private (long Version, long At) _failed;
    private LaggingSince? _lagging;
    private long? _failureToldAt;
    private LaggingSince? _laggingTold;

    public long Version => Volatile.Read(ref _version);

    // Whether the newest version this instance has seen is one it cannot take, or has not put in force for too long.
    public bool Refuses => Volatile.Read(ref _refused) > Version
        || (Volatile.Read(ref _lagging) is { } lagging && lagging.InForce == Version && time.GetElapsedTime(lagging.At) >= times.Behind);

    // Part of the start, before any hosted service of a plugin. What fails here stops the host: on a model without the types
    // whose entries are stored, plugins would take those entries for gone.
    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await ReadAsync(cancellationToken) is not { } row || row.Version == _version)
            {
                return;
            }

            var model = Compose(row);
            await FollowIndexesAsync(cancellationToken);
            schemas.Begin(model);
            _version = row.Version;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Follows the definitions when their version is another than the one in force. A read that began after the caller asked
    // answers for it too, so that requests which come together make one.
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var asked = time.GetTimestamp();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_readAt > asked)
            {
                return;
            }

            var began = time.GetTimestamp();
            var (version, indexVersion) = await VersionsAsync(cancellationToken);
            _readAt = began;
            LagsTooLong(version ?? 0);

            // A version that failed is tried again at each poll, and not by each request that names an unknown type: what the
            // plugins of the host add to a model may fail once and not the next time.
            var failed = version == _failed.Version && time.GetElapsedTime(_failed.At) < times.Refresh / 2;
            var row = version is null || version == _version || failed ? null : await ReadAsync(cancellationToken);
            var model = row is null ? null : TryCompose(row);
            if (row is not null && model is null)
            {
                _failed = (row.Version, time.GetTimestamp());
            }

            // After the definitions, so that it is never older than they are, and in force before them: a field that was
            // indexed again is not taken for whole by what was known of it before.
            if (row is not null || (indexVersion ?? 0) != _indexVersion)
            {
                await FollowIndexesAsync(cancellationToken);
            }

            if (row is null || model is null)
            {
                return;
            }

            try
            {
                schemas.Swap(model);
                Volatile.Write(ref _version, row.Version);
                RuntimeSchemaLog.Followed(logger, row.Version);
            }
            catch (InvalidOperationException exception)
            {
                _failed = (row.Version, time.GetTimestamp());
                Refuse(row.Version, exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Whether an entry may be written by the model in force, with the definitions that the database has now, as the transaction
    // of the context sees them. An instance that is only behind may for a while: it follows by its timer. It reads on the
    // context and waits for no gate, since a write that holds a connection and its rows would else wait for one that wants a
    // connection.
    public async Task<bool> MayWriteAsync(CmsDbContext context, CancellationToken cancellationToken)
    {
        var rows = context.Set<SchemaSourceRow>().AsNoTracking().Where(row => row.Name == Source);
        var version = await rows.Select(row => (long?)row.Version).FirstOrDefaultAsync(cancellationToken) ?? 0;
        if (version <= Version)
        {
            return true;
        }

        if (LagsTooLong(version) || version == Volatile.Read(ref _refused))
        {
            return false;
        }

        return version == Volatile.Read(ref _taken)
            || await rows.FirstOrDefaultAsync(cancellationToken) is not { } row
            || TryCompose(row) is not null
            || row.Version != Volatile.Read(ref _refused);
    }

    // Measured from when this instance first saw a version above the one it has in force, whatever keeps it from following.
    private bool LagsTooLong(long latest)
    {
        var inForce = Version;
        var lagging = Volatile.Read(ref _lagging);
        if (latest <= inForce)
        {
            Interlocked.CompareExchange(ref _lagging, null, lagging);
            return false;
        }

        if (lagging?.InForce != inForce)
        {
            var seen = new LaggingSince(inForce, time.GetTimestamp());
            lagging = Interlocked.CompareExchange(ref _lagging, seen, lagging) is { } other && other.InForce == inForce ? other : seen;
        }

        if (time.GetElapsedTime(lagging.At) < times.Behind)
        {
            return false;
        }

        if (latest != Volatile.Read(ref _refused) && Interlocked.Exchange(ref _laggingTold, lagging) != lagging)
        {
            RuntimeSchemaLog.Lagging(logger, latest, inForce, times.Behind);
        }

        return true;
    }

    // Puts a model this instance has stored in force, unless a later one is already.
    public async Task PutInForceAsync(SchemaModel model, long version, SchemaSourceRow? index)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            if (index is not null && index.Version > _indexVersion)
            {
                Use(index);
            }

            if (version > _version)
            {
                schemas.Swap(model);
                _version = version;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    // Null when it fails. Definitions that core itself refuses are for another build of the host. Anything else came from the
    // code of a plugin, and says nothing of the definitions: the instance is then only behind.
    private SchemaModel? TryCompose(SchemaSourceRow row)
    {
        try
        {
            var model = Compose(row);
            Volatile.Write(ref _taken, row.Version);
            return model;
        }
        catch (Exception exception) when (exception is SchemaValidationException or FluentCmsConfigurationException)
        {
            Refuse(row.Version, exception);
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (FailureIsToTell())
            {
                RuntimeSchemaLog.NotComposed(logger, row.Version, exception.GetType().Name, exception);
            }

            return null;
        }
    }

    private bool FailureIsToTell()
    {
        lock (_told)
        {
            if (_failureToldAt is { } at && time.GetElapsedTime(at) < FailureLogInterval)
            {
                return false;
            }

            _failureToldAt = time.GetTimestamp();
            return true;
        }
    }

    private void Refuse(long version, Exception exception)
    {
        if (Interlocked.Exchange(ref _refused, version) != version)
        {
            RuntimeSchemaLog.NotFollowed(logger, version, exception);
        }
    }

    private SchemaModel Compose(SchemaSourceRow row)
    {
        var model = SchemaComposition.Compose(schemas.Current, row.Definitions);
        checks.ThrowIfRefused(model);
        return model;
    }

    private async Task FollowIndexesAsync(CancellationToken cancellationToken)
    {
        if (await ReadAsync(cancellationToken, IndexSource) is { } row && row.Version != _indexVersion)
        {
            Use(row);
        }
    }

    private void Use(SchemaSourceRow index)
    {
        indexes.Use(IndexState.Parse(index.Definitions, index.Version));
        _indexVersion = index.Version;
    }

    private async Task<SchemaSourceRow?> ReadAsync(CancellationToken cancellationToken, string name = Source)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await RowsOf(scope).FirstOrDefaultAsync(row => row.Name == name, cancellationToken);
    }

    private async Task<(long? Types, long? Indexes)> VersionsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var versions = await RowsOf(scope).Where(row => row.Name == Source || row.Name == IndexSource).ToDictionaryAsync(row => row.Name, row => (long?)row.Version, cancellationToken);
        return (versions.GetValueOrDefault(Source), versions.GetValueOrDefault(IndexSource));
    }

    private static IQueryable<SchemaSourceRow> RowsOf(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<SystemDbContext>().Set<SchemaSourceRow>().AsNoTracking();

    private sealed record LaggingSince(long InForce, long At);
}

internal sealed class RuntimeSchemaRefreshService(RuntimeSchemaKeeper keeper, RuntimeSchemaTimes times, TimeProvider time, ILogger<RuntimeSchemaRefreshService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        using var timer = new PeriodicTimer(times.Refresh, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await keeper.RefreshAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                    {
                        RuntimeSchemaLog.NotRead(logger, exception.GetType().Name, exception);
                    }

                    failing = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

// A request that names a type this instance does not know may name one that another instance has just added. It is in front of
// everything that takes the model of the request's scope, so the whole of the request sees what this finds. A request that
// names a known type, or none, asks nothing.
internal sealed class RuntimeSchemaRefreshMiddleware(RequestDelegate next, RuntimeSchemaKeeper keeper, ISchemaAccessor schemas, ILogger<RuntimeSchemaRefreshMiddleware> logger)
{
    private const string TypeParameter = "type";

    public Task InvokeAsync(HttpContext context) =>
        FluentCmsSurface(context) && context.GetRouteValue(TypeParameter) is string type && !IsKnown(schemas.Current, type)
            ? RefreshAsync(context)
            : next(context);

    private async Task RefreshAsync(HttpContext context)
    {
        try
        {
            await keeper.RefreshAsync(context.RequestAborted);
        }
        catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            RuntimeSchemaLog.NotRead(logger, exception.GetType().Name, exception);
        }

        await next(context);
    }

    private static bool IsKnown(SchemaModel schema, string type) =>
        schema.FindContentType(type) is not null || schema.FindComponent(type) is not null || schema.FindBlock(type) is not null;

    private static bool FluentCmsSurface(HttpContext context) => context.GetEndpoint()?.Metadata.GetMetadata<FluentCmsSurfaceMetadata>() is not null;
}

internal static partial class RuntimeSchemaLog
{
    [LoggerMessage(EventId = 9317, Level = LogLevel.Information, Message = "The content types defined at run time follow version {Version}.")]
    public static partial void Followed(ILogger logger, long version);

    [LoggerMessage(EventId = 9318, Level = LogLevel.Error, Message = "This instance cannot take version {Version} of the content types defined at run time, which another build of the host stored. It keeps the types it has and refuses to save entries of these types until it is replaced.")]
    public static partial void NotFollowed(ILogger logger, long version, Exception exception);

    [LoggerMessage(EventId = 9319, Level = LogLevel.Warning, Message = "The version of the content types defined at run time could not be read ({ExceptionType}); this instance keeps the types it has.")]
    public static partial void NotRead(ILogger logger, string exceptionType, Exception exception);

    [LoggerMessage(EventId = 9326, Level = LogLevel.Warning, Message = "Version {Version} of the content types defined at run time could not be put in force ({ExceptionType}); this instance keeps the types it has and tries again.")]
    public static partial void NotComposed(ILogger logger, long version, string exceptionType, Exception exception);

    [LoggerMessage(EventId = 9327, Level = LogLevel.Error, Message = "This instance has not followed version {Version} of the content types defined at run time for {Behind} and still has version {InForce}. It refuses to save entries of these types until it follows.")]
    public static partial void Lagging(ILogger logger, long version, long inForce, TimeSpan behind);
}
