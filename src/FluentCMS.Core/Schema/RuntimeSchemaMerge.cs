using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// A type or field of a change beside the one it stands for, or null for a new one.
internal sealed record MergedType(SchemaType? Before, TypeDraft After, IReadOnlyList<MergedField> Fields);

internal sealed record MergedField(SchemaField? Before, FieldDraft After);

// The definitions in force with a change laid over them (decision record 0017, sections 7 and 8). What the change leaves out
// stays, so nothing is deleted, and what it names keeps its id. A new type or field has no id yet unless the change gives it one.
internal sealed class RuntimeSchemaMerge
{
    private readonly List<RuntimeSchemaProblem> _problems = [];

    private RuntimeSchemaMerge()
    {
    }

    public IReadOnlyList<MergedType> Types { get; private set; } = [];

    public IReadOnlyList<RuntimeSchemaProblem> Problems => _problems;

    // The ids that the change brings, which must not be those of something deleted for good.
    public IEnumerable<string> BroughtIds => Types
        .SelectMany(type => type.Fields.Where(item => item.After.Id != item.Before?.Id).Select(item => item.After.Id)
            .Append(type.After.Id == type.Before?.Id ? null : type.After.Id))
        .OfType<string>();

    public static RuntimeSchemaMerge Of(IReadOnlyList<SchemaType> inForce, IReadOnlyList<TypeDraft> change)
    {
        var merge = new RuntimeSchemaMerge();
        merge.Types = merge.MergeTypes(inForce, change);
        return merge;
    }

    private List<MergedType> MergeTypes(IReadOnlyList<SchemaType> inForce, IReadOnlyList<TypeDraft> change)
    {
        HashSet<SchemaType> taken = [];
        List<MergedType> merged = [];
        foreach (var type in change)
        {
            var before = inForce.FirstOrDefault(other => type.Id is not null && other.Id == type.Id && !taken.Contains(other))
                ?? inForce.FirstOrDefault(other => other.Name == type.Name && Group(other.Kind) == Group(type.Kind) && !taken.Contains(other));
            if (before is null)
            {
                type.Purging = false;
                merged.Add(new MergedType(null, type, [.. type.Fields.Select(field => new MergedField(null, field))]));
                continue;
            }

            taken.Add(before);
            type.Purging = false;
            if (before.Purging)
            {
                if (type is { SaysRetired: true, Retired: false })
                {
                    Refuse(SchemaErrorCodes.BeingDeleted, $"{Describe(before)} is being deleted for good and cannot be restored", before.Name);
                }

                merged.Add(Kept(before));
                continue;
            }

            if (before.Retired && type.Id != before.Id && !type.SaysRetired)
            {
                Refuse(SchemaErrorCodes.NameOfRetired, $"the name of {Describe(before)} is taken: it is retired, and keeps its name until it is deleted for good; restore it, or use another name", before.Name);
                merged.Add(Kept(before));
                continue;
            }

            if (type.Id is not null && type.Id != before.Id)
            {
                Refuse(SchemaErrorCodes.InvalidId, $"{Describe(before)} has the id '{before.Id}' and not '{type.Id}'; a type is not replaced by another of its name", before.Name);
            }

            type.Id = before.Id;
            type.Retired = type.SaysRetired ? type.Retired : before.Retired;
            var fields = MergeFields(before, type);
            type.Fields.Clear();
            type.Fields.AddRange(fields.Select(field => field.After));
            merged.Add(new MergedType(before, type, fields));
        }

        merged.AddRange(inForce.Where(type => !taken.Contains(type)).Select(Kept));
        return merged;
    }

    private List<MergedField> MergeFields(SchemaType before, TypeDraft type)
    {
        var fields = before.DeclaredFields;
        HashSet<SchemaField> taken = [];
        List<MergedField> merged = [];

        // By id first, so that a field is never matched by the name that another has given up in the same change.
        var byId = type.Fields.ToDictionary<FieldDraft, FieldDraft, SchemaField?>(
            field => field,
            field => fields.FirstOrDefault(other => field.Id is not null && other.Id == field.Id && taken.Add(other)),
            ReferenceEqualityComparer.Instance);
        foreach (var field in type.Fields)
        {
            var was = byId[field]
                ?? fields.FirstOrDefault(other => string.Equals(other.Name, field.Name, StringComparison.OrdinalIgnoreCase) && !taken.Contains(other))
                ?? fields.FirstOrDefault(other => field.FormerNames.Contains(other.Name, StringComparer.OrdinalIgnoreCase) && !taken.Contains(other));
            if (was is null)
            {
                merged.Add(new MergedField(null, field));
                continue;
            }

            taken.Add(was);
            if (was.Retired && field.Id != was.Id && !field.SaysRetired)
            {
                Refuse(SchemaErrorCodes.NameOfRetired, $"the name '{was.Name}' in {Describe(before)} is taken: the field is retired, and keeps its names until it is deleted for good; restore it, or use another name", before.Name, was.Name);
                merged.Add(new MergedField(was, SchemaModelFactory.Draft(was)));
                continue;
            }

            if (field.Id is not null && field.Id != was.Id)
            {
                Refuse(SchemaErrorCodes.InvalidId, $"the field '{was.Name}' in {Describe(before)} has the id '{was.Id}' and not '{field.Id}'; a field is not replaced by another of its name", before.Name, was.Name);
            }

            field.Id = was.Id;
            field.Retired = field.SaysRetired ? field.Retired : was.Retired;
            field.FormerNames = [.. was.FormerNames.Concat(field.FormerNames).Append(was.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(name => !string.Equals(name, field.Name, StringComparison.OrdinalIgnoreCase))];
            merged.Add(new MergedField(was, field));
        }

        // A field that is left out stays behind the one it stood behind.
        for (var index = 0; index < fields.Count; index++)
        {
            if (!taken.Contains(fields[index]))
            {
                var above = index == 0 ? -1 : merged.FindIndex(item => ReferenceEquals(item.Before, fields[index - 1]));
                merged.Insert(above + 1, new MergedField(fields[index], SchemaModelFactory.Draft(fields[index])));
            }
        }

        return merged;
    }

    private static MergedType Kept(SchemaType type)
    {
        var draft = SchemaModelFactory.Draft(type);
        return new MergedType(type, draft, [.. type.DeclaredFields.Zip(draft.Fields, (before, after) => new MergedField(before, after))]);
    }

    public static string Describe(SchemaType type) => $"{type.Kind.ToString().ToLowerInvariant()} '{type.Name}'";

    private static SchemaTypeKind Group(SchemaTypeKind kind) => kind == SchemaTypeKind.Singleton ? SchemaTypeKind.Collection : kind;

    private void Refuse(string code, string message, string type, string? field = null) =>
        _problems.Add(new RuntimeSchemaProblem(code, message) { Type = type, Field = field });
}
