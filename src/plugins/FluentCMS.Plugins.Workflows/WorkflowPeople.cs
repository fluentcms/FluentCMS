using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Sites;

namespace FluentCMS.Plugins.Workflows;

// An entry at a stage of its workflow.
internal sealed record StagedEntry(WorkflowSubject Subject, Workflow Workflow, Stage Stage);

// Who an entry is and may be assigned to, and who is told of a move. An assignee holds a transition out of the stage, asked
// as the transition itself is, and the content permission it needs in a locale the entry is reached in. This is asked again
// on every read, so a user who was deactivated or lost a role is an assignee no longer, whatever the rows say.
internal sealed class WorkflowPeople(IUserDirectory users, WorkflowStore store, EntryLocales locales, WorkflowReader reader)
{
    public const int MaxAssignees = 20;

    // Of a move to a stage where nobody is assigned.
    public const int MaxWaiting = 50;

    // Of an answer to who may be assigned an entry.
    public const int MaxAssignable = 50;

    // How many of them are asked about the entry itself, which takes a read of it as each.
    public const int MaxAsked = 200;

    // How many holders of a transition are looked at to find those who may read the type too.
    private const int WaitingCandidates = 500;

    // The search of a name is over all of them, so this is more than the reviewers of any instance.
    private const int AssignableCandidates = 5000;

    // The ids given, once each, when every one may be assigned the entry.
    public async Task<IReadOnlyList<Guid>> RequireAssignableAsync(IReadOnlyList<Guid>? asked, StagedEntry entry, SiteId site, CancellationToken cancellationToken)
    {
        List<Guid> ids = [.. (asked ?? []).Distinct()];
        if (ids.Count == 0)
        {
            return ids;
        }

        if (ids.Count > MaxAssignees)
        {
            throw Invalid("assignees", $"An entry is assigned to at most {MaxAssignees} users.");
        }

        var able = (await AbleAsync(entry, site, new Lookup(users, ids, ids.Count), cancellationToken)).ToDictionary(user => user.Id);
        List<ValidationError> errors = [];
        for (var at = 0; at < ids.Count; at++)
        {
            if (!able.TryGetValue(ids[at], out var user) || !await IsReachedAsync(user, entry, site, cancellationToken))
            {
                errors.Add(Error($"assignees[{at}]", $"{ids[at]} is no active admin user who may take this entry out of the stage '{entry.Stage.Name}'."));
            }
        }

        return errors.Count == 0 ? ids : throw new ValidationException(errors);
    }

    // Those RequireAssignableAsync takes, by name.
    public async Task<WorkflowAssignable> AssignableAsync(StagedEntry entry, SiteId site, string? search, CancellationToken cancellationToken)
    {
        var part = search?.Trim() ?? "";
        var holders = new Lookup(users, among: null, AssignableCandidates);
        List<DirectoryUser> able = [.. (await AbleAsync(entry, site, holders, cancellationToken))
            .Where(user => user.DisplayName.Contains(part, StringComparison.OrdinalIgnoreCase))
            .OrderBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(user => user.Id)];
        List<WorkflowUser> found = [];
        var asked = 0;
        for (; asked < able.Count && asked < MaxAsked && found.Count < MaxAssignable; asked++)
        {
            if (await IsReachedAsync(able[asked], entry, site, cancellationToken))
            {
                found.Add(new WorkflowUser(able[asked].Id, able[asked].DisplayName));
            }
        }

        return new WorkflowAssignable(found, asked < able.Count || holders.IsCut);
    }

    // The assignees of many entries, whose rows are of the stage given. The directory is asked once for each permission.
    public async Task<IReadOnlyDictionary<(Guid Id, string Locale), IReadOnlyList<WorkflowAssignee>>> AssigneesAsync(IReadOnlyList<StagedEntry> entries, SiteId site, CancellationToken cancellationToken)
    {
        Dictionary<(Guid, string), IReadOnlyList<WorkflowAssignee>> found = [];
        if (entries.Count == 0)
        {
            return found;
        }

        var rows = (await store.AssigneesAsync([.. entries.Select(entry => entry.Subject.Id).Distinct()], cancellationToken)).ToLookup(row => (row.DocumentId, row.Locale));
        List<Guid> ids = [.. rows.SelectMany(group => group).Select(row => row.UserId).Distinct()];
        var lookup = new Lookup(users, ids, Math.Max(ids.Count, 1));
        foreach (var entry in entries)
        {
            var key = (entry.Subject.Id, entry.Subject.Locale);
            var assigned = rows[key].ToList();
            if (assigned.Count == 0)
            {
                continue;
            }

            var able = (await AbleAsync(entry, site, lookup, cancellationToken)).ToDictionary(user => user.Id);
            List<WorkflowAssignee> effective = [.. assigned.Where(row => able.ContainsKey(row.UserId)).Select(row => new WorkflowAssignee(row.UserId, able[row.UserId].DisplayName, row.AssignedAt))];
            if (effective.Count > 0)
            {
                found[key] = effective;
            }
        }

        return found;
    }

    public async Task<IReadOnlyList<WorkflowAssignee>> AssigneesAsync(StagedEntry entry, SiteId site, CancellationToken cancellationToken) =>
        (await AssigneesAsync([entry], site, cancellationToken)).GetValueOrDefault((entry.Subject.Id, entry.Subject.Locale)) ?? [];

    // Whom a transition is told to, each once and never whoever takes it: those the entry is assigned to now, whoever
    // submitted it, those it was assigned to, and with no assignee the ones it now waits for.
    public async Task<IReadOnlyList<WorkflowNotice>> OfMoveAsync(OperationContext operation, WorkflowSubject subject, Workflow workflow, Stage from, bool isAtStoredStage, Transition taken, IReadOnlyList<Guid> assignees, CancellationToken cancellationToken)
    {
        Dictionary<Guid, NotificationKind> told = [];
        foreach (var id in assignees)
        {
            told.TryAdd(id, NotificationKind.Assigned);
        }

        var submitter = from == workflow.First ? null : await SubmitterAsync(subject, workflow, cancellationToken);
        var actor = await PersonAsync(operation.AuditPrincipal.Kind, operation.AuditPrincipal.Id, cancellationToken);
        if (submitter is { } author)
        {
            told.TryAdd(author, IsBack(workflow, taken) ? NotificationKind.Rejected : NotificationKind.Moved);
        }

        if (isAtStoredStage)
        {
            foreach (var assignee in await AssigneesAsync(new StagedEntry(subject, workflow, from), operation.Site, cancellationToken))
            {
                told.TryAdd(assignee.Id, NotificationKind.Moved);
            }
        }

        told.Remove(actor);
        // Drops a submitter that is no admin user, or was deactivated.
        var active = (await users.FindAsync(told.Keys, cancellationToken)).Select(user => user.Id).ToHashSet();
        List<WorkflowNotice> notices = [.. told.Where(one => active.Contains(one.Key)).Select(one => new WorkflowNotice(one.Key, one.Value))];
        if (assignees.Count == 0)
        {
            notices.AddRange(await WaitingAsync(new StagedEntry(subject, workflow, taken.To), operation.Site, [actor, .. told.Keys], cancellationToken));
        }

        return notices;
    }

    // Whom the move of an agent's draft into its stage is told to: those it now waits for, less the user of the agent.
    public async Task<IReadOnlyList<WorkflowNotice>> OfAgentDraftAsync(Principal by, StagedEntry entry, SiteId site, CancellationToken cancellationToken) =>
        await WaitingAsync(entry, site, [await PersonAsync(by.Kind, by.Id, cancellationToken)], cancellationToken);

    public async Task<IReadOnlyList<WorkflowNotice>> OfAssignmentAsync(Principal by, IEnumerable<Guid> added, CancellationToken cancellationToken)
    {
        var actor = await PersonAsync(by.Kind, by.Id, cancellationToken);
        return [.. added.Where(id => id != actor).Select(id => new WorkflowNotice(id, NotificationKind.Assigned))];
    }

    // An entry that nobody is assigned to waits for whoever may take it further.
    private async Task<IReadOnlyList<WorkflowNotice>> WaitingAsync(StagedEntry entry, SiteId site, HashSet<Guid> except, CancellationToken cancellationToken) =>
        [.. (await AbleAsync(entry, site, new Lookup(users, among: null, WaitingCandidates), cancellationToken))
            .Where(user => !except.Contains(user.Id)).Take(MaxWaiting).Select(user => new WorkflowNotice(user.Id, NotificationKind.Waiting))];

    // The users the lookup is about who may take the entry out of its stage.
    private async Task<IReadOnlyList<DirectoryUser>> AbleAsync(StagedEntry entry, SiteId site, Lookup lookup, CancellationToken cancellationToken)
    {
        // No site for a global type and no locale, as a transition is checked.
        List<DirectoryUser> able = [];
        foreach (var transition in entry.Workflow.Transitions.Where(transition => transition.From == entry.Stage))
        {
            able = [.. able.Union(await lookup.HoldersAsync(entry.Workflow.PermissionOf(transition), entry.Subject.Site, locale: null, cancellationToken))];
        }

        if (able.Count == 0)
        {
            return [];
        }

        // Asked about everyone, it narrows this to the holders found.
        var second = lookup.IsOfEveryone ? new Lookup(users, [.. able.Select(user => user.Id)], able.Count) : lookup;
        HashSet<Guid> reached = [];
        foreach (var locale in await locales.OfAsync(entry.Subject.Type, entry.Subject.Locale, site, cancellationToken))
        {
            HashSet<Guid> here = [.. able.Select(user => user.Id)];
            foreach (var operation in LeavesFirst(entry) ? (string[])["read", "update"] : ["read"])
            {
                here.IntersectWith((await second.HoldersAsync($"content.{entry.Subject.Type}.{operation}", site, locale, cancellationToken)).Select(user => user.Id));
            }

            reached.UnionWith(here);
            if (able.TrueForAll(user => reached.Contains(user.Id)))
            {
                break;
            }
        }

        return able.FindAll(user => reached.Contains(user.Id));
    }

    // The directory counts a grant with a row rule, and which entries that lets through only a read as the user tells.
    private async Task<bool> IsReachedAsync(DirectoryUser user, StagedEntry entry, SiteId site, CancellationToken cancellationToken) =>
        await reader.AsUserAsync(user, entry.Subject, site, LeavesFirst(entry), cancellationToken) is not null;

    // What a transition out of the first stage needs of the content permissions is the update too.
    private static bool LeavesFirst(StagedEntry entry) => entry.Stage == entry.Workflow.First;

    // Who took the entry out of the first stage for the review it is in, or null when it is in none.
    private async Task<Guid?> SubmitterAsync(WorkflowSubject subject, Workflow workflow, CancellationToken cancellationToken)
    {
        foreach (var move in (await store.HistoryAsync(subject.Id, subject.Locale, WorkflowService.HistoryLimit, cancellationToken)).TakeWhile(move => move.Workflow == workflow.Name && !workflow.First.IsNamed(move.ToStage)))
        {
            if (workflow.First.IsNamed(move.FromStage) && move.Transition is not null)
            {
                return await PersonAsync(move.ActorKind, move.ActorId, cancellationToken);
            }
        }

        return null;
    }

    // An API key counts as the person that made it.
    private async Task<Guid> PersonAsync(PrincipalKind kind, Guid id, CancellationToken cancellationToken) =>
        kind == PrincipalKind.ApiKey && (await users.KeyMakersAsync([id], cancellationToken)).TryGetValue(id, out var maker) ? maker : id;

    private static bool IsBack(Workflow workflow, Transition taken)
    {
        var stages = workflow.Stages.ToList();
        return stages.IndexOf(taken.To) < stages.IndexOf(taken.From);
    }

    public static ValidationException Invalid(string path, string message) => new([Error(path, message)]);

    private static ValidationError Error(string path, string message) => new(path, WorkflowErrorCodes.InvalidAssignee, message);

    // What the directory answered, by permission.
    private sealed class Lookup(IUserDirectory users, IReadOnlyCollection<Guid>? among, int limit)
    {
        public bool IsOfEveryone => among is null;

        // Whether a permission has as many holders as were asked for, so that there may be more.
        public bool IsCut => _found.Values.Any(holders => holders.Count >= limit);

        private readonly Dictionary<(string Permission, SiteId? Site, string? Locale), IReadOnlyList<DirectoryUser>> _found = [];

        public async Task<IReadOnlyList<DirectoryUser>> HoldersAsync(string permission, SiteId? site, string? locale, CancellationToken cancellationToken)
        {
            if (!_found.TryGetValue((permission, site, locale), out var holders))
            {
                _found[(permission, site, locale)] = holders = await users.HoldersAsync(permission, site, locale, limit, among, cancellationToken);
            }

            return holders;
        }
    }
}
