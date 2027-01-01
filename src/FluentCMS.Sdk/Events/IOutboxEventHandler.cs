using System.Diagnostics.CodeAnalysis;

namespace FluentCMS.Events;

/// <summary>
/// Hears events of one type and never misses one. The event is recorded in the transaction that raised it and a job
/// delivers it, so a handler runs after a crash too, at least once and possibly more than once: use
/// <see cref="EventDelivery.Key"/> to ignore a repeat. Register it with <c>cms.Events.AddOutboxHandler</c>.
/// On one instance, the outbox handlers of one plugin (or all of core's) are delivered one after another in the order the events were recorded, whatever their types; the handlers of different plugins run side by side.
/// A failed delivery waits for its retry while later events go on, and another instance may deliver the next events of the same plugin at the same time, so do not depend on order.
/// One order holds across plugins and instances: a handler with a <see cref="Hooks.HookOrderAttribute"/> above 0 gets an event only once the host's eviction of the Delivery API's output cache for that event has been delivered or has run out of attempts, so that it reads the Delivery API without the copy from before the change.
/// The event is recorded as JSON, in which the character U+0000, which PostgreSQL cannot store, is replaced by U+FFFD.
/// </summary>
/// <typeparam name="TEvent">The type of the event, which is matched exactly.</typeparam>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "It is the outbox counterpart of IEventHandler.")]
public interface IOutboxEventHandler<TEvent>
    where TEvent : CmsEvent
{
    /// <summary>Handles the event. A handler that throws is called again later with backoff, until it is out of attempts.</summary>
    /// <param name="message">The event.</param>
    /// <param name="delivery">Which delivery this is.</param>
    /// <param name="cancellationToken">Cancelled when the host is stopping and when the delivery has run out of time; a delivery that outlasts the time limit is abandoned and counted as failed.</param>
    /// <returns>A task that completes when the handler is done.</returns>
    ValueTask HandleAsync(TEvent message, EventDelivery delivery, CancellationToken cancellationToken);
}
