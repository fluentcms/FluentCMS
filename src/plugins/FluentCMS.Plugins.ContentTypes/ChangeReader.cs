using System.Text.Json.Nodes;
using FluentCMS.Schema;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.ContentTypes;

internal enum ChangeUse
{
    Create,
    Update,
    Import,
}

// The types in force: those defined at run time as the database holds them, and those of the host's code.
internal sealed record Catalogue(RuntimeSchemaState State, IReadOnlyList<TypeNode> Runtime, IReadOnlyList<TypeNode> Host)
{
    public IEnumerable<TypeNode> Types => Runtime.Concat(Host);
}

// A change as core takes it, with what the plugin refuses. Taken are the names used before that the request takes on purpose,
// and Left those that a rename gives up, with the type that had each.
internal sealed record PreparedChange(JsonObject Json, IReadOnlyList<RuntimeSchemaProblem> Problems, IReadOnlyList<string> Taken, IReadOnlyList<(string Name, string TypeId)> Left);

// Holds what a client sent to the rules of the plugin: ids, names, limits, and what has a request of its own. The rules that
// protect stored entries are core's.
internal sealed class ChangeReader(IOptions<ContentTypesOptions> options, UsedNames names)
{
    // The last segments of the plugin's own routes and the admin's page of a new type. A type of the host's code may have such a
    // name, and is then read at /types/{name}/detail.
    internal static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "deletions", "export", "import", "new", "plan" };

    // current is the type an update is for.
    public async Task<PreparedChange> ReadAsync(ChangeUse use, Catalogue catalogue, IReadOnlyList<TypeNode> sent, TypeNode? current, IReadOnlyList<string>? reuse, CancellationToken cancellationToken)
    {
        if (use != ChangeUse.Import && sent.Count != 1)
        {
            throw new PluginException(ContentTypesErrorCodes.OneTypeExpected, $"The definitions hold {sent.Count} types; a create or a change takes one, and an import takes many.");
        }

        List<RuntimeSchemaProblem> problems = [];
        List<string> taken = [];
        List<(string Name, string TypeId)> left = [];
        List<(TypeNode Type, TypeNode? Before)> pairs = [];
        HashSet<TypeNode> matched = new(ReferenceEqualityComparer.Instance);
        foreach (var type in sent)
        {
            var before = use == ChangeUse.Update ? current : Match(catalogue, type, matched);
            if (before is not null)
            {
                matched.Add(before);
            }

            pairs.Add((type, before));
            if (before is { Purging: false } && UsedNames.Covers(before.Kind) && (before.Name != type.Name || !UsedNames.Covers(type.Kind)))
            {
                left.Add((before.Name, before.Id!));
            }
        }

        foreach (var (type, before) in pairs)
        {
            type.Json.Remove("purging");
            if (before is { Purging: true })
            {
                problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.BeingDeleted, $"The type '{before.Name}' is being deleted for good and cannot be changed.") { Type = before.Name });
                continue;
            }

            CheckIds(use, type, before, problems);
            // Core refuses the name of a retired type, but for a create that says retired itself.
            if (use == ChangeUse.Create && before is not null && (!before.Retired || type.SaysRetired))
            {
                problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.NameTaken, $"There is a {(before.Retired ? "retired " : "")}{KindName(before.Kind)} '{type.Name}' already.") { Type = type.Name });
            }

            CheckRetired(use, type, before, problems);
            await CheckNameAsync(type, before, left, reuse, problems, taken, cancellationToken);
            CheckFields(type, before, problems);
        }

        var added = pairs.Count(pair => pair.Before is null);
        var types = catalogue.Runtime.Count + added;
        if (added > 0 && types > options.Value.MaxTypes)
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.TooManyTypes, $"There would be {types} types, and the limit of this host is {options.Value.MaxTypes}, the retired ones included."));
        }

        return new PreparedChange(Definitions.Of(sent), problems, taken, left);
    }

    public static bool IsLimit(RuntimeSchemaProblem problem) => problem.Code
        is ContentTypesErrorCodes.TooManyTypes or ContentTypesErrorCodes.TooManyFields or ContentTypesErrorCodes.TooManyIndexedFields or ContentTypesErrorCodes.PatternTooLong;

    public static string KindName(SchemaTypeKind kind) => kind.ToString().ToLowerInvariant();

    // As core matches a type of a change: by its id, else by its name.
    private static TypeNode? Match(Catalogue catalogue, TypeNode type, HashSet<TypeNode> matched) =>
        catalogue.Runtime.FirstOrDefault(other => type.Id is not null && other.Id == type.Id && !matched.Contains(other))
        ?? catalogue.Runtime.FirstOrDefault(other => other.Name == type.Name && Definitions.SameSpace(other.Kind, type.Kind) && !matched.Contains(other));

    private static List<(FieldNode Field, FieldNode? Before)> MatchFields(TypeNode type, TypeNode? before)
    {
        var fields = before?.Fields.ToList() ?? [];
        HashSet<FieldNode> taken = new(ReferenceEqualityComparer.Instance);
        var sent = type.Fields.ToList();
        var byId = sent.Select(field => fields.FirstOrDefault(other => field.Id is not null && other.Id == field.Id && taken.Add(other))).ToList();
        List<(FieldNode, FieldNode?)> pairs = [];
        foreach (var (field, index) in sent.Select((field, index) => (field, index)))
        {
            var was = byId[index]
                ?? fields.FirstOrDefault(other => string.Equals(other.Name, field.Name, StringComparison.OrdinalIgnoreCase) && !taken.Contains(other))
                ?? fields.FirstOrDefault(other => field.FormerNames.Contains(other.Name, StringComparer.OrdinalIgnoreCase) && !taken.Contains(other));
            if (was is not null)
            {
                taken.Add(was);
            }

            pairs.Add((field, was));
        }

        return pairs;
    }

    // Only an import may bring an id, which is that of the instance it was exported from. Elsewhere an id says which type or
    // field of those in force is meant.
    private static void CheckIds(ChangeUse use, TypeNode type, TypeNode? before, List<RuntimeSchemaProblem> problems)
    {
        if (use == ChangeUse.Import)
        {
            return;
        }

        if (type.Id is { } id && (use == ChangeUse.Create || id != before?.Id))
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.IdNotAccepted, $"The id '{id}' is not that of the type '{before?.Name ?? type.Name}'; an id is given by the server, so leave it out.") { Type = type.Name });
        }

        HashSet<string> known = use == ChangeUse.Create ? [] : [.. before!.Fields.Select(field => field.Id).OfType<string>()];
        foreach (var field in type.Fields.Where(field => field.Id is { } sent && !known.Contains(sent)))
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.IdNotAccepted, $"The id '{field.Id}' is not that of a field of the type '{type.Name}'; the id of a new field is given by the server, so leave it out.") { Type = type.Name, Field = field.Name });
        }

        if (use == ChangeUse.Update)
        {
            type.Json["id"] = before!.Id;
        }
    }

    // An import never retires or restores what is in force, whatever its file says. A save that would do so is refused, since
    // each has a request of its own that shows what it does.
    private static void CheckRetired(ChangeUse use, TypeNode type, TypeNode? before, List<RuntimeSchemaProblem> problems)
    {
        if (use == ChangeUse.Import)
        {
            if (before is not null)
            {
                type.Json.Remove("retired");
            }

            foreach (var (field, was) in MatchFields(type, before))
            {
                if (was is not null)
                {
                    field.Json.Remove("retired");
                }
            }

            return;
        }

        if (type.SaysRetired && type.Retired != (before?.Retired ?? false))
        {
            problems.Add(OwnRequest(type.Name, null));
        }

        foreach (var (field, was) in MatchFields(type, before))
        {
            if (field.SaysRetired && field.Retired != (was?.Retired ?? false))
            {
                problems.Add(OwnRequest(type.Name, field.Name));
            }
        }
    }

    private static RuntimeSchemaProblem OwnRequest(string type, string? field) =>
        new(ContentTypesErrorCodes.OwnRequest, $"{(field is null ? $"The type '{type}'" : $"The field '{field}' of '{type}'")} is not retired or restored by a save; use its own request.") { Type = type, Field = field };

    private async Task CheckNameAsync(TypeNode type, TypeNode? before, List<(string Name, string TypeId)> left, IReadOnlyList<string>? reuse, List<RuntimeSchemaProblem> problems, List<string> taken, CancellationToken cancellationToken)
    {
        var moves = before is null || before.Name != type.Name || !Definitions.SameSpace(before.Kind, type.Kind);
        if (!moves)
        {
            return;
        }

        if (Reserved.Contains(type.Name))
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.ReservedName, $"The name '{type.Name}' is that of an endpoint of the types; use another.") { Type = type.Name });
        }

        // A name that breaks the rules is refused by core, with the rule it breaks. One that another type gives up in the same
        // request is used too, as that of two types that swap theirs.
        if (!UsedNames.Covers(type.Kind) || !Definitions.IsName(type.Name)
            || !(left.Exists(other => other.Name == type.Name && other.TypeId != before?.Id) || await names.WasUsedAsync(type.Name, before?.Id, cancellationToken)))
        {
            return;
        }

        if (reuse?.Contains(type.Name, StringComparer.Ordinal) == true)
        {
            taken.Add(type.Name);
            return;
        }

        problems.Add(new RuntimeSchemaProblem(
            ContentTypesErrorCodes.NameUsedBefore,
            $"Another type, deleted or renamed, had the name '{type.Name}'. Role permissions, API keys, webhooks and workflow settings that still name it would hold for this type; use another name, or send the name in reuseNames once they are as they should be.") { Type = type.Name });
    }

    private void CheckFields(TypeNode type, TypeNode? before, List<RuntimeSchemaProblem> problems)
    {
        var limits = options.Value;
        var pairs = MatchFields(type, before);
        List<FieldNode> were = [.. before?.Fields ?? []];
        var kept = were.Where(field => !pairs.Any(pair => pair.Before == field)).ToList();

        var fields = pairs.Count + kept.Count;
        if (fields > limits.MaxFieldsPerType && fields > were.Count)
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.TooManyFields, $"The type '{type.Name}' would have {fields} fields, and the limit of this host is {limits.MaxFieldsPerType}, the retired ones included.") { Type = type.Name });
        }

        var indexed = pairs.Count(pair => pair.Field.Indexed) + kept.Count(field => field.Indexed);
        if (indexed > limits.MaxIndexedFieldsPerType && indexed > were.Count(field => field.Indexed))
        {
            problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.TooManyIndexedFields, $"The type '{type.Name}' would have {indexed} fields that are indexed or unique, and the limit of this host is {limits.MaxIndexedFieldsPerType}, the retired ones included.") { Type = type.Name });
        }

        foreach (var (field, was) in pairs)
        {
            if (field.Pattern is { } pattern && pattern.Length > limits.MaxPatternLength && pattern != was?.Pattern)
            {
                problems.Add(new RuntimeSchemaProblem(ContentTypesErrorCodes.PatternTooLong, $"The pattern of the field '{field.Name}' of '{type.Name}' has {pattern.Length} characters, and the limit of this host is {limits.MaxPatternLength}.") { Type = type.Name, Field = field.Name });
            }
        }
    }
}
