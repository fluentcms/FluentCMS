# 0018 Let a plugin stage an event in the transaction of its own write

## Status

Accepted, 31 Dec 2026. It settles [#4361](https://github.com/fluentcms/FluentCMS/issues/4361) and replaces the line of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) that declined such a member before 1.0.

## Date

2026-12-31

## Context

Core writes the outbox rows of an event in the transaction of the content write, so a stop of the host loses neither or both. A plugin could not do so. `IEventBus.PublishAsync` is refused with `FCMS2602` inside the transaction of a `PluginDbContext<TPlugin>`, since its end cannot be seen there, so a plugin commits first and publishes then. A stop in between keeps the write and loses the event for good. In the workflows plugin that was the activity row, the webhook and the email of a move.

What limits the answer:

- `cms_outbox` is a table of core, and a plugin sees neither core nor its contexts. `FluentCMS.Sdk` references no EF Core, `FluentCMS.Plugins.Abstractions` does.
- A plugin's context has a connection and a transaction of its own. On SQLite there is one writer: a second connection that wrote the outbox would wait for the transaction of its own caller, and give up with `FCMS2411`.
- An event of a transaction that did not commit must never be delivered, and one of a transaction that did must not be lost.

## Decision

**The member.** `PluginDbContext<TPlugin>` in `FluentCMS.Plugins.Abstractions` gains

```csharp
public Task StageEventAsync(CmsEvent message, CancellationToken cancellationToken = default);
```

beside `BeginWriteAsync` and `HoldSiteAsync`. It needs an open transaction on the context and throws `InvalidOperationException` without one. It saves nothing that the context tracks.

**How it is atomic.** Core adds the rows through its own `SystemDbContext`, which joins the plugin's connection and transaction (`SetDbConnection` and `UseTransaction`). The rows of the plugin and those of the outbox are in one database transaction, so this holds in the same way on the three providers:

- SQLite: the staging writes on the connection that has the write lock already, so it waits for nobody.
- PostgreSQL and SQL Server: the rows are uncommitted rows of the plugin's transaction, which no drain sees before the commit. A statement that fails goes back to a savepoint and leaves the transaction to the plugin.

It needs no migration: the rows are those a published event has.

**What may be staged.** Any event that may be published, of the plugin or of core, as `EntryStageChangedEvent` is. An event without a source gets that of the current operation.

**The payload.** It has no limit of its own, as a published event has none. It is serialized before a row is written and stored once for each outbox handler, so an event names rows by their ids rather than hold their content. A payload that the database refuses fails the call, not the transaction.

**Names.** A row names its handler, and the registration of the handler has the type to read the payload as. So the plugin that staged an event need not be loaded when it is delivered. A row whose handler is not registered any more waits and is a failed delivery after `OrphanAfter`, as before.

**Delivery.**

- At least once, and in the order the events were staged, among those of core and for the handlers of one plugin. Two transactions that overlap may commit in the other order, as those of core may. A handler bears a repeat, and `EventDelivery.Key` is the same for each.
- In-process handlers (`IEventHandler<T>`) run as the commit of the context returns, once. What they miss by a stop is not repeated, as with a published event.
- A transaction that rolls back delivers nothing, to either kind of handler.
- Before the commit core reads, in the transaction, which staged events the outbox has. On PostgreSQL a statement that fails outside a savepoint, such as an `ExecuteUpdate`, aborts the transaction, and a commit then rolls back without an error, which EF reports as a commit. The read fails there, so the commit throws and no handler is told. It costs one read by an index for each commit of a transaction that staged something, on every provider.
- A savepoint that is rolled back takes the events staged since with it. The common case is a `SaveChanges` that fails in the transaction, since EF sets a savepoint before it. The read before the commit then says which events are left. One that no outbox handler gets, since none is registered for it or only those of plugins that are off in its site, has no row to tell, so the in-process handlers do not hear of it, also when it was staged before the savepoint (event 9629, debug).
- A savepoint that is rolled back past EF, by SQL or on the `DbTransaction`, is not seen. The read before the commit still finds the events it took, except those that no outbox handler gets, which the in-process handlers then hear of.
- A commit that the context does not make, as of a transaction given with `UseTransaction`, is not seen. The rows are delivered by the sweep, within about a minute, and the in-process handlers are not told.
- An event staged twice in a transaction is one event.

**What stays.** A plugin may publish after its commit as before, with the gap as before, and `PublishAsync` inside its transaction is still refused. An event is staged or published, not both.

**The workflows plugin** stages `EntryStageChangedEvent` and `EntryAssignedEvent` with the move or the assignment. Its emails had the same gap, so it stages an event of its own, too, whose outbox handler queues them.

## A write that core commits

Added with [#4391](https://github.com/fluentcms/FluentCMS/issues/4391), before `IRuntimeSchema` shipped. A change of the types defined at run time ([record 0017](0017-runtime-content-types.md)) commits in core, in a transaction that its caller never sees, so the caller hands over the events instead of staging them:

```csharp
Task<RuntimeSchemaResult> ApplyAsync(string definitions, long expectedVersion, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default);
```

`PurgeFieldAsync` and `PurgeTypeAsync` have the same parameter with a `RuntimeSchemaPurgeResult`.

- **Why a callback.** An event names the version and the ids that the change gives, which are known only inside it.
- **It only makes events of the result.** It runs in the transaction, under the lock that every change of the types waits for. It is synchronous, so it cannot await anything there, and it should return few and small events, since each is a row for every outbox handler.
- **Delivery** is that of a staged event: the outbox rows commit with the version, and a change that is refused or rolled back raises nothing. The in-process handlers run once the new model is in force on the instance and the lock is free, so one may read the new types and change them.
- **When nothing changed** it is not called: a save that makes no version, and a deletion that is under way already. A deletion whose job was lost, asked for again, queues another job without a version and is raised. A job that fills an index, queued again by a save that changes nothing, is not.
- **When it throws,** the change is undone and the caller gets the exception. To keep the change would lose the event without a word, which is the gap this closes.
- **Another instance** may have the model before the change for up to the five seconds in which it follows, so an outbox handler that runs there, or anyone who is told and asks it for the type, can get the old one. One of an older build, which [cannot take the change](0017-runtime-content-types.md#an-instance-that-cannot-take-the-definitions), has it until it is replaced.

## Not taken

- **The outbox mapped into the context of each plugin.** It is as atomic, but puts a table of core into the model and the migration snapshot of every plugin, and a later change of the table into all of them.
- **A staging table for each plugin,** which core moves to the outbox. It is a migration for each plugin and a second queue to drain.
- **`IEventBus.StageAsync(DbContext, ...)`.** It brings EF Core into the SDK, and takes a context that core may not have configured.
- **Holding the events in memory and writing them after the commit.** That is the gap itself.
- **A distributed transaction.** SQLite has none, and it needs a coordinator on the others.

## Consequences

- The transaction of a plugin is longer by an insert for each outbox handler of an event and the read before the commit. Stage late in it.
- Staging asks which plugins are disabled. Where the cached answer is older than 30 seconds, one read for the whole instance gets it on a second connection, as for a published event. It reads `cms_plugin_site`, which no plugin writes, so it does not wait for the plugin's own locks, nor for the write lock of SQLite. On a server whose connection pool is used up by transactions that all stage at that moment, it waits for a connection as they wait for it, until the pool's timeout fails them. A pool that small is a risk for any write that reads on another connection. Core could not warm the cache before without a read at the start of every transaction of every plugin.
- The media, webhooks, MCP and multi-site plugins stage theirs too ([#4374](https://github.com/fluentcms/FluentCMS/issues/4374)). The content types plugin writes through `IRuntimeSchema`, whose transaction is core's, so it gives its events to that write ([below](#a-write-that-core-commits)).
- A plugin that calls it needs 1.5.0 or later, which its `SdkRange` says.
