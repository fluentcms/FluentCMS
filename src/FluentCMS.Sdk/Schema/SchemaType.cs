using System.Collections.Frozen;
using FluentCMS.Publishing;

namespace FluentCMS.Schema;

/// <summary>A collection, singleton, component or block of a <see cref="SchemaModel"/>.</summary>
public sealed class SchemaType
{
    private readonly FrozenDictionary<string, SchemaField> _fieldsByName = FrozenDictionary<string, SchemaField>.Empty;

    internal SchemaType()
    {
    }

    /// <summary>The name of the type, in lower kebab-case.</summary>
    public string Name { get; internal init; } = "";

    /// <summary>The kind of the type.</summary>
    public SchemaTypeKind Kind { get; internal init; }

    /// <summary>Whether the host or a runtime definition defines the type.</summary>
    public SchemaOrigin Origin { get; internal init; }

    /// <summary>How the values of the type are stored: <see cref="SchemaStorage.Table"/> for a type of the host, <see cref="SchemaStorage.Document"/> for one defined at run time.</summary>
    public SchemaStorage Storage => Origin == SchemaOrigin.Runtime ? SchemaStorage.Document : SchemaStorage.Table;

    /// <summary>The id of a type defined at run time, which stays the same for good, or <see langword="null"/> for a type of the host.</summary>
    public string? Id { get; internal init; }

    /// <summary>Whether the type is retired: its entries are kept, but it is not served and only <see cref="SchemaModel.RetiredTypes"/> has it. Only a type defined at run time can be.</summary>
    public bool Retired { get; internal init; }

    // Whether the type is being deleted for good: it keeps its name until its entries are gone, and cannot be restored.
    internal bool Purging { get; init; }

    /// <summary>Whether entries have one version per locale. Only collections and singletons can be localized.</summary>
    public bool Localized { get; internal init; }

    /// <summary>Whether entries belong to one site or are shared by all sites. Always <see cref="ContentScope.Site"/> for components and blocks.</summary>
    public ContentScope Scope { get; internal init; }

    /// <summary>What publishing an entry does about a reference to an entry that is not published or is in the trash.</summary>
    public UnpublishedReferencePolicy UnpublishedReferences { get; internal init; }

    /// <summary>How many versions to keep per entry and locale. A version that was published is never pruned.</summary>
    public int MaxVersions { get; internal init; } = PublishPolicyAttribute.DefaultMaxVersions;

    /// <summary>How many days an entry stays in the trash before the purge job deletes it for good.</summary>
    public int TrashRetentionDays { get; internal init; } = PublishPolicyAttribute.DefaultTrashRetentionDays;

    /// <summary>The name of the type for people, such as <c>Blog post</c>, or <see langword="null"/> if it has none. Only collections and singletons have one.</summary>
    public string? DisplayName { get; internal init; }

    /// <summary>The name of the text field whose value labels an entry, or <see langword="null"/> if the type names none. Only collections and singletons have one.</summary>
    public string? TitleField { get; internal init; }

    /// <summary>The class the type was read from, or <see langword="null"/> if it was defined without one. It does not take part in comparing models.</summary>
    public Type? ClrType { get; internal init; }

    /// <summary>The fields, in the order they were declared, without the retired ones.</summary>
    public IReadOnlyList<SchemaField> Fields { get; private init; } = [];

    /// <summary>The retired fields, in the order they were declared. Their values are kept, but no response, form, write or query has them.</summary>
    public IReadOnlyList<SchemaField> RetiredFields { get; private init; } = [];

    // Every field in the order of the definition, which Fields and RetiredFields share out.
    internal IReadOnlyList<SchemaField> DeclaredFields
    {
        get;
        init
        {
            field = value;
            RetiredFields = value.Where(item => item.Retired).ToList().AsReadOnly();
            Fields = RetiredFields.Count == 0 ? value : value.Where(item => !item.Retired).ToList().AsReadOnly();

            // The first of a repeated name wins, as a scan of the list finds it. Validation refuses a repeat before a model is built.
            Dictionary<string, SchemaField> byName = new(StringComparer.Ordinal);
            foreach (var item in Fields)
            {
                byName.TryAdd(item.Name, item);
            }

            _fieldsByName = byName.ToFrozenDictionary(StringComparer.Ordinal);
        }
    } = [];

    /// <summary>The reverse sides of the relations that point to this type, ordered by name. They are metadata only: a query path cannot name one.</summary>
    public IReadOnlyList<ReverseRelation> ReverseRelations { get; internal init; } = [];

    /// <summary>Finds a field by name.</summary>
    /// <param name="name">The field name, in camelCase.</param>
    /// <returns>The field, or <see langword="null"/> if there is none with that name or it is retired.</returns>
    public SchemaField? FindField(string name) => name is not null && _fieldsByName.TryGetValue(name, out var field) ? field : null;
}
