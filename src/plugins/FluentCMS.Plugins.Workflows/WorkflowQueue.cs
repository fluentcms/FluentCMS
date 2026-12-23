using System.Linq.Expressions;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Localization;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Plugins.Workflows;

// The entries that wait for a transition the caller may take, those longest at their stage first. The states are read in
// that order from after the last one the page before looked at, and each is then held against the draft as the caller reads
// it: one the caller may not read, or whose draft moved on from its stage, is left out before anything counts. A request
// looks at MaxExamined states at most, so a page may be short, and only one without a cursor is the last.
internal sealed class WorkflowQueue(
    PluginDbContext<WorkflowsPlugin> database,
    WorkflowAttachments attachments,
    WorkflowPeople people,
    WorkflowLabels labels,
    FourEyesRule fourEyes,
    EntryUpdateRule updates,
    SchemaModel schema,
    ILocaleResolver locales,
    EntryLocales names,
    IPermissionChecker permissions)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxExamined = 500;

    public const string Me = "me";
    public const string Nobody = "none";

    public async Task<WorkflowQueuePage> ReadAsync(OperationContext operation, WorkflowQueueQuery query, CancellationToken cancellationToken)
    {
        var size = WorkflowPaging.SizeOf(query.PageSize, DefaultPageSize, MaxPageSize);
        var after = WorkflowPaging.Read(query.Cursor);
        var locale = await LocaleAsync(operation, query.Locale, cancellationToken);
        var (assignee, nobody) = AssigneeOf(query.Assignee, operation);
        if (!await permissions.CanManageAsync(cancellationToken))
        {
            return new WorkflowQueuePage([], null);
        }

        var lines = await LinesAsync(operation, query, cancellationToken);
        if (lines.Count == 0)
        {
            return new WorkflowQueuePage([], null);
        }

        var matching = database.Set<WorkflowState>().AsNoTracking().Where(Any(lines, operation.Site));
        if (locale is not null)
        {
            // The entry of a type that is not localized is read in the locale asked for.
            matching = matching.Where(state => state.Locale == locale || state.Locale == "");
        }

        if (assignee is { } user)
        {
            matching = matching.Where(state => database.Set<WorkflowAssignment>().Any(row => row.DocumentId == state.DocumentId && row.Locale == state.Locale && row.UserId == user));
        }

        var reading = new Reading(operation, lines.ToDictionary(line => line.Type, StringComparer.Ordinal), locale, assignee, nobody);
        List<WorkflowQueueItem> items = [];
        var examined = 0;
        while (true)
        {
            var take = Math.Min(labels.BatchSize, MaxExamined - examined);
            var states = await Page(matching, after).Take(take).ToListAsync(cancellationToken);
            examined += states.Count;
            var waiting = await WaitingAsync(reading, states, cancellationToken);
            foreach (var state in states)
            {
                after = (state.EnteredAt, state.DocumentId, state.Locale);
                if (waiting.TryGetValue((state.DocumentId, state.Locale), out var candidate) && await TakenInAsync(reading, candidate, cancellationToken) is { } readLocale)
                {
                    items.Add(candidate.Item with { ReadLocale = readLocale });
                    if (items.Count == size)
                    {
                        return new WorkflowQueuePage(items, states.Count < take && ReferenceEquals(state, states[^1]) ? null : WorkflowPaging.Write(after.Value));
                    }
                }
            }

            if (states.Count < take || examined >= MaxExamined)
            {
                return new WorkflowQueuePage(items, states.Count < take ? null : WorkflowPaging.Write(after!.Value));
            }
        }
    }

    // The types whose entries may wait for the caller, with the transitions the caller holds.
    private async Task<List<Line>> LinesAsync(OperationContext operation, WorkflowQueueQuery query, CancellationToken cancellationToken)
    {
        Dictionary<(string, SiteId?), IReadOnlyList<Transition>> held = [];
        List<Line> lines = [];
        foreach (var type in schema.ContentTypes.Where(type => query.Type is null || type.Name == query.Type))
        {
            if ((await attachments.FindAsync(type.Name, operation.Site, cancellationToken)).Workflow is not { } workflow)
            {
                continue;
            }

            var site = attachments.SiteOf(type.Name, operation.Site);
            if (!held.TryGetValue((workflow.Name, site), out var transitions))
            {
                List<Transition> allowed = [];
                foreach (var transition in workflow.Transitions.Where(transition => transition.AllowAgents || operation.Origin != Origin.Mcp))
                {
                    if (await permissions.AllowsAsync(workflow.PermissionOf(transition), site, cancellationToken))
                    {
                        allowed.Add(transition);
                    }
                }

                held[(workflow.Name, site)] = transitions = allowed;
            }

            List<Stage> stages = [.. transitions.Select(transition => transition.From).Distinct().Where(stage => query.Stage is null || stage.Name == query.Stage)];
            if (stages.Count > 0)
            {
                lines.Add(new Line(type.Name, site, workflow, stages, transitions));
            }
        }

        return lines;
    }

    // Those of the states whose draft the caller may read, at a stage the caller may move it from, and with the assignee
    // asked for.
    private async Task<Dictionary<(Guid, string), Candidate>> WaitingAsync(Reading reading, List<WorkflowState> states, CancellationToken cancellationToken)
    {
        var site = reading.Operation.Site;
        List<(WorkflowState State, StagedEntry Entry, Position Position, ReadableDraft Draft)> found = [];
        foreach (var group in states.GroupBy(state => (state.Type, state.Locale)))
        {
            var line = reading.Lines[group.Key.Type];
            var drafts = await labels.ReadAsync(group.Key.Type, await NamesAsync(reading, group.Key.Type, group.Key.Locale, update: false, cancellationToken), [.. group.Select(state => state.DocumentId)], cancellationToken);
            foreach (var state in group)
            {
                if (drafts.TryGetValue(state.DocumentId, out var draft) && line.Workflow.PositionOf(state, draft.Version) is var position && line.Stages.Contains(position.Stage))
                {
                    found.Add((state, new StagedEntry(new WorkflowSubject(state.Type, state.DocumentId, state.Locale, line.Site), line.Workflow, position.Stage), position, draft));
                }
            }
        }

        var assigned = await people.AssigneesAsync([.. found.Where(one => one.Entry.Workflow.IsAt(one.State, one.Position)).Select(one => one.Entry)], site, cancellationToken);
        Dictionary<(Guid, string), Candidate> waiting = [];
        foreach (var (state, entry, position, draft) in found)
        {
            var key = (state.DocumentId, state.Locale);
            var assignees = assigned.GetValueOrDefault(key) ?? [];
            if (reading.Nobody ? assignees.Count > 0 : reading.Assignee is { } user && !assignees.Any(assignee => assignee.Id == user))
            {
                continue;
            }

            var item = new WorkflowQueueItem(
                state.Type,
                state.DocumentId,
                state.Locale,
                draft.Locale,
                draft.Version,
                draft.Label,
                entry.Workflow.Name,
                new WorkflowStageInfo(entry.Stage.Name, entry.Stage.DisplayName, entry.Stage.RequiredForPublish),
                state.EnteredAt,
                position.Stale || state.Version == WorkflowState.NeverMoved ? null : new WorkflowActor(state.EnteredByKind, state.EnteredById, state.EnteredByName),
                assignees);
            waiting[key] = new Candidate(entry, item);
        }

        return waiting;
    }

    // The rest of what a transition asks for, which takes a read of each entry: the locale in which the caller may take one,
    // or null when there is none.
    private async Task<string?> TakenInAsync(Reading reading, Candidate candidate, CancellationToken cancellationToken)
    {
        var (entry, item) = candidate;
        var readIn = item.ReadLocale;
        var leavesFirst = entry.Stage == entry.Workflow.First;
        var needsAnother = !reading.Lines[item.Type].Transitions.Any(transition => transition.From == entry.Stage && !transition.FourEyes);
        foreach (var locale in (await NamesAsync(reading, item.Type, item.Locale, leavesFirst, cancellationToken)).SkipWhile(name => name != readIn))
        {
            var read = new WorkflowEntry(entry.Subject, item.Version, locale);
            try
            {
                if ((locale == readIn || await labels.ReadAsync(entry.Subject, locale, cancellationToken) is not null)
                    && (!leavesFirst || await updates.AllowsAsync(read, cancellationToken))
                    && (!needsAnother || !await fourEyes.RefusesAsync(reading.Operation.AuditPrincipal, read, entry.Workflow, entry.Stage, cancellationToken)))
                {
                    return locale;
                }
            }
            catch (EntryNotFoundException)
            {
                // Trashed or purged since the page read its draft.
                return null;
            }
        }

        return null;
    }

    // The locales to look for an entry in: the one the queue is narrowed to, or all in which the caller may reach it.
    private async ValueTask<IReadOnlyList<string>> NamesAsync(Reading reading, string type, string locale, bool update, CancellationToken cancellationToken)
    {
        var named = await names.OfCallerAsync(type, locale, reading.Operation.Site, update, cancellationToken);
        return named.Count > 0 && reading.Locale is { } only ? [only] : named;
    }

    private async Task<string?> LocaleAsync(OperationContext operation, string? asked, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(asked))
        {
            return null;
        }

        var locale = await locales.ResolveAsync(new LocaleRequest(operation.Site) { Parameter = asked }, cancellationToken);
        return locale == ILocaleResolver.All ? null : locale;
    }

    private static (Guid? User, bool Nobody) AssigneeOf(string? asked, OperationContext operation) => asked switch
    {
        null or "" => (null, false),
        Me => (operation.Principal.Id, false),
        Nobody => (null, true),
        _ => Guid.TryParse(asked, out var id)
            ? (id, false)
            : throw new ValidationException([new ValidationError("assignee", WorkflowErrorCodes.InvalidRequest, $"An assignee is '{Me}', '{Nobody}' or the id of a user.")]),
    };

    private static IQueryable<WorkflowState> Page(IQueryable<WorkflowState> states, (DateTimeOffset At, Guid Id, string Locale)? after)
    {
        if (after is var (at, id, locale))
        {
#pragma warning disable CA1309 // The database compares, by the order it sorts in.
            states = states.Where(state => state.EnteredAt > at
                || (state.EnteredAt == at && (state.DocumentId.CompareTo(id) > 0 || (state.DocumentId == id && string.Compare(state.Locale, locale) > 0))));
#pragma warning restore CA1309
        }

        return states.OrderBy(state => state.EnteredAt).ThenBy(state => state.DocumentId).ThenBy(state => state.Locale);
    }

    // The states a line is about, by the stage that is stored. A state at a stage the workflow no longer has is at the first.
    private static Expression<Func<WorkflowState, bool>> Any(List<Line> lines, SiteId current)
    {
        var row = Expression.Parameter(typeof(WorkflowState), "state");
        List<Expression> conditions = [];
        foreach (var group in lines.GroupBy(line => (line.Workflow, line.Site)))
        {
            var workflow = group.Key.Workflow.Name;
            Guid? site = group.Key.Site is null ? null : current.Value;
            List<string> types = [.. group.Select(line => line.Type)];
            var stages = Names(group.First().Stages);
            var known = Names(group.Key.Workflow.Stages);
            var first = group.First().Stages.Contains(group.Key.Workflow.First);
            Expression<Func<WorkflowState, bool>> condition = state => state.SiteId == site && types.Contains(state.Type) && state.Workflow == workflow
                && (stages.Contains(state.Stage) || (first && !known.Contains(state.Stage)));
            conditions.Add(new Parameter(condition.Parameters[0], row).Visit(condition.Body));
        }

        return Expression.Lambda<Func<WorkflowState, bool>>(conditions.Aggregate(Expression.OrElse), row);

        static List<string> Names(IEnumerable<Stage> stages) => [.. stages.SelectMany(stage => stage.FormerNames.Prepend(stage.Name))];
    }

    private sealed class Parameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    // Transitions are those of the workflow the caller holds, and Stages where they start.
    private sealed record Line(string Type, SiteId? Site, Workflow Workflow, IReadOnlyList<Stage> Stages, IReadOnlyList<Transition> Transitions);

    // The item names the first locale in which the caller may read the entry.
    private sealed record Candidate(StagedEntry Entry, WorkflowQueueItem Item);

    private sealed record Reading(OperationContext Operation, IReadOnlyDictionary<string, Line> Lines, string? Locale, Guid? Assignee, bool Nobody);
}
