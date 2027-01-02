# FluentCMS.Plugins.Abstractions

The plugin contracts of [FluentCMS](https://github.com/fluentcms/FluentCMS) that need EF Core or ASP.NET Core: `IPluginModelContributor` and `PluginDbContext<TPlugin>` for a plugin's own tables, `AddModel` and `AddMigrations` for its migration stream, and `MapGroup`, `MapManagement` and `MapDelivery` for its endpoints, with `Takes<T>` to describe in the OpenAPI document a body an endpoint reads by itself.

A plugin that adds rows of a site holds the site for them with `PluginDbContext<TPlugin>.HoldSiteAsync(site)`, in a transaction it began on the context with `BeginWriteAsync` and before the rows, so that a deletion of the site waits for the transaction and the rows go with the plugin's cleanup of `SiteDeletedEvent`; a site that is gone, also on an instance whose cache still has it, is refused with `FCMS2301` (`ValidationException`), and the transaction stays the plugin's to roll back. A hold that waits longer than `FluentCms:Content:LockTimeout`, as behind a deletion of the site, gives up with `FCMS2411` (503, `Retry-After`), as a content write does; on SQLite that wait is at `BeginWriteAsync`, for the database's one writer, and gives up the same way. Without an open transaction the member throws `InvalidOperationException`, since a hold lasts to the end of the transaction. Hold several sites in ascending order of `SiteId.Value`, and never in a content hook: on SQL Server a hold there and a deletion of the same site queued meanwhile wait for each other until a timeout fails the content write. A plain save holds nothing.

```csharp
await using var transaction = await database.BeginWriteAsync(cancellationToken);
await database.HoldSiteAsync(site, cancellationToken);
database.Add(row);
await database.SaveChangesAsync(cancellationToken);
await transaction.CommitAsync(cancellationToken);
```

An event that tells of the rows is staged in the same transaction with `StageEventAsync`, which writes it to the outbox there:

```csharp
await using var transaction = await database.BeginWriteAsync(cancellationToken);
database.Add(row);
await database.SaveChangesAsync(cancellationToken);
await database.StageEventAsync(new RowAdded(row.Id), cancellationToken);
await transaction.CommitAsync(cancellationToken);
```

- The event is delivered once the transaction commits, also when the host stops right after, and never if it rolls back. `IEventBus.PublishAsync` is refused inside the transaction (`FCMS2602`) and is still allowed after the commit, but a stop in between loses that event. Do not stage and publish the same event.
- Any event that may be published may be staged. Outbox handlers (`IOutboxEventHandler<T>`) get it at least once and have to bear a repeat. In-process handlers (`IEventHandler<T>`) run as the commit returns, before the code that follows it, and are not called again after a stop.
- Core reads the staged rows in the transaction before it commits, so the commit can throw where nothing was written wrong: on PostgreSQL a statement that failed outside a savepoint, such as an `ExecuteUpdate`, has aborted the transaction, and the commit then throws `PostgresException` 25P02 rather than roll back in silence. Nothing is stored and no handler is told. Do not catch a failed statement and go on to the commit.
- After a rollback to a savepoint, which EF does when a `SaveChanges` in the transaction fails, an event that no outbox handler gets, since none is registered or the plugin of each is off in the site, is not told to the in-process handlers either.
- The payload is stored once for each outbox handler, so let the event hold ids and not content.
- Commit the transaction that `BeginWriteAsync` gave. One that is committed past the context, as after `Database.UseTransaction`, reaches the outbox handlers alone, within about a minute.

The plugin then needs 1.5.0 or later: `SdkRange = "[1.5.0,2.0.0)"`. [Decision record 0018](https://github.com/fluentcms/FluentCMS/blob/main/docs/decisions/0018-stage-an-event-in-a-plugins-transaction.md) has the reasons.

A plugin references this package beside `FluentCMS.Sdk`. Like the SDK, it follows semantic versioning from 1.0.0 on. The `dotnet new fluentcms-plugin` template of `FluentCMS.Templates` starts a plugin with both, and [plugin migrations](https://github.com/fluentcms/FluentCMS/blob/main/docs/plugin-migrations.md) describes the migration stream.
