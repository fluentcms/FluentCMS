using FluentCMS.Events;

namespace FluentCMS.Schema;

/// <summary>
/// The content types, components and blocks that are defined while the host runs. Core keeps their definitions, holds a change
/// to the rules that protect stored entries, and puts a new <see cref="SchemaModel"/> in force on every instance. It asks no
/// permission and writes no activity, so the code that calls it does both. Resolve it from a scope, such as a request.
/// </summary>
/// <remarks>
/// Definitions are JSON in the form of a schema file, where each type and field may also have an <c>id</c> and
/// <c>retired</c>. A type or field is matched to the one in force by its id, else by its name, and a field also by its
/// <c>formerNames</c>; one that matches none is new and is given an id. A field or a type that is given replaces the one in
/// force with everything it says. What a change leaves out, types and fields alike, stays as it is, so no change deletes:
/// a type or field goes by <c>"retired": true</c>, comes back by <c>"retired": false</c>, and stays as it is when the change
/// does not say. A field whose stored form changes while its type has no entries, such as its type, <c>multiple</c> or the
/// target of its relation, is given a new id, and its old id is refused from then on. So a caller goes on from the definitions
/// that an apply returns, not from those it sent.
/// <para>
/// A change may raise events of the caller, by the <c>raise</c> of <see cref="ApplyAsync"/>, <see cref="PurgeFieldAsync"/> and
/// <see cref="PurgeTypeAsync"/>. They are recorded for the outbox handlers in the transaction of the change, so a host that stops
/// right after it does not lose them, and a change that is refused or rolled back raises none. In-process handlers run before the call
/// returns, once the new model is in force on this instance, and one that fails does not undo the change. Another instance may
/// still have the model before the change when an event reaches it.
/// </para>
/// <para>
/// <c>raise</c> must only make events of the result it is given. It runs inside the transaction, while every other change of the
/// types waits, so it must not write, call a service or wait for anything. It returns few and small events, since each is written
/// there once for every outbox handler of it, and an empty list for none. When it throws, or returns null or a list with a null in
/// it, the change is undone, nothing is raised and the caller gets the exception. It is not called when nothing changed.
/// </para>
/// </remarks>
public interface IRuntimeSchema
{
    /// <summary>Reads the definitions in force from the database.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The definitions, with version 0 and no types before the first change.</returns>
    Task<RuntimeSchemaState> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Says what a change would do, and changes nothing.</summary>
    /// <param name="definitions">The types to add or change, as JSON.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The changes with their effect and the entries they touch, and why the change would be refused.</returns>
    Task<RuntimeSchemaPlan> PlanAsync(string definitions, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a change and puts the new model in force on this instance before it returns. Another instance follows within
    /// seconds, or when a request names a type it does not know. The scope of the call works on the new model from then on;
    /// a service of the scope that was resolved before keeps the model it has.
    /// </summary>
    /// <param name="definitions">The types to add or change, as JSON.</param>
    /// <param name="expectedVersion">The version the change was made against, from <see cref="ReadAsync"/>.</param>
    /// <param name="raise">
    /// Gives the events that the change raises, from its result; see the remarks of <see cref="IRuntimeSchema"/>. It is called only
    /// when the change makes a new version, and not for one that changes nothing.
    /// </param>
    /// <param name="cancellationToken">Cancels the work, up to the moment the change is stored.</param>
    /// <returns>What is in force now and what changed. A change that changes nothing makes no new version.</returns>
    /// <exception cref="RuntimeSchemaException">The change is refused, or another change came first.</exception>
    Task<RuntimeSchemaResult> ApplyAsync(string definitions, long expectedVersion, Func<RuntimeSchemaResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default);

    /// <summary>Counts what deleting a type or field for good would take, for the confirmation that comes before it.</summary>
    /// <param name="id">The id of the type or the field. A field that was deleted for good is counted by what its deletion has not removed yet.</param>
    /// <param name="cancellationToken">Cancels the count.</param>
    /// <returns>The entries of the type, the entries that hold a block of the type, or the entries that hold a value of the field, those in the trash included.</returns>
    /// <exception cref="RuntimeSchemaException">Nothing defined at run time has the id.</exception>
    Task<long> CountEntriesAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Counts the entries of every collection and singleton defined at run time, in one query.</summary>
    /// <param name="cancellationToken">Cancels the count.</param>
    /// <returns>The entries by the id of the type, over all sites, those in the trash included.</returns>
    Task<IReadOnlyDictionary<string, long>> CountEntriesByTypeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a retired field for good. It leaves the definitions at once, and a job then removes its values from the
    /// entries. The versions of an entry keep theirs. This cannot be undone. Asked for again, it queues another job only when
    /// none waits or runs.
    /// </summary>
    /// <param name="fieldId">The id of the field.</param>
    /// <param name="expectedVersion">The version the request was made against.</param>
    /// <param name="raise">
    /// Gives the events that the deletion raises, from its result; see the remarks of <see cref="IRuntimeSchema"/>. It is called only
    /// when this call stores the deletion or queues another job for it, and not when a job of it waits or runs already.
    /// </param>
    /// <param name="cancellationToken">Cancels the work, up to the moment the change is stored.</param>
    /// <returns>What is in force now, and the job that removes the values.</returns>
    /// <exception cref="RuntimeSchemaException">The field is not known or not retired, or another change came first.</exception>
    Task<RuntimeSchemaPurgeResult> PurgeFieldAsync(string fieldId, long expectedVersion, Func<RuntimeSchemaPurgeResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a retired type for good, with every entry of it. A job deletes the entries, and the type keeps its name in the
    /// definitions, marked <c>purging</c>, until they are gone. It cannot be restored meanwhile. This cannot be undone. Asked
    /// for again, it queues another job only when none waits or runs.
    /// </summary>
    /// <param name="typeId">The id of the type.</param>
    /// <param name="expectedVersion">The version the request was made against.</param>
    /// <param name="raise">
    /// Gives the events that the deletion raises, from its result; see the remarks of <see cref="IRuntimeSchema"/>. It is called only
    /// when this call stores the deletion or queues another job for it, and not when a job of it waits or runs already.
    /// </param>
    /// <param name="cancellationToken">Cancels the work, up to the moment the change is stored.</param>
    /// <returns>What is in force now, and the job that deletes the entries.</returns>
    /// <exception cref="RuntimeSchemaException">The type is not known, not retired or still named by a field, or another change came first.</exception>
    Task<RuntimeSchemaPurgeResult> PurgeTypeAsync(string typeId, long expectedVersion, Func<RuntimeSchemaPurgeResult, IReadOnlyList<CmsEvent>>? raise = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Says how the deletions for good stand whose jobs the host still has, one for each type and field. A deletion may take
    /// several jobs, one after another, and this follows them.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The deletions. One whose jobs were removed by the retention of jobs is not among them.</returns>
    Task<IReadOnlyList<RuntimeSchemaPurge>> ListPurgesAsync(CancellationToken cancellationToken = default);
}
