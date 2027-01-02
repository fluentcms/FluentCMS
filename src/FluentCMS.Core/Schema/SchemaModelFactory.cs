using System.Collections.ObjectModel;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

internal static class SchemaModelFactory
{
    // Expects drafts that passed validation: unique names, relation targets that exist.
    public static SchemaModel Create(IReadOnlyList<TypeDraft> drafts, IFieldTypeRegistry fieldTypes)
    {
        var reverseRelations = drafts
            .Where(type => type is { IsContentType: true, Retired: false })
            .SelectMany(type => type.Fields
                .Where(field => !field.Retired && field.Relation is { Reverse: not null })
                .Select(field => (Target: field.Relation!.Target, Relation: new ReverseRelation { Name = field.Relation.Reverse!, SourceType = type.Name, SourceField = field.Name })))
            .ToLookup(entry => entry.Target, entry => entry.Relation);

        return new SchemaModel(drafts.Select(draft => Create(draft, reverseRelations[draft.Name])), fieldTypes);
    }

    public static SchemaType Create(TypeDraft draft, IEnumerable<ReverseRelation> reverseRelations) => new()
    {
        Name = draft.Name,
        Kind = draft.Kind,
        Origin = draft.Origin,
        Id = draft.Id,
        Retired = draft.Retired,
        Purging = draft.Purging,
        Localized = draft.Localized,
        Scope = draft.Scope,
        UnpublishedReferences = draft.UnpublishedReferences,
        MaxVersions = draft.MaxVersions,
        TrashRetentionDays = draft.TrashRetentionDays,
        DisplayName = draft.DisplayName,
        TitleField = draft.TitleField,
        ClrType = draft.ClrType,
        DeclaredFields = draft.Fields.Select(Create).ToList().AsReadOnly(),
        ReverseRelations = (draft.IsContentType ? reverseRelations : []).OrderBy(relation => relation.Name, StringComparer.Ordinal).ToList().AsReadOnly(),
    };

    public static SchemaField Create(FieldDraft draft) => new()
    {
        Name = draft.Name,
        FieldType = draft.FieldType,
        Id = draft.Id,
        Retired = draft.Retired,
        Multiple = draft.Multiple,
        Required = draft.Required,
        Unique = draft.Unique,
        Indexed = draft.Indexed,
        Searchable = draft.Searchable,
        ReadOnly = draft.ReadOnly,
        Hidden = draft.Hidden,
        Localizable = draft.Localizable,
        FormerNames = Array.AsReadOnly(draft.FormerNames),
        Display = draft.Display,
        DefaultValue = draft.DefaultValue,
        MinLength = draft.MinLength,
        MaxLength = draft.MaxLength,
        HeldLongText = draft.HeldLongText,
        Minimum = draft.Minimum,
        Maximum = draft.Maximum,
        Pattern = draft.Pattern,
        VisibleWhen = draft.VisibleWhen,
        RequiredWhen = draft.RequiredWhen,
        Relation = draft.Relation,
        Settings = new ReadOnlyDictionary<string, object>(new SortedDictionary<string, object>(draft.Settings, StringComparer.Ordinal)),
    };

    // The model with its retired content types and components among the others, for work on the entries of a type that is no
    // longer served. A retired block stays out, since no entry shows one.
    public static SchemaModel WithRetiredTypes(SchemaModel model)
    {
        if (model.RetiredTypes.All(type => type.Kind == SchemaTypeKind.Block))
        {
            return model;
        }

        var drafts = model.ContentTypes.Concat(model.Components).Concat(model.Blocks).Concat(model.RetiredTypes).Select(Draft).ToList();
        foreach (var draft in drafts.Where(draft => draft.Kind != SchemaTypeKind.Block))
        {
            draft.Retired = false;
        }

        return Create(drafts, model.FieldTypes);
    }

    // The draft that Create made the type from, so that it can be built again beside others.
    public static TypeDraft Draft(SchemaType type)
    {
        var draft = new TypeDraft(type.Name, type.Kind, type.ClrType, type.Origin)
        {
            Id = type.Id,
            Retired = type.Retired,
            Purging = type.Purging,
            Localized = type.Localized,
            Scope = type.Scope,
            UnpublishedReferences = type.UnpublishedReferences,
            MaxVersions = type.MaxVersions,
            TrashRetentionDays = type.TrashRetentionDays,
            DisplayName = type.DisplayName,
            TitleField = type.TitleField,
        };
        draft.Fields.AddRange(type.DeclaredFields.Select(Draft));
        return draft;
    }

    public static FieldDraft Draft(SchemaField field)
    {
        var draft = new FieldDraft(field.Name, field.FieldType)
        {
            Id = field.Id,
            Retired = field.Retired,
            Multiple = field.Multiple,
            Required = field.Required,
            Unique = field.Unique,
            Indexed = field.Indexed,
            Searchable = field.Searchable,
            ReadOnly = field.ReadOnly,
            Hidden = field.Hidden,
            Localizable = field.Localizable,
            FormerNames = [.. field.FormerNames],
            Display = field.Display,
            DefaultValue = field.DefaultValue,
            MinLength = field.MinLength,
            MaxLength = field.MaxLength,
            HeldLongText = field.HeldLongText,
            Minimum = field.Minimum,
            Maximum = field.Maximum,
            Pattern = field.Pattern,
            VisibleWhen = field.VisibleWhen,
            RequiredWhen = field.RequiredWhen,
            Relation = field.Relation,
        };
        foreach (var (key, value) in field.Settings)
        {
            draft.Settings[key] = value;
        }

        return draft;
    }
}
