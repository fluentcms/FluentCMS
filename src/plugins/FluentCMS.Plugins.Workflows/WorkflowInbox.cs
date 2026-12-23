using FluentCMS.Authorization;
using FluentCMS.Content;

namespace FluentCMS.Plugins.Workflows;

// The transition, its stages and the actor are of the move it tells of. An assignment without a move has none. ReadLocale is
// the locale to open the entry with, which is Locale but for a type that is not localized.
internal sealed record WorkflowNotificationItem(
    Guid Id,
    NotificationKind Kind,
    string Type,
    Guid EntryId,
    string Locale,
    string ReadLocale,
    string Label,
    string? Transition,
    string? From,
    string? To,
    WorkflowActor? Actor,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

internal sealed record WorkflowNotificationPage(IReadOnlyList<WorkflowNotificationItem> Items, string? NextCursor);

internal sealed record WorkflowReadRequest(IReadOnlyList<Guid>? Ids, bool All = false);

internal sealed record WorkflowPreferences(bool? Email);

// What belongs to the admin user who asks: the notifications of the site, and the preferences. Every read and write is of the
// id of the caller, so nothing here names another user.
internal sealed class WorkflowInbox(WorkflowStore store, WorkflowLabels labels, EntryLocales locales, IPermissionChecker permissions, IOperationContextAccessor operations)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxExamined = 500;
    public const int MaxIds = 500;

    // The newest first, without those of an entry the user can no longer read. Like the queue, a page may be short, and only
    // one without a cursor is the last.
    public async Task<WorkflowNotificationPage> ListAsync(int? pageSize, string? cursor, CancellationToken cancellationToken)
    {
        var size = WorkflowPaging.SizeOf(pageSize, DefaultPageSize, MaxPageSize);
        (DateTimeOffset At, Guid Id)? before = WorkflowPaging.Read(cursor) is var (at, id, _) ? (at, id) : null;
        var operation = await RequireUserAsync(cancellationToken);
        List<WorkflowNotificationItem> items = [];
        var examined = 0;
        while (true)
        {
            var take = Math.Min(labels.BatchSize, MaxExamined - examined);
            var rows = await store.NotificationsAsync(operation.Principal.Id, operation.Site.Value, before, take, cancellationToken);
            examined += rows.Count;
            var moves = (await store.MovesAsync([.. rows.Select(row => row.TransitionId).OfType<Guid>().Distinct()], cancellationToken)).ToDictionary(move => move.Id);
            Dictionary<(string, string), IReadOnlyDictionary<Guid, ReadableDraft>> drafts = [];
            foreach (var group in rows.GroupBy(row => (row.Type, row.Locale)))
            {
                var named = await locales.OfCallerAsync(group.Key.Type, group.Key.Locale, operation.Site, update: false, cancellationToken);
                drafts[group.Key] = await labels.ReadAsync(group.Key.Type, named, [.. group.Select(row => row.DocumentId)], cancellationToken);
            }

            foreach (var row in rows)
            {
                before = (row.CreatedAt, row.Id);
                if (!drafts[(row.Type, row.Locale)].TryGetValue(row.DocumentId, out var draft))
                {
                    continue;
                }

                var move = row.TransitionId is { } moved ? moves.GetValueOrDefault(moved) : null;
                items.Add(new WorkflowNotificationItem(
                    row.Id,
                    row.Kind,
                    row.Type,
                    row.DocumentId,
                    row.Locale,
                    draft.Locale,
                    draft.Label,
                    move?.Transition,
                    move?.FromStage,
                    move?.ToStage,
                    move is null ? null : new WorkflowActor(move.ActorKind, move.ActorId, move.ActorName),
                    row.CreatedAt,
                    row.ReadAt));
                if (items.Count == size)
                {
                    return new WorkflowNotificationPage(items, rows.Count < take && ReferenceEquals(row, rows[^1]) ? null : Next());
                }
            }

            if (rows.Count < take || examined >= MaxExamined)
            {
                return new WorkflowNotificationPage(items, rows.Count < take ? null : Next());
            }
        }

        string Next() => WorkflowPaging.Write((before!.Value.At, before.Value.Id, ""));
    }

    // It does not say how many it marked, since the list leaves out those of an entry the user can no longer read.
    public async Task MarkReadAsync(WorkflowReadRequest request, CancellationToken cancellationToken)
    {
        var operation = await RequireUserAsync(cancellationToken);
        if (request.All == request.Ids is not null)
        {
            throw Invalid("ids", "Name the notifications in ids, or set all to true.");
        }

        if (request.Ids is { Count: > MaxIds })
        {
            throw Invalid("ids", $"At most {MaxIds} notifications are marked at once.");
        }

        await store.MarkReadAsync(operation.Principal.Id, operation.Site.Value, request.Ids, cancellationToken);
    }

    public async Task<WorkflowPreferences> PreferencesAsync(CancellationToken cancellationToken) =>
        new(await store.WantsEmailAsync((await RequireUserAsync(cancellationToken)).Principal.Id, cancellationToken));

    public async Task<WorkflowPreferences> SetPreferencesAsync(WorkflowPreferences preferences, CancellationToken cancellationToken)
    {
        var operation = await RequireUserAsync(cancellationToken);
        var email = preferences.Email ?? throw Invalid("email", "Say whether to send email, with true or false.");
        await store.SetWantsEmailAsync(operation.Principal.Id, email, cancellationToken);
        return new WorkflowPreferences(email);
    }

    private async Task<OperationContext> RequireUserAsync(CancellationToken cancellationToken)
    {
        var operation = operations.Current ?? throw new InvalidOperationException("Notifications are read inside an operation.");
        return operation.Principal.Kind == PrincipalKind.AdminUser && await permissions.CanManageAsync(cancellationToken)
            ? operation
            : throw new PluginException(WorkflowErrorCodes.ForUsers, "Notifications and preferences belong to an admin user, and are read and changed with that user's own sign-in.");
    }

    private static ValidationException Invalid(string path, string message) => new([new ValidationError(path, WorkflowErrorCodes.InvalidRequest, message)]);
}
