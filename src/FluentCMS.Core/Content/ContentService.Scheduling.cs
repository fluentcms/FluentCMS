using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Validation;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Hooks;
using FluentCMS.Jobs;
using FluentCMS.Localization;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Content;

// Schedules (spec 4.5). A schedule is a row in cms_schedule and the job that runs it, written in one transaction, so there is
// never one without the other. The row is what counts: a job runs only if the row is still pending and names that job, so a
// cancelled or moved schedule is never run by the job it left behind. The job acts as the system principal for the principal
// that scheduled it, after checking again that this principal may still do what it asked.
internal sealed partial class ContentService
{
    internal const string RefusedScheduleKey = "refusedSchedule";

    private const string DraftChanged = ContentErrorCodes.ScheduledDraftChanged + ": the draft changed after it was scheduled.";

    public Task<ScheduleInfo> ScheduleAsync(string type, Guid id, ScheduleRequest request, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        ScheduleAsync(type, id, request, options?.Locale, cancellationToken);

    internal async Task<ScheduleInfo> ScheduleAsync(string type, Guid id, ScheduleRequest request, string? locale, CancellationToken cancellationToken)
    {
        using var span = Span("schedule", type);

        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(request);

        var kind = request.Action == ScheduleAction.Unpublish ? ContentOperation.Unpublish : ContentOperation.Publish;
        var write = await BeginAsync(type, kind, cancellationToken, locale);

        // A schedule names who it acts for, and the anonymous visitor is nobody.
        if (write.Operation.AuditPrincipal.IsAnonymous)
        {
            throw new ContentAccessDeniedException(write.Type.Name, CorePermissions.OperationName(kind));
        }

        // Nothing here depends on the entry, so a request that is wrong reads the same whatever the id.
        if (request.BypassGate && kind != ContentOperation.Publish)
        {
            throw new ValidationException([new ValidationError("bypassGate", ValidationErrorCodes.InvalidValue, "Only a scheduled publish bypasses a publish gate.")]);
        }

        var (runAt, zone) = ScheduleTime.Resolve(request, time.GetUtcNow());

        var document = await InTransactionAsync(
            async () =>
            {
                // The row of the locale is held, once the entry is reached, before the version and shared hash are read, in
                // the lock order: a write that moves them, such as one that adds a locale, commits first and is read here, or
                // waits and then moves this schedule with the others (#3534).
                var (documents, document, target) = await ReachLocaleAsync(write, kind, id, cancellationToken);
                await HoldInOrderAsync([document], cancellationToken);
                documents = await store.DocumentsAsync(write.Type, id, write.Site, trashed: false, cancellationToken);
                document = documents.Find(item => item.Id == document.Id) ?? throw new EntryNotFoundException(write.Type.Name, id);
                string? shared = null;
                if (kind == ContentOperation.Publish)
                {
                    var draft = await store.ReadAsync(write.Type, document, ContentState.Draft, cancellationToken);
                    var published = await store.ReadAsync(write.Type, document, ContentState.Published, cancellationToken);
                    await CheckPublishGrantAsync(write, documents, document, target, draft, published, cancellationToken);
                    await CheckPublishGatesAsync(write, document, PublishGateOperation.Schedule, request.BypassGate, cancellationToken);
                    await CheckScheduledReferencesAsync(write, document, draft, target, strict: false, cancellationToken);
                    shared = SharedHashOf(write.Type, draft);
                }
                else
                {
                    await CheckUnpublishGrantAsync(write, document, target, cancellationToken);
                }

                var action = ActionName(request.Action);
                var pending = await schedules.PendingAsync(id, document.Locale, action, cancellationToken);
                var row = new ScheduleRow
                {
                    Id = pending?.Id ?? Guid.CreateVersion7(),
                    DocumentId = id,
                    Locale = document.Locale,
                    Action = action,
                    RunAtUtc = runAt,
                    TimeZone = zone,
                    Version = document.DraftVersion,
                    SharedHash = shared,
                    CreatedBy = write.Operation.AuditPrincipal.Id,
                    CreatedAt = write.Operation.Timestamp,
                    Claims = ClaimsOf(write.Operation),
                };

                var payload = new ScheduledPayload(row.Id, ActorOf(write.Operation), request.BypassGate);
                var job = request.Action == ScheduleAction.Publish
                    ? jobs.Create<ScheduledPublishJob, ScheduledPayload>(payload, runAt, new JobOptions { Site = write.Site })
                    : jobs.Create<ScheduledUnpublishJob, ScheduledPayload>(payload, runAt, new JobOptions { Site = write.Site });
                await schedules.SaveAsync(pending, row, job, cancellationToken);
                await schedules.SetMirrorAsync(id, document.Locale, action, runAt, cancellationToken);

                _pending.Add(new EntryChange(EntryChangeKind.Scheduled, write.Type.Name, id, document.Locale, document.DraftVersion, write.Operation) { ScheduleAction = action, ScheduleAt = runAt });
                return document;
            },
            cancellationToken);

        return new ScheduleInfo(request.Action, document.Locale, runAt, zone, document.DraftVersion);
    }

    public Task CancelScheduleAsync(string type, Guid id, ScheduleAction action, LocaleOptions? options = null, CancellationToken cancellationToken = default) =>
        CancelScheduleAsync(type, id, action, options?.Locale, cancellationToken);

    internal async Task CancelScheduleAsync(string type, Guid id, ScheduleAction action, string? locale, CancellationToken cancellationToken)
    {
        using var span = Span("cancel-schedule", type);

        ArgumentNullException.ThrowIfNull(type);

        if (!Enum.IsDefined(action))
        {
            throw new ValidationException([new ValidationError("action", ValidationErrorCodes.InvalidValue, "The action is not one that can be scheduled.")]);
        }

        var kind = action == ScheduleAction.Unpublish ? ContentOperation.Unpublish : ContentOperation.Publish;
        var write = await BeginAsync(type, kind, cancellationToken, locale);
        await InTransactionAsync(
            async () =>
            {
                // The schedule is ended before its mirror on the row is cleared, so the row is held first, in the lock order.
                var (documents, document, target) = await ReachLocaleAsync(write, kind, id, cancellationToken);
                await HoldInOrderAsync([document], cancellationToken);
                if (kind == ContentOperation.Publish)
                {
                    var draft = await store.ReadAsync(write.Type, document, ContentState.Draft, cancellationToken);
                    var published = await store.ReadAsync(write.Type, document, ContentState.Published, cancellationToken);
                    await CheckPublishGrantAsync(write, documents, document, target, draft, published, cancellationToken);
                }
                else
                {
                    await CheckUnpublishGrantAsync(write, document, target, cancellationToken);
                }

                var cancelled = await schedules.CancelAsync(id, document.Locale, ActionName(action), write.Operation.Timestamp, cancellationToken)
                    ?? throw new ValidationException([new ValidationError("", ContentErrorCodes.NotScheduled, $"This {write.Type.Name} has no {ActionName(action)} scheduled in this locale.")]);

                _pending.Add(new EntryChange(EntryChangeKind.ScheduleCancelled, write.Type.Name, id, document.Locale, cancelled.Version, write.Operation) { ScheduleAction = cancelled.Action });
                return document;
            },
            cancellationToken);
    }

    // What the job runs. The schedule is claimed, the principal that scheduled it is checked again with the roles it has now,
    // and the entry is published or unpublished as the system principal, all in one transaction: whatever fails leaves the
    // entry as it was. A refusal is final and is kept on the schedule; any other failure is left to the runner's retries,
    // and recorded when the last one has been used.
    internal async Task<ScheduleOutcome> RunScheduledAsync(Guid scheduleId, Guid jobId, ScheduleAction action, bool lastAttempt, CancellationToken cancellationToken, bool bypassGate = false)
    {
        var operation = Current();
        var name = ActionName(action);
        if (await schedules.FindAsync(scheduleId, cancellationToken) is not { Status: ScheduleRow.Pending } row || row.JobId != jobId || row.Action != name)
        {
            return ScheduleOutcome.Superseded;
        }

        try
        {
            return await InTransactionAsync(() => RunClaimedAsync(operation, row, action, jobId, bypassGate, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when ((IsRefusal(exception) || lastAttempt) && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // A scope that left a hook running saves nothing more, so the failure is then written in a scope of its own.
            await using var own = scopes.CreateAsyncScope();
            var ending = hooks.LeftRunning ? own.ServiceProvider.GetRequiredService<ScheduleStore>() : schedules;
            // A schedule moved since the rollback belongs to another job, whose time stays, and the refusal was not its (#3608).
            EntryChange? refused = null;
            var codes = IsRefusal(exception) ? RefusalCodes(exception) : null;
            var closed = codes is null
                ? await ending.FailAsync(row, jobId, time.GetUtcNow(), ErrorText(exception))
                : await ending.FailAsync(row, jobId, time.GetUtcNow(), RefusedSchedule.ErrorOf(codes, ErrorText(exception)), async on => refused = await StageRefusalAsync(on, operation, row, codes));

            if (codes is null)
            {
                throw;
            }

            if (!closed)
            {
                return ScheduleOutcome.Superseded;
            }

            ScheduleLog.Refused(logger, exception, row.Id, row.Action, row.DocumentId);
            if (refused is not null)
            {
                _pending.Add(refused);
                await PublishCommittedAsync();
            }

            return ScheduleOutcome.Failed;
        }
        finally
        {
            _scheduler = null;
        }
    }

    // Nobody waits for the answer of a schedule, so its refusal goes to the activity log, in the name of whoever scheduled it.
    // An entry that is gone has nothing to tell of.
    private async Task<EntryChange?> StageRefusalAsync(CmsDbContext on, OperationContext operation, ScheduleRow row, IReadOnlyList<string> codes)
    {
        var type = await on.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.DocumentId == row.DocumentId && document.Locale == row.Locale)
            .Select(document => document.Type)
            .FirstOrDefaultAsync(CancellationToken.None);
        if (type is null)
        {
            return null;
        }

        var change = new EntryChange(EntryChangeKind.ScheduleRefused, type, row.DocumentId, row.Locale, row.Version, operation) { ScheduleAction = row.Action, RefusalCodes = codes };
        foreach (var stager in stagers)
        {
            await stager.StageAsync(on, [change], CancellationToken.None);
        }

        return change;
    }

    // The entry's rows are held first, in the lock order, every locale since the publish takes the published ones, and the
    // schedule is read again under them: a write that moved it since the read before the transaction, such as one that
    // added a locale and moved its version, has committed, and one after waits for the job (#3524, #3534).
    private async Task<ScheduleOutcome> RunClaimedAsync(OperationContext operation, ScheduleRow found, ScheduleAction action, Guid jobId, bool bypassGate, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await HoldEveryRowAsync(found.DocumentId, await store.AllRowsAsync(found.DocumentId, cancellationToken), null, cancellationToken);
        if (await schedules.FindAsync(found.Id, cancellationToken) is not { Status: ScheduleRow.Pending } row || row.JobId != jobId)
        {
            return ScheduleOutcome.Superseded;
        }

        var state = await context.Documents.IgnoreQueryFilters().AsNoTracking()
            .Where(document => document.DocumentId == row.DocumentId && document.Locale == row.Locale)
            .Select(document => new { document.Type, document.DeletedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (state is null || state.DeletedAt is not null)
        {
            return await EndAsync(row, jobId, ScheduleRow.Skipped, "The entry is in the trash.", cancellationToken);
        }

        var type = schema.FindContentType(state.Type)
            ?? throw new EntryNotFoundException(state.Type, row.DocumentId);
        var documents = await store.DocumentsAsync(type, row.DocumentId, operation.Site, trashed: false, cancellationToken);
        if (documents.Find(item => item.Locale == row.Locale) is not { } document)
        {
            return await EndAsync(row, jobId, ScheduleRow.Skipped, "The entry is not in this site.", cancellationToken);
        }

        // A publish takes the draft that was scheduled, not whatever it has become: someone else may have edited it since. The
        // fields shared by every locale go out with this one, and can be saved through another without moving this version.
        if (action == ScheduleAction.Publish
            && (document.DraftVersion != row.Version
                || (row.SharedHash is not null && SharedHashOf(type, await store.ReadAsync(type, document, ContentState.Draft, cancellationToken)) != row.SharedHash)))
        {
            return await EndAsync(row, jobId, ScheduleRow.Skipped, DraftChanged, cancellationToken);
        }

        if (action == ScheduleAction.Publish ? document.Status == EntryStatus.Published : document.PublishedVersion is null)
        {
            return await EndAsync(row, jobId, ScheduleRow.Skipped, action == ScheduleAction.Publish ? "The entry is already published." : "The entry is not published.", cancellationToken);
        }

        if (!await schedules.CloseAsync(row.Id, jobId, ScheduleRow.Executed, now, null, cancellationToken))
        {
            return ScheduleOutcome.Superseded;
        }

        await schedules.SetMirrorAsync(row.DocumentId, row.Locale, row.Action, null, cancellationToken);

        var locale = row.Locale.Length == 0 ? null : row.Locale;
        if (row.Claims is not null)
        {
            _scheduler = await CheckSchedulerAsync(operation, row, type, action, locale, cancellationToken);
        }

        if (action == ScheduleAction.Publish)
        {
            await PublishRowAsync(type.Name, row.DocumentId, new PublishOptions { Locale = locale, ExpectedVersion = row.Version, BypassGate = bypassGate }, PublishGateOperation.ScheduledRun, [], cancellationToken);
        }
        else
        {
            await UnpublishRowAsync(type.Name, row.DocumentId, locale, cancellationToken);
        }

        return ScheduleOutcome.Executed;
    }

    // The principal that scheduled it, as it is now: an admin user's roles are read from cms_user_role, and every role's
    // grants as they are today, so a user that lost the role or was deactivated, and a role that lost the permission or
    // was deleted, no longer let the schedule through. An API key is read whole from cms_api_key, its claims kept on the
    // schedule unused, so a key revoked, expired or bound elsewhere since is held to that. The system principal then
    // publishes, and sees every reference target, so a publish is first held to what this principal can see. Its permissions
    // are the answer, which decide whether the publish may go past a closed gate.
    private async Task<EffectivePermissions> CheckSchedulerAsync(OperationContext operation, ScheduleRow row, SchemaType type, ScheduleAction action, string? locale, CancellationToken cancellationToken)
    {
        var refused = new ContentAccessDeniedException(type.Name, CorePermissions.OperationName(action == ScheduleAction.Publish ? ContentOperation.Publish : ContentOperation.Unpublish));
        if (operation.Actor is not { } actor || actor.IsSystem || actor.IsAnonymous)
        {
            throw refused;
        }

        var scheduler = actor.Kind == PrincipalKind.ApiKey
            ? await keys.CurrentAsync(actor.Id, cancellationToken) ?? throw refused
            : new Principal(actor.Kind, actor.Id, actor.Name, JsonSerializer.Deserialize<Dictionary<string, string>>(row.Claims!) ?? []);
        var asScheduler = operation with { Principal = scheduler, Actor = null };
        var kind = action == ScheduleAction.Publish ? ContentOperation.Publish : ContentOperation.Unpublish;
        var write = await BeginAsync(asScheduler, type.Name, kind, locale, cancellationToken);
        var (documents, document, target) = await ReachLocaleAsync(write, kind, row.DocumentId, cancellationToken);
        if (action == ScheduleAction.Publish)
        {
            var draft = await store.ReadAsync(write.Type, document, ContentState.Draft, cancellationToken);
            var published = await store.ReadAsync(write.Type, document, ContentState.Published, cancellationToken);
            await CheckPublishGrantAsync(write, documents, document, target, draft, published, cancellationToken);
            await CheckScheduledReferencesAsync(write, document, draft, target, strict: true, cancellationToken);
        }
        else
        {
            await CheckUnpublishGrantAsync(write, document, target, cancellationToken);
        }

        return write.Permissions;
    }

    // The reference rules of a publish that a system principal would not meet, asked as the principal that schedules. When it
    // is scheduled, a target that is not published yet is let through, since it may be by then; what the principal could never
    // reference is not. When it runs, everything counts. draft is the draft as this transaction read it.
    private async Task CheckScheduledReferencesAsync(WriteScope write, Document document, ContentDocument draft, AccessTarget target, bool strict, CancellationToken cancellationToken)
    {
        if (write.Type.UnpublishedReferences != UnpublishedReferencePolicy.Block)
        {
            return;
        }

        var check = new ValidationContext(write.Type, mapper.ValidationValues(write.Type, draft), write.Operation, ValidationMode.Publish);
        await CheckReferencesAsync(write, draft, document.DocumentId, target, check, [], cancellationToken, tolerateTargetState: !strict);

        var errors = new EntryErrors(schema, write.Type, write.Permissions, write.Target).ForPublish(check.Errors, EntryJson.Fields(write.Type, draft));
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }
    }

    // A publish scheduled for a draft that has moved since would be skipped when it is due (FCMS2409), so the write that moves
    // the draft skips it now and the mirror stops showing a publish that will not happen. Another locale's publish stops only
    // when the fields every locale shares changed, asked as the job asks it. documents are the entry's rows as this
    // transaction read them before the write, of every locale when the shared fields may have changed.
    private async Task<List<EntryChange>> SkipStalePublishesAsync(WriteScope write, IEnumerable<Document> documents, Document document, CancellationToken cancellationToken)
    {
        List<EntryChange> skipped = [];
        foreach (var scheduled in documents.Where(item => item.SchedulePublishAt is not null))
        {
            if (await schedules.PendingAsync(scheduled.DocumentId, scheduled.Locale, ScheduleRow.Publish, cancellationToken) is not { } pending)
            {
                continue;
            }

            if (scheduled.Locale != document.Locale
                && (pending.SharedHash is null || pending.SharedHash == SharedHashOf(write.Type, await store.ReadAsync(write.Type, scheduled, ContentState.Draft, cancellationToken))))
            {
                continue;
            }

            if (await schedules.EndPendingAsync(pending, ScheduleRow.Skipped, write.Operation.Timestamp, DraftChanged, cancellationToken))
            {
                skipped.Add(new EntryChange(EntryChangeKind.ScheduleCancelled, write.Type.Name, pending.DocumentId, pending.Locale, pending.Version, write.Operation) { ScheduleAction = pending.Action });
            }
        }

        return skipped;
    }

    // What a read of a draft adds when the last schedule of its locale was refused, for a principal that may update the entry:
    // the action, the time and the codes. It goes away without a write, once the locale has another schedule or the refusal is
    // over. Null too for a type with a field of this name, as for the gate.
    internal async Task<ContentDocument?> ReadRefusedScheduleAsync(string typeName, Guid id, string? locale, CancellationToken cancellationToken)
    {
        var operation = Current();
        if (schema.FindContentType(typeName) is not { } type || HasField(type, RefusedScheduleKey))
        {
            return null;
        }

        var resolved = await ResolveLocaleAsync(operation.Site, locale ?? operation.Locale, cancellationToken);
        var documentLocale = type.Localized ? resolved : "";
        if (resolved == ILocaleResolver.All)
        {
            return null;
        }

        try
        {
            if (await schedules.LastRefusedAsync(id, documentLocale, cancellationToken) is not var (row, codes))
            {
                return null;
            }

            var documents = await store.DocumentsAsync(type, id, operation.Site, trashed: false, cancellationToken);
            if (documents.Find(item => item.Locale == documentLocale) is not { } document || await RefusalIsOverAsync(type, documents, document, row, cancellationToken))
            {
                return null;
            }

            var target = new AccessTarget(operation.Site, resolved) { EntryLocales = [.. documents.Select(item => item.Locale)], Found = true };
            return await evaluator.CanAccessEntryAsync(operation, type, ContentOperation.Update, id, target, QueryStatus.Draft, cancellationToken)
                ? new ContentDocument { ["action"] = row.Action, ["at"] = row.CompletedAt, ["codes"] = codes.ToArray() }
                : null;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The note is an extra of the read, which answers without it.
            ContentLog.RefusedScheduleNotRead(logger, exception, type.Name, id, documentLocale);
            return null;
        }
    }

    // Whether the entry was published or unpublished in this locale since the refusal, or nothing is left of what the schedule
    // asked. Where the history cannot tell, it counts as over: no note is better than a false one.
    private async Task<bool> RefusalIsOverAsync(SchemaType type, List<Document> documents, Document document, ScheduleRow row, CancellationToken cancellationToken)
    {
        if (row.Action == ScheduleRow.Unpublish)
        {
            return !await StayedPublishedAsync(document, row, cancellationToken);
        }

        if (document.Status == EntryStatus.Published)
        {
            return true;
        }

        // A version that was published says so for good, whatever its time. A later one was published after the refusal. The
        // refused one may have been published before its schedule was made too, which only an entry untouched since proves.
        var versions = await store.VersionStatusesFromAsync(document.DocumentId, document.Locale, row.Version, cancellationToken);
        if (!versions.Remove(row.Version, out var refusedStatus) || versions.ContainsValue(EntryStatus.Published))
        {
            return true;
        }

        if ((versions.Count > 0 || document.UpdatedAt > row.CreatedAt)
            && (refusedStatus == EntryStatus.Published || (refusedStatus == EntryStatus.Modified && document.PublishedVersion is null)))
        {
            return true;
        }

        // The publish of another locale copies the shared fields, and with them the whole of a draft that differs in no other.
        // No version of this locale says so.
        if (refusedStatus != EntryStatus.Modified || document.PublishedVersion is not { } published)
        {
            return false;
        }

        foreach (var other in documents.Where(other => other.Id != document.Id && other.FirstPublishedAt is not null && other.UpdatedAt > row.CreatedAt))
        {
            if (!await StayedPublishedAsync(other, row, cancellationToken))
            {
                return await DiffersInSharedFieldsAloneAsync(type, document, row.Version, published, cancellationToken);
            }
        }

        return false;
    }

    // Whether the locale is published as it was when the schedule was refused. A publish has the time its request began, by the
    // clock of its host, hence the margin. An import keeps the times of its package, but not on the version it publishes.
    private async Task<bool> StayedPublishedAsync(Document document, ScheduleRow row, CancellationToken cancellationToken)
    {
        var refused = row.CompletedAt!.Value.AddMinutes(-1);
        return document.PublishedVersion is { } published
            && document.PublishedAt < refused
            && !await store.VersionSavedSinceAsync(document.DocumentId, document.Locale, published, refused, cancellationToken);
    }

    private async Task<bool> DiffersInSharedFieldsAloneAsync(SchemaType type, Document document, int refusedVersion, int publishedVersion, CancellationToken cancellationToken)
    {
        if (await FieldsAsync(refusedVersion) is not { } refused || await FieldsAsync(publishedVersion) is not { } published)
        {
            return true;
        }

        return type.Fields.Where(field => field.Localizable).All(field => JsonNode.DeepEquals(refused[field.Name], published[field.Name]));

        async Task<JsonObject?> FieldsAsync(int number) =>
            await store.VersionAsync(document.DocumentId, document.Locale, number, cancellationToken) is { } stored
                ? VersionSnapshot.Parse(schema, type, stored.Snapshot, richTextOptions.Links)
                : null;
    }

    private async Task<ScheduleOutcome> EndAsync(ScheduleRow row, Guid jobId, string status, string reason, CancellationToken cancellationToken)
    {
        if (!await schedules.CloseAsync(row.Id, jobId, status, time.GetUtcNow(), reason, cancellationToken))
        {
            return ScheduleOutcome.Superseded;
        }

        await schedules.SetMirrorAsync(row.DocumentId, row.Locale, row.Action, null, cancellationToken);
        return ScheduleOutcome.Skipped;
    }

    private static string? SharedHashOf(SchemaType type, ContentDocument draft)
    {
        if (!type.Localized)
        {
            return null;
        }

        JsonObject shared = [];
        foreach (var field in type.Fields.Where(field => !field.Localizable))
        {
            shared[field.Name] = EntryJson.ToNode(draft.GetValueOrDefault(field.Name));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shared.ToJsonString())));
    }

    private static string ActionName(ScheduleAction action) => action == ScheduleAction.Publish ? ScheduleRow.Publish : ScheduleRow.Unpublish;

    // The claims are what scopes and row rules read of a principal when the job checks it again. An admin user's roles are
    // read from cms_user_role as they are then, so a roles claim in them counts only for a principal that is not a stored user.
    // An API key's are kept but not read: the key is read again instead.
    private static string? ClaimsOf(OperationContext operation) =>
        operation.Principal.IsSystem ? null : JsonSerializer.Serialize(operation.Principal.Claims);

    private static JobActor? ActorOf(OperationContext operation) =>
        operation.AuditPrincipal is { IsSystem: false } actor ? new JobActor(actor.Kind, actor.Id, actor.Name) : null;

    // A hook that timed out may not the next time, so the job runs again for it.
    private static bool IsRefusal(Exception exception) =>
        exception is ContentAccessDeniedException or EntryNotFoundException or ValidationException or PublishGateClosedException
        || exception is HookRejectedException { Code: not ContentErrorCodes.HookTimedOut };

    // Codes and paths, never a message: a rule's message can quote a value of the entry.
    private static string ErrorText(Exception exception) => exception switch
    {
        ValidationException validation => string.Join("; ", validation.Errors.Select(error => $"{error.Code} {error.Path}".Trim())),
        HookRejectedException rejected => $"HookRejectedException {rejected.Code}",
        PublishGateClosedException closed => $"{ContentErrorCodes.PublishGateClosed} {closed.GateCode}",
        ContentAccessDeniedException or EntryNotFoundException => exception.Message,
        _ => exception.GetType().Name,
    };

    // What the activity log and the editors of the entry are told, codes alone: the schedule ran as the system, so the path of
    // an error can name a field that they may not read.
    private List<string> RefusalCodes(Exception exception)
    {
        IEnumerable<string> codes = exception switch
        {
            ValidationException invalid => invalid.Errors.Select(error => error.Code).Distinct(StringComparer.Ordinal),
            PublishGateClosedException closed => [ContentErrorCodes.PublishGateClosed, closed.GateCode],
            HookRejectedException rejected => [rejected.Code],
            ContentAccessDeniedException => [ApiErrorCodes.Forbidden],
            EntryNotFoundException => [ContentErrorCodes.EntryGone],
            _ => [],
        };

        return [.. codes
            .Select(code => ActivityCode.Of(code, validation.SourceOf(code)?.FullName ?? ActivityCode.SourceOf(exception) ?? "a plugin", logger))
            .Distinct(StringComparer.Ordinal)];
    }
}

internal enum ScheduleOutcome
{
    Executed,
    Skipped,
    Failed,
    Superseded,
}
