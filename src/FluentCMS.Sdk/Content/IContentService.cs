using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using FluentCMS.Publishing;
using FluentCMS.Schema;

namespace FluentCMS.Content;

/// <summary>
/// The only path to content for HTTP, GraphQL, MCP and host code. Every operation runs in the ambient
/// <see cref="OperationContext"/>, which gives the principal, site and locale, and applies permissions, field limits,
/// hooks, validation and versions. This form works on <see cref="ContentDocument"/> and names the type on each call.
/// </summary>
public interface IContentService
{
    /// <summary>Reads one entry.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">What to read, or <see langword="null"/> for the published entry in the locale of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry, or <see langword="null"/> when it does not exist or the principal may not read it.</returns>
    /// <exception cref="ValidationException">The options are not valid, or the principal may not read the type or its drafts.</exception>
    Task<ContentDocument?> GetAsync(string type, Guid id, GetOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Reads a page of entries.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="query">What to read. A missing site or locale is that of the operation. Another site than that of the operation is refused, except for the system principal.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The page.</returns>
    /// <exception cref="ValidationException">The query is not valid, or the principal may not read the type or its drafts.</exception>
    Task<PagedResult<ContentDocument>> QueryAsync(string type, ContentQuery query, CancellationToken cancellationToken = default);

    /// <summary>Creates the draft of a new entry in the site and locale of the operation.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="entry">The values. System fields are set by the engine.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not create entries of the type.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<ContentDocument> CreateAsync(string type, ContentDocument entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the draft in the locale of the operation. A field left out is cleared, unless the principal may not write
    /// or read it, in which case it keeps its value; so do relation targets it may not read. Fields named under
    /// <c>fallbacks</c> count as left out. With an expected version of 0, this adds a locale the entry does not have yet.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="entry">The values. System fields are set by the engine.</param>
    /// <param name="expectedVersion">The version the change was based on.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<ContentDocument> UpdateAsync(string type, Guid id, ContentDocument entry, int expectedVersion, CancellationToken cancellationToken) =>
        UpdateAsync(type, id, entry, expectedVersion, null, cancellationToken);

    /// <summary>
    /// Replaces the draft as <see cref="UpdateAsync(string, Guid, ContentDocument, int, CancellationToken)"/> does, saying how
    /// the values were read. The overload without options calls this one with none, so a decorator implements this one.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="entry">The values. System fields are set by the engine.</param>
    /// <param name="expectedVersion">The version the change was based on.</param>
    /// <param name="options">How the values were read, or <see langword="null"/> for a read through the fallback chain.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<ContentDocument> UpdateAsync(string type, Guid id, ContentDocument entry, int expectedVersion, UpdateOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Changes the draft in the locale of the operation with a JSON merge patch: a null removes a field, and an object merges into a single component or a JSON field.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="patch">The changes.</param>
    /// <param name="expectedVersion">The version the change was based on.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<ContentDocument> PatchAsync(string type, Guid id, ContentDocument patch, int expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks that the principal of the operation may update an entry, by the rules
    /// <see cref="UpdateAsync(string, Guid, ContentDocument, int, UpdateOptions?, CancellationToken)"/> checks before it writes,
    /// and refuses as it refuses. It is a read: it opens no transaction and changes nothing. It says nothing of a single
    /// field, which a grant may still withhold, nor of a value or a hook, which only the update sees. An entry whose draft
    /// the principal may read in none of its locales is not found here, even where an update of it would be let through, so
    /// that this tells nobody of an entry that a read does not. The default refuses every call, so that a service that does not make the check answers no caller as
    /// allowed; a decorator passes it on.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale the update would be in, or <see langword="null"/> for that of the operation. It may be one the entry does not have yet, which an update adds, or one the principal may not read: where the principal may read the draft in another locale of the entry, both are answered as the update is.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the principal may update the entry.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type in the locale, whether or not the entry exists.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist, or the principal may read its draft in no locale or may not update it.</exception>
    /// <exception cref="ValidationException">The type does not exist, or the locale is not one of the site.</exception>
    /// <exception cref="NotSupportedException">The service does not make the check.</exception>
    Task RequireUpdateAsync(string type, Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This content service does not check an update apart from making it."));

    /// <summary>Moves an entry, in all its locales, to the trash.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the entry is in the trash.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not delete the entry in every one of its locales.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist, is in the trash already, or the principal may not reach it.</exception>
    Task DeleteAsync(string type, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Brings an entry, in all its locales, back from the trash.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not restore the entry in every one of its locales.</exception>
    /// <exception cref="EntryNotFoundException">The entry is not in the trash, or the principal may not reach it.</exception>
    Task<ContentDocument> RestoreAsync(string type, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a page of the entries in the trash, as drafts and in one locale. The principal needs <c>restore</c> or <c>purge</c> on the type and
    /// sees only the entries it may read as drafts, with the fields it may read; <c>deletedAt</c> and, where it may read who changed an entry, <c>deletedBy</c> say when and by whom.
    /// A relation is followed to targets that are not in the trash, and a filter on a relation never matches a target in the trash.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="query">What to read. Its status is ignored, since the trash is read as drafts, and so is its fallback. A missing site or locale is that of the operation, and every locale at once is refused.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The page.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may read the type but may neither restore nor purge its entries.</exception>
    /// <exception cref="ValidationException">The query is not valid, or the principal may not read the type or its drafts.</exception>
    Task<PagedResult<ContentDocument>> QueryTrashAsync(string type, ContentQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an entry in the trash for good, in all its locales: its content, its references, and every version of it, published ones included.
    /// The values it held are free to use again.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the entry is gone.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not purge the entry in every one of its locales.</exception>
    /// <exception cref="EntryNotFoundException">The entry is not in the trash, or the principal may not reach it.</exception>
    Task PurgeAsync(string type, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes the draft of one locale, under every rule a draft skips and with the references checked. Fields a localized
    /// type shares go with it, so a grant that does not cover the other published locales may only publish when those fields have not changed.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale, or that of the operation, and the version that was reviewed, or whatever the draft holds; <see langword="null"/> for both.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read, and the warnings.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not publish entries of the type in the locale, or the draft changes a field its grant does not cover.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">The draft is not valid to publish, or a reference is refused by the type's policy.</exception>
    /// <exception cref="PublishGateClosedException">A publish gate is closed for the draft.</exception>
    Task<PublishResult<ContentDocument>> PublishAsync(string type, Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes the draft of one locale as <see cref="PublishAsync(string, Guid, LocaleWriteOptions, CancellationToken)"/> does, and past a closed publish gate when
    /// <see cref="PublishOptions.BypassGate"/> asks for it and the principal may. The implementation of the interface calls that overload and refuses the bypass, so a decorator overrides it to pass the options on.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale, the version that was reviewed, and whether to bypass a closed gate.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read, and the warnings.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not publish entries of the type in the locale, or the draft changes a field its grant does not cover.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">The draft is not valid to publish, or a reference is refused by the type's policy.</exception>
    /// <exception cref="PublishGateClosedException">A publish gate is closed for the draft, and the principal did not ask to bypass it or may not.</exception>
    /// <exception cref="NotSupportedException">The options ask for the bypass, and this service does not implement the overload.</exception>
    [OverloadResolutionPriority(-1)]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The priority settles a call that would be ambiguous.")]
    Task<PublishResult<ContentDocument>> PublishAsync(string type, Guid id, PublishOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.BypassGate
            ? throw new NotSupportedException("This content service does not publish past a closed gate.")
            : PublishAsync(type, id, new LocaleWriteOptions { Locale = options.Locale, ExpectedVersion = options.ExpectedVersion }, cancellationToken);
    }

    /// <summary>Withdraws the published state of one locale. The draft stays.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not unpublish the whole entry in the locale.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">Another write published or withdrew this locale first.</exception>
    /// <exception cref="ValidationException">The entry is not published in the locale.</exception>
    Task<ContentDocument> UnpublishAsync(string type, Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Schedules a publish or an unpublish of one locale, or moves the one already scheduled for that action to the new time. It needs the permission, row rule,
    /// locale and site that doing it now needs, and a publish is checked against the references the principal can see. When it runs, the job acts as the system
    /// principal on behalf of this principal, and first checks again that this principal may still do it: one that has lost the role is refused, and nothing is published.
    /// A publish publishes the draft version that was scheduled: if the draft has been saved since, the schedule is skipped and nothing is published, and it must be scheduled again. A schedule that has failed or been skipped is final too.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="request">What to do and when.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The schedule.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not publish or unpublish entries of the type in the locale, or the entry changes a field its grant does not cover.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="ValidationException">The time is not in the future, the time zone is unknown, the time does not exist in the zone, or a reference is refused by the type's policy.</exception>
    /// <exception cref="PublishGateClosedException">A publish gate is closed for the draft to publish, and the principal did not ask to bypass it or may not.</exception>
    Task<ScheduleInfo> ScheduleAsync(string type, Guid id, ScheduleRequest request, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Cancels the schedule of one action in one locale. The same permission is needed as for scheduling it.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="action">The action whose schedule is cancelled.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the schedule is cancelled.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not publish or unpublish entries of the type in the locale.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="ValidationException">The action has no schedule in the locale.</exception>
    Task CancelScheduleAsync(string type, Guid id, ScheduleAction action, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Puts the published values back in the draft of one locale, as a new version. A field the principal may not write stays as the draft holds it, so the entry then stays modified.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale, or that of the operation, and the version being discarded, or whatever the draft holds; <see langword="null"/> for both.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type in the locale, or may write a field it may not read.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">The entry is not published in the locale, or a hook left a value that is not valid.</exception>
    Task<ContentDocument> DiscardDraftAsync(string type, Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Lists the versions of an entry in one locale, newest first. They are for those who manage content: a Delivery principal, even with a preview key, may not read them.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="limit">The most versions to return, the newest; <see langword="null"/> for all of them.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The versions, without their values.</returns>
    /// <exception cref="ValidationException">The type does not exist or the principal may not read it in the locale; the two read the same. Or the limit is below 1 or above the most a page of a list holds.</exception>
    /// <exception cref="ContentAccessDeniedException">The principal may read the type but does not manage content.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    Task<IReadOnlyList<VersionInfo>> GetVersionsAsync(string type, Guid id, LocaleOptions? options = null, int? limit = null, CancellationToken cancellationToken = default);

    /// <summary>Reads the values of one version, without what the principal may not read today, whatever it could when the version was saved.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="number">The number of the version.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The version, or <see langword="null"/> when there is no such version.</returns>
    /// <exception cref="ValidationException">The type does not exist or the principal may not read it in the locale; the two read the same.</exception>
    /// <exception cref="ContentAccessDeniedException">The principal may read the type but does not manage content.</exception>
    /// <exception cref="EntryNotFoundException">The entry has no row in the locale, is in the trash, or the principal may not reach it.</exception>
    Task<ContentDocument?> GetVersionAsync(string type, Guid id, int number, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a version the draft, as a new version and under the draft rules. It is a write of the principal's: a field it may
    /// not write or read keeps the value the draft holds, and so does a hidden or read-only one, except for the system principal.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="number">The number of the version.</param>
    /// <param name="options">The locale, or that of the operation, and the version being replaced, or whatever the draft holds; <see langword="null"/> for both.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type in the locale, or may write a field it may not read.</exception>
    /// <exception cref="EntryNotFoundException">The entry or the version does not exist in the locale, or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">The values are not valid for a draft today.</exception>
    Task<ContentDocument> RestoreVersionAsync(string type, Guid id, int number, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Compares two versions field by field, with blocks and rich text compared as trees, over what the principal may read of them.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="id">The id of the entry.</param>
    /// <param name="fromVersion">The number of the earlier version.</param>
    /// <param name="toVersion">The number of the later version.</param>
    /// <param name="options">The locale, or <see langword="null"/> for that of the operation.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The differences.</returns>
    /// <exception cref="ValidationException">The type does not exist or the principal may not read it in the locale; the two read the same.</exception>
    /// <exception cref="ContentAccessDeniedException">The principal may read the type but does not manage content.</exception>
    /// <exception cref="EntryNotFoundException">The entry or a version does not exist in the locale, or the principal may not reach it.</exception>
    Task<IReadOnlyList<VersionChange>> DiffAsync(string type, Guid id, int fromVersion, int toVersion, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Counts the entries that match a filter in the site and locale of the operation.</summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="options">The filter and the state of the entries to count, or <see langword="null"/> for every published entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The number of entries the principal may read.</returns>
    /// <exception cref="ValidationException">The filter is not valid, or the principal may not read the type or its drafts.</exception>
    Task<long> CountAsync(string type, CountOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs one operation on many entries. Each entry goes through the single call, with its permissions, rules, hooks, validation,
    /// publish policy, version and events, in a transaction of its own, so one that fails leaves the others as they ran. Cancellation
    /// stops between entries, and what ran is reported.
    /// </summary>
    /// <param name="type">The name of the content type.</param>
    /// <param name="request">What to do.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>One result for each entry.</returns>
    /// <exception cref="ValidationException">The request is not valid, its filter is not valid or may not be read, or the filter selects more entries than the cap. Nothing was written.</exception>
    /// <exception cref="ContentAccessDeniedException">The principal may not perform the operation on entries of the type. Nothing was written.</exception>
    /// <exception cref="InvalidOperationException">The call is inside a transaction, where one entry that fails could undo the others.</exception>
    Task<BulkResult> BulkAsync(string type, BulkRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IContentService"/> for one content class. It maps the class to and from <see cref="ContentDocument"/> and
/// goes through the same operations. Its system fields are set by the engine, and what they hold on a write is ignored.
/// </summary>
/// <typeparam name="T">The content class.</typeparam>
public interface IContentService<T>
    where T : ContentItem
{
    /// <summary>The name of the content type of <typeparamref name="T"/>.</summary>
    string Type { get; }

    /// <summary>
    /// The document service this one maps to and from, in the same operation. The members that do not map an entry go through
    /// it by default, so an implementation of this interface, such as a fake or a wrapper, writes them once, on the
    /// <see cref="IContentService"/> it returns here; a member added later that does not map an entry does the same.
    /// </summary>
    IContentService Documents { get; }

    /// <summary>Reads one entry.</summary>
    /// <param name="id">The id of the entry.</param>
    /// <param name="options">What to read, or <see langword="null"/> for the published entry in the locale of the operation. A class cannot hold every locale or rendered rich text, so these are refused.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry, or <see langword="null"/> when it does not exist or the principal may not read it.</returns>
    /// <exception cref="ValidationException">The options are not valid, or the principal may not read the type or its drafts.</exception>
    Task<T?> GetAsync(Guid id, GetOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Reads a page of entries.</summary>
    /// <param name="query">What to read. A missing site or locale is that of the operation. A class cannot hold every locale or rendered rich text, so these are refused.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The page.</returns>
    /// <exception cref="ValidationException">The query is not valid, or the principal may not read the type or its drafts.</exception>
    Task<PagedResult<T>> QueryAsync(ContentQuery query, CancellationToken cancellationToken = default);

    /// <summary>Creates the draft of a new entry in the site and locale of the operation.</summary>
    /// <param name="entry">The values.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not create entries of the type.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<T> CreateAsync(T entry, CancellationToken cancellationToken = default);

    /// <summary>Replaces the draft in the locale of the operation. A property with no value clears its field. A property the principal may not read is not sent, so it keeps its value, and nor is a hidden one, except from the system principal when it holds a value other than its default. Use a patch to write a field that cannot be read back, or to put a hidden value back to its default.</summary>
    /// <param name="id">The id of the entry.</param>
    /// <param name="entry">The values.</param>
    /// <param name="expectedVersion">The version the change was based on.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<T> UpdateAsync(Guid id, T entry, int expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>Changes the draft in the locale of the operation with a JSON merge patch. A patch names fields, which a class cannot do, so it is a document.</summary>
    /// <param name="id">The id of the entry.</param>
    /// <param name="patch">The changes.</param>
    /// <param name="expectedVersion">The version the change was based on.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not update entries of the type.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist or the principal may not reach it.</exception>
    /// <exception cref="VersionConflictException">The stored version is not the expected one.</exception>
    /// <exception cref="ValidationException">A value is refused or not valid.</exception>
    Task<T> PatchAsync(Guid id, ContentDocument patch, int expectedVersion, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.RequireUpdateAsync"/>
    Task RequireUpdateAsync(Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        Documents.RequireUpdateAsync(Type, id, options, cancellationToken);

    /// <summary>Moves an entry, in all its locales, to the trash.</summary>
    /// <param name="id">The id of the entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>A task that completes when the entry is in the trash.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not delete the entry in every one of its locales.</exception>
    /// <exception cref="EntryNotFoundException">The entry does not exist, is in the trash already, or the principal may not reach it.</exception>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
        Documents.DeleteAsync(Type, id, cancellationToken);

    /// <summary>Brings an entry, in all its locales, back from the trash.</summary>
    /// <param name="id">The id of the entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The entry with its system fields, without what the principal may not read.</returns>
    /// <exception cref="ContentAccessDeniedException">The principal may not restore the entry in every one of its locales.</exception>
    /// <exception cref="EntryNotFoundException">The entry is not in the trash, or the principal may not reach it.</exception>
    Task<T> RestoreAsync(Guid id, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.QueryTrashAsync"/>
    Task<PagedResult<T>> QueryTrashAsync(ContentQuery query, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.PurgeAsync"/>
    Task PurgeAsync(Guid id, CancellationToken cancellationToken = default) =>
        Documents.PurgeAsync(Type, id, cancellationToken);

    /// <inheritdoc cref="IContentService.PublishAsync(string, Guid, LocaleWriteOptions, CancellationToken)"/>
    Task<PublishResult<T>> PublishAsync(Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.PublishAsync(string, Guid, PublishOptions, CancellationToken)"/>
    [OverloadResolutionPriority(-1)]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The priority settles a call that would be ambiguous.")]
    Task<PublishResult<T>> PublishAsync(Guid id, PublishOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.BypassGate
            ? throw new NotSupportedException("This content service does not publish past a closed gate.")
            : PublishAsync(id, new LocaleWriteOptions { Locale = options.Locale, ExpectedVersion = options.ExpectedVersion }, cancellationToken);
    }

    /// <inheritdoc cref="IContentService.UnpublishAsync"/>
    Task<T> UnpublishAsync(Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.ScheduleAsync"/>
    Task<ScheduleInfo> ScheduleAsync(Guid id, ScheduleRequest request, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        Documents.ScheduleAsync(Type, id, request, options, cancellationToken);

    /// <inheritdoc cref="IContentService.CancelScheduleAsync"/>
    Task CancelScheduleAsync(Guid id, ScheduleAction action, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        Documents.CancelScheduleAsync(Type, id, action, options, cancellationToken);

    /// <inheritdoc cref="IContentService.DiscardDraftAsync"/>
    Task<T> DiscardDraftAsync(Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.GetVersionsAsync"/>
    Task<IReadOnlyList<VersionInfo>> GetVersionsAsync(Guid id, LocaleOptions? options = null, int? limit = null, CancellationToken cancellationToken = default) =>
        Documents.GetVersionsAsync(Type, id, options, limit, cancellationToken);

    /// <inheritdoc cref="IContentService.GetVersionAsync"/>
    Task<T?> GetVersionAsync(Guid id, int number, LocaleOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.RestoreVersionAsync"/>
    Task<T> RestoreVersionAsync(Guid id, int number, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="IContentService.DiffAsync"/>
    Task<IReadOnlyList<VersionChange>> DiffAsync(Guid id, int fromVersion, int toVersion, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        Documents.DiffAsync(Type, id, fromVersion, toVersion, options, cancellationToken);

    /// <summary>Counts the entries that match a filter in the site and locale of the operation.</summary>
    /// <param name="options">The filter and the state of the entries to count, or <see langword="null"/> for every published entry.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>The number of entries the principal may read.</returns>
    /// <exception cref="ValidationException">The filter is not valid, or the principal may not read the type or its drafts.</exception>
    Task<long> CountAsync(CountOptions? options = null, CancellationToken cancellationToken = default) =>
        Documents.CountAsync(Type, options, cancellationToken);

    /// <summary>
    /// Runs one operation on many entries, as <see cref="IContentService.BulkAsync"/> does. The entries to create are documents,
    /// as a patch is, so that each names only the fields it sets.
    /// </summary>
    /// <param name="request">What to do.</param>
    /// <param name="cancellationToken">A token to cancel the work.</param>
    /// <returns>One result for each entry.</returns>
    /// <exception cref="ValidationException">The request is not valid, its filter is not valid or may not be read, or the filter selects more entries than the cap. Nothing was written.</exception>
    /// <exception cref="ContentAccessDeniedException">The principal may not perform the operation on entries of the type. Nothing was written.</exception>
    /// <exception cref="InvalidOperationException">The call is inside a transaction, where one entry that fails could undo the others.</exception>
    Task<BulkResult> BulkAsync(BulkRequest request, CancellationToken cancellationToken = default) =>
        Documents.BulkAsync(Type, request, cancellationToken);
}
