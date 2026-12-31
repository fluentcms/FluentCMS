using FluentCMS.Publishing;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

internal sealed class TypeDraft(string name, SchemaTypeKind kind, Type? clrType, SchemaOrigin origin = SchemaOrigin.Host)
{
    public string Name { get; } = name;

    public SchemaTypeKind Kind { get; } = kind;

    public Type? ClrType { get; } = clrType;

    public SchemaOrigin Origin { get; } = origin;

    public string? Id { get; set; }

    public bool Retired { get; set; }

    // Whether the definition says if it is retired. One that does not leaves a type as it is.
    public bool SaysRetired { get; set; }

    public bool Purging { get; set; }

    public bool Localized { get; set; }

    public ContentScope Scope { get; set; }

    public UnpublishedReferencePolicy UnpublishedReferences { get; set; }

    public int MaxVersions { get; set; } = PublishPolicyAttribute.DefaultMaxVersions;

    public int TrashRetentionDays { get; set; } = PublishPolicyAttribute.DefaultTrashRetentionDays;

    public string? DisplayName { get; set; }

    public string? TitleField { get; set; }

    public List<FieldDraft> Fields { get; } = [];

    public bool IsContentType => Kind is SchemaTypeKind.Collection or SchemaTypeKind.Singleton;
}
