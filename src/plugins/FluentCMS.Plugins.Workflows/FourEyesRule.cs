using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Publishing;

namespace FluentCMS.Plugins.Workflows;

// Four eyes: whoever moved the draft into the stage it is at, or wrote what it holds, does not take it further. An API key
// counts as the person that made it, on either side. A move is any move of this version into the stage, so moving the entry
// back and having it sent on by another changes nothing, and an author is one of any version that holds the same content, so
// neither does a save without a change or a restore of the text by somebody else.
internal sealed class FourEyesRule(WorkflowStore store, IContentService content, IUserDirectory users)
{
    // A version that the caller wrote is compared with the current one, the newest first. The versions of a type are pruned to
    // its limit, and one of more than these ago can be back only through somebody else's restore.
    public const int ComparedVersions = 20;

    // The operation must be the caller's, since the versions are read as the caller. The system is no person and is trusted.
    public async Task<bool> RefusesAsync(Principal caller, WorkflowEntry entry, Workflow workflow, Stage stage, CancellationToken cancellationToken)
    {
        if (caller.IsSystem)
        {
            return false;
        }

        var moves = (await store.MovesAtAsync(entry.Subject.Id, entry.Subject.Locale, workflow.Name, entry.Version, cancellationToken)).FindAll(move => stage.IsNamed(move.ToStage));
        var versions = await content.GetVersionsAsync(entry.Subject.Type, entry.Subject.Id, new LocaleOptions { Locale = entry.Asked }, cancellationToken: cancellationToken);
        if (versions.FirstOrDefault(version => version.Number == entry.Version) is not { } current)
        {
            return true;
        }

        List<(PrincipalKind Kind, Guid Id)> people = [(caller.Kind, caller.Id), .. moves.Select(move => (move.ActorKind, move.ActorId)), .. versions.Select(version => (version.AuthorKind, version.AuthorId))];
        var makers = await users.KeyMakersAsync(people.Where(person => person.Kind == PrincipalKind.ApiKey).Select(person => person.Id), cancellationToken);
        bool IsCaller(PrincipalKind kind, Guid id) => kind is not (PrincipalKind.System or PrincipalKind.Anonymous) && PersonOf(id) == PersonOf(caller.Id);
        Guid PersonOf(Guid id) => makers.TryGetValue(id, out var maker) && maker != Guid.Empty ? maker : id;

        if (moves.Exists(move => IsCaller(move.ActorKind, move.ActorId)) || IsCaller(current.AuthorKind, current.AuthorId))
        {
            return true;
        }

        foreach (var own in versions.Where(version => version.Number != current.Number && IsCaller(version.AuthorKind, version.AuthorId)).OrderByDescending(version => version.Number).Take(ComparedVersions))
        {
            if (await IsSameAsync(entry, own, current, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    // Over the fields the caller may read, so a change in another field is not seen and refuses rather than lets through.
    private async Task<bool> IsSameAsync(WorkflowEntry entry, VersionInfo own, VersionInfo current, CancellationToken cancellationToken) =>
        (await content.DiffAsync(entry.Subject.Type, entry.Subject.Id, own.Number, current.Number, new LocaleOptions { Locale = entry.Asked }, cancellationToken)).Count == 0;
}
