using System.Transactions;
using FluentCMS.Events;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FluentCMS.Plugins;

/// <summary>
/// The context of a plugin's tables: the one its migrations name in <c>[DbContext(typeof(PluginDbContext&lt;MyPlugin&gt;))]</c>,
/// with the history table <c>cms_{plugin}__migrations</c>, and the one its code queries them through. Core configures it with
/// the host's database and the plugin's model contributors; a plugin resolves it from the services of a scope. Core sees its
/// transactions: <c>IEventBus.PublishAsync</c> inside one that is open is refused, so a plugin stages an event in it with
/// <see cref="StageEventAsync"/>, or publishes after it commits.
/// </summary>
/// <typeparam name="TPlugin">The plugin the context belongs to.</typeparam>
public sealed class PluginDbContext<TPlugin> : DbContext, IPluginModelKey
    where TPlugin : class, IPlugin
{
    private readonly PluginModelOptionsExtension? _model;

    /// <summary>Creates the context.</summary>
    /// <param name="options">The options core registers for it.</param>
    public PluginDbContext(DbContextOptions<PluginDbContext<TPlugin>> options)
        : base(options)
    {
        _model = options.FindExtension<PluginModelOptionsExtension>();
    }

    string IPluginModelKey.ModelKey => _model?.Key ?? string.Empty;

    /// <summary>
    /// Begins a transaction on the context for a write, as <c>Database.BeginTransactionAsync</c> does, with the wait at its
    /// beginning bounded as a content write's is. Begin the transaction of <see cref="HoldSiteAsync"/> with it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait for the transaction.</param>
    /// <returns>The transaction, which the caller commits and disposes.</returns>
    /// <exception cref="InvalidOperationException">Core did not configure the context.</exception>
    /// <remarks>
    /// On SQLite a write transaction begins with <c>BEGIN IMMEDIATE</c>, which waits for the one write lock that any other
    /// writer holds, a site's deletion among them. That wait ends at <c>FluentCms:Content:LockTimeout</c>: the call then throws
    /// an exception of core's that the HTTP layer answers with 503 <c>FCMS2411</c> and a <c>Retry-After</c>, so the caller
    /// tries the whole write again. On PostgreSQL and SQL Server it begins the transaction as <c>Database.BeginTransactionAsync</c>
    /// does, and <see cref="HoldSiteAsync"/> bounds its own wait.
    /// </remarks>
    public Task<IDbContextTransaction> BeginWriteAsync(CancellationToken cancellationToken = default)
    {
        var hold = _model?.SiteHold ?? throw new InvalidOperationException("The context was not configured by FluentCMS, so it cannot begin a write.");
        return hold.BeginAsync(this, cancellationToken);
    }

    /// <summary>
    /// Holds the row of a site shared to the end of the context's current transaction, as a content write that adds an entry
    /// does, so that the site's deletion waits for the transaction and a row it adds goes with the plugin's cleanup of
    /// <c>SiteDeletedEvent</c>. Call it in the transaction, before the rows of the site, and hold several sites in ascending
    /// order of <see cref="SiteId.Value"/>.
    /// </summary>
    /// <param name="site">The site the transaction writes rows of.</param>
    /// <param name="cancellationToken">Cancels the wait for the hold.</param>
    /// <returns>A task that completes once the site is held.</returns>
    /// <exception cref="FluentCMS.Content.ValidationException">The site does not exist, or was deleted (<c>FCMS2301</c>).</exception>
    /// <exception cref="InvalidOperationException">The context has no transaction open, or core did not configure it.</exception>
    /// <remarks>
    /// The wait for the hold, behind a queued deletion of the site for example, ends at <c>FluentCms:Content:LockTimeout</c> on
    /// PostgreSQL and SQL Server: the call then throws an exception of core's that the HTTP layer answers with 503
    /// <c>FCMS2411</c> and a <c>Retry-After</c>, so the caller tries the whole write again. On SQLite the wait is at the
    /// context's own <c>BEGIN IMMEDIATE</c>, before the hold, for the one write lock that any writer holds: a transaction
    /// begun with <see cref="BeginWriteAsync"/> ends it the same way, and one begun otherwise at the command timeout of the
    /// connection. The ascending order over several sites is the caller's to keep: a hold does not check it.
    /// </remarks>
    public Task HoldSiteAsync(SiteId site, CancellationToken cancellationToken = default)
    {
        // A hold outside a transaction would end with its statement and guard nothing.
        if (Database.CurrentTransaction is null && Database.GetEnlistedTransaction() is null)
        {
            throw new InvalidOperationException("A site is held to the end of a transaction: begin one on the context (BeginWriteAsync) before HoldSiteAsync, and write the rows of the site in it.");
        }

        var hold = _model?.SiteHold ?? throw new InvalidOperationException("The context was not configured by FluentCMS, so it cannot hold a site.");
        return hold.HoldAsync(this, site.Value, cancellationToken);
    }

    /// <summary>
    /// Records an event in the context's current transaction, so that it is delivered if the transaction commits, also when
    /// the host stops right after the commit, and never if it rolls back. Call it in place of <c>IEventBus.PublishAsync</c>
    /// for what the transaction writes, as late in the transaction as you can.
    /// </summary>
    /// <param name="message">
    /// The event, of any type that <c>IEventBus.PublishAsync</c> takes. One without a source gets that of the current operation.
    /// It is written once for each outbox handler, so let it name rows by their ids rather than hold their content.
    /// </param>
    /// <param name="cancellationToken">Cancels recording the event.</param>
    /// <returns>A task that completes once the event is recorded.</returns>
    /// <exception cref="InvalidOperationException">The context has no transaction open, or core did not configure it.</exception>
    /// <remarks>
    /// Outbox handlers get the event at least once and may get it again, as they get any event: see
    /// <see cref="IOutboxEventHandler{TEvent}"/>. In-process handlers run as the commit returns and are not called again after
    /// a stop of the host. They are told where the transaction is committed through this context; for one that is committed
    /// elsewhere, as after <c>Database.UseTransaction</c>, the outbox handlers alone get the event, within about a minute.
    /// A <c>SaveChanges</c> that fails in the transaction, and any savepoint that is rolled back, takes the events staged since
    /// the savepoint with it. Where the transaction goes on and commits after that, an event staged before it that no outbox
    /// handler gets, since none is registered for it or only those of plugins that are off in its site, is not told to the
    /// in-process handlers either, and one staged after a savepoint that is rolled back by SQL of your own, past the context,
    /// may be told to them though it was undone, if no outbox handler gets it. The commit
    /// reads the outbox once to check the events that were staged, and throws where the database has given the transaction up,
    /// as PostgreSQL does after any statement that failed outside a savepoint. Staging an event twice in a transaction records
    /// it once. An event that is staged is not to be published too. The call saves nothing that the context tracks.
    /// </remarks>
    public Task StageEventAsync(CmsEvent message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("An event is staged in a transaction: begin one on the context (BeginWriteAsync) before StageEventAsync, or publish the event with IEventBus.PublishAsync.");
        }

        var staging = _model?.EventStaging ?? throw new InvalidOperationException("The context was not configured by FluentCMS, so it cannot stage an event.");
        return staging.StageAsync(this, message, cancellationToken);
    }

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        _model?.Conventions?.Invoke(configurationBuilder);

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var contributor in _model?.Contributors ?? [])
        {
            contributor.Configure(modelBuilder);
        }
    }
}
