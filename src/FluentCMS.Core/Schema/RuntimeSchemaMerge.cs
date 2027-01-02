using FluentCMS.Core.Schema.FieldTypes;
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
        // A change cannot say it, as it cannot say that a type is being deleted.
        foreach (var field in change.SelectMany(type => type.Fields))
        {
            field.HeldLongText = false;
        }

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
            if (before.Purging)
            {
                // The definitions in force may come back with it as it is.
                if (type.Id != before.Id || !IsAsItWas(before, type))
                {
                    Refuse(SchemaErrorCodes.BeingDeleted, $"{Describe(before)} is being deleted for good: it cannot be changed or restored, and its name is taken until its entries are gone", before.Name);
                }

                merged.Add(Kept(before));
                continue;
            }

            type.Purging = false;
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
        RefuseNamesOfRetired(merged);
        return merged;
    }

    // What is retired goes on naming a type by the name it had, and could not be restored after a rename.
    private void RefuseNamesOfRetired(List<MergedType> merged)
    {
        foreach (var renamed in merged.Where(type => type.Before is { } before && before.Name != type.After.Name).Select(type => type.Before!))
        {
            var holder = merged
                .SelectMany(owner => owner.After.Fields.Select(field => (Owner: owner.After, Field: field)))
                .FirstOrDefault(item => (item.Owner.Retired || item.Field.Retired) && Names(item.Field, renamed));
            if (holder.Field is { } field)
            {
                Refuse(SchemaErrorCodes.StillNamed, $"{Describe(renamed)} cannot be renamed: the field '{field.Name}' of '{holder.Owner.Name}' names it and is retired, or its type is; restore it first, or delete it for good", renamed.Name);
            }
        }
    }

    private static bool Names(FieldDraft field, SchemaType type) => type.Kind switch
    {
        SchemaTypeKind.Component => field.Settings.GetValueOrDefault(FieldSettings.Component) as string == type.Name,
        SchemaTypeKind.Block => field.Settings.GetValueOrDefault(FieldSettings.Blocks) is IReadOnlyList<string> blocks && blocks.Contains(type.Name),
        _ => field.Relation?.Target == type.Name,
    };

    private static bool IsAsItWas(SchemaType before, TypeDraft type)
    {
        type.Retired = !type.SaysRetired || type.Retired;
        type.Purging = true;
        var after = SchemaModelFactory.Create(type, []);
        return SchemaJsonWriter.WriteDefinitions(new SchemaModel([before], FieldTypeRegistry.Core)) == SchemaJsonWriter.WriteDefinitions(new SchemaModel([after], FieldTypeRegistry.Core));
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
            if (FormerlyNamed(before, type, field) is { } holder)
            {
                Refuse(SchemaErrorCodes.NameOfRetired, $"the name '{field.Name}' in {Describe(before)} is taken: it is a former name of the field '{holder.Name}', which is retired and keeps its names until it is deleted for good; restore that field, or use another name", before.Name, field.Name);
                if (byId[field] is { } kept)
                {
                    merged.Add(new MergedField(kept, SchemaModelFactory.Draft(kept)));
                }

                continue;
            }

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
            field.HeldLongText = was.HeldLongText || IsCutToShortTexts(was, SchemaModelFactory.Create(field));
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

    // An entry keeps the text it has when the maximum length gets shorter. The length of a list counts its items.
    private static bool IsCutToShortTexts(SchemaField was, SchemaField now) =>
        was is { Multiple: false, FieldType: not FieldTypeNames.Blocks } && FieldLengths.MayHoldLongText(was) && !FieldLengths.MayHoldLongText(now);

    // The retired field, not restored by the change, that had the name the change gives to a field new to it.
    private static SchemaField? FormerlyNamed(SchemaType before, TypeDraft type, FieldDraft field) =>
        before.DeclaredFields.Any(other => SameName(other.Name, field.Name))
            ? null
            : before.DeclaredFields.FirstOrDefault(other => other.Retired && other.Id != field.Id && other.FormerNames.Any(name => SameName(name, field.Name))
                && !type.Fields.Exists(one => one is { SaysRetired: true, Retired: false } && (one.Id == other.Id || SameName(one.Name, other.Name))));

    private static bool SameName(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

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
