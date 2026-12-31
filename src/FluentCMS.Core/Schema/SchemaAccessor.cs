using System.Collections.Immutable;
using FluentCMS.Schema;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FluentCMS.Core.Schema;

// Holds the model in force. A swap replaces it whole, so a reader that took Current keeps a model that does not change.
internal sealed class SchemaAccessor(SchemaModel initial, ILogger<SchemaAccessor>? logger = null, bool replaceable = true) : ISchemaAccessor
{
    private readonly ILogger _logger = logger ?? NullLogger<SchemaAccessor>.Instance;

    // Held while the listeners of a swap run, so that they hear of two swaps in the order the models took force.
    private readonly Lock _swap = new();

    private ImmutableList<Listener> _listeners = [];

    private InForce _inForce = new(initial, 1);

    public SchemaModel Current => Volatile.Read(ref _inForce).Model;

    public long Version => Volatile.Read(ref _inForce).Version;

    public IDisposable OnChange(Action<SchemaModel> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);

        var registration = new Listener(this, listener);
        ImmutableInterlocked.Update(ref _listeners, static (all, added) => all.Add(added), registration);
        return registration;
    }

    // Completes the model the host starts with, before anything works on it. That is no change of the schema, so the version
    // stays and no listener hears of it.
    public void Begin(SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        ThrowIfNotReplaceable();
        Volatile.Write(ref _inForce, new InForce(model, _inForce.Version));
    }

    public void Swap(SchemaModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        ThrowIfNotReplaceable();

        // The lock lets its own thread in again, and the listeners after this one would then hear of the two models in reverse.
        if (_swap.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException($"A listener of {nameof(ISchemaAccessor)}.{nameof(OnChange)} cannot replace the schema: the change it was told of has not reached every listener yet.");
        }

        lock (_swap)
        {
            Volatile.Write(ref _inForce, new InForce(model, _inForce.Version + 1));
            foreach (var listener in Volatile.Read(ref _listeners))
            {
                try
                {
                    listener.Call(model);
                }
                catch (Exception exception)
                {
                    SchemaLog.ListenerFailed(_logger, exception);
                }
            }
        }
    }

    public void ThrowIfNotReplaceable()
    {
        if (!replaceable)
        {
            throw new InvalidOperationException($"The schema cannot be replaced: the host registers its {nameof(SchemaModel)} after AddFluentCms, so the container keeps giving that one. Register it before AddFluentCms.");
        }
    }

    private sealed record InForce(SchemaModel Model, long Version);

    private sealed class Listener(SchemaAccessor owner, Action<SchemaModel> call) : IDisposable
    {
        public void Call(SchemaModel model) => call(model);

        public void Dispose() => ImmutableInterlocked.Update(ref owner._listeners, static (all, ended) => all.Remove(ended), this);
    }
}

internal static partial class SchemaLog
{
    [LoggerMessage(EventId = 9316, Level = LogLevel.Error, Message = "A listener of the schema failed; the schema was replaced all the same.")]
    public static partial void ListenerFailed(ILogger logger, Exception exception);
}
