using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Identity.PreviewTokens;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;
using FluentCMS.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FluentCMS.Core.Schema;

// The schema as the principal of the operation may see it (spec 4.2, 4.8): schema.read in the site of the operation, then
// what the evaluator lets it read there in the operation's locale, which is what TypeAccess asks of a content route. A
// field outside the allow-lists is left out, and so is a relation to a type it may not read, with the reverse sides of
// what went, so that no name of such a type shows, and a condition, a slug source, a field reference or a title field that
// reads a field that went. A component or block that only what went used goes too; one that nothing uses stays. Outside an operation
// the caller is the host's own code, which sees the whole schema.
internal sealed partial class SchemaIntrospection(
    SchemaModel schema,
    IAuthorizationEvaluator evaluator,
    ManagementAuthority authority,
    IOperationContextAccessor accessor,
    ISettings<PreviewSettings> previews,
    ILogger<SchemaIntrospection>? logger = null) : ISchemaIntrospection
{
    private readonly ILogger _logger = logger ?? NullLogger<SchemaIntrospection>.Instance;

    private static readonly ConditionalWeakTable<SchemaModel, HashSet<SchemaType>> UsedByModel = [];

    // The field types whose failure was logged, which are the same objects for as long as the host runs.
    private static readonly ConditionalWeakTable<IFieldType, object> NotDescribed = [];

    public async Task<SchemaDescription> DescribeAsync(CancellationToken cancellationToken = default)
    {
        var (visible, permissions) = await VisibleAsync(cancellationToken);
        var described = SchemaDescriber.Describe(visible);
        var previewable = await PreviewableAsync(visible.ContentTypes, permissions, cancellationToken);
        return previewable.Count == 0
            ? described
            : described with { Types = [.. described.Types.Select(type => previewable.Contains(type.Name) ? type with { Previewable = true } : type)] };
    }

    public async Task<SchemaTypeDescription?> DescribeTypeAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        var (visible, permissions) = await VisibleAsync(cancellationToken);
        return visible.FindContentType(name) is { } type
            ? SchemaDescriber.Describe(type) with { Previewable = (await PreviewableAsync([type], permissions, cancellationToken)).Count > 0 }
            : null;
    }

    // The canonical snapshot of what the principal sees: the instance's own, with its hash, when nothing is left out.
    public async Task<SchemaSnapshot> SnapshotAsync(CancellationToken cancellationToken = default)
    {
        var (visible, _) = await VisibleAsync(cancellationToken);
        return ReferenceEquals(visible, schema) ? SchemaSnapshot.Of(schema) : SchemaSnapshot.Create(SchemaJsonWriter.Write(visible));
    }

    // The field types of the host, which a caller that may read the schema sees whole: they name no type or field of it.
    public async Task<IReadOnlyList<FieldTypeDescription>> FieldTypesAsync(CancellationToken cancellationToken = default)
    {
        if (accessor.Current is { } operation)
        {
            await authority.RequireAsync(CorePermissions.SchemaRead, operation.Site.Value, cancellationToken);
        }

        return [.. schema.FieldTypes.All.Select(Describe)];
    }

    // A type of a plugin that fails costs what it could not say, and not the list, which a schema builder cannot do without.
    private FieldTypeDescription Describe(IFieldType fieldType)
    {
        var described = FieldTypeDescription.Of(fieldType);
        try
        {
            return described.WithValueOf(fieldType);
        }
        catch (Exception exception)
        {
            if (NotDescribed.TryAdd(fieldType, fieldType))
            {
                FieldTypeNotDescribed(_logger, exception, fieldType.Name);
            }

            return described;
        }
    }

    [LoggerMessage(EventId = 9310, Level = LogLevel.Warning, Message = "The field type '{FieldType}' could not say how a value of a field without settings is stored and what the field supports; it is listed without that.")]
    private static partial void FieldTypeNotDescribed(ILogger logger, Exception exception, string fieldType);

    private async Task<(SchemaModel Visible, EffectivePermissions? Permissions)> VisibleAsync(CancellationToken cancellationToken)
    {
        if (accessor.Current is not { } operation)
        {
            return (schema, null);
        }

        await authority.RequireAsync(CorePermissions.SchemaRead, operation.Site.Value, cancellationToken);
        var permissions = await evaluator.ResolveAsync(operation, cancellationToken);
        return (permissions.IsSystem ? schema : Narrow(schema, permissions, new AccessTarget(operation.Site, operation.Locale)), permissions);
    }

    // The types the principal may mint a preview token of, through the Management API and with a draft read, whose template in
    // the site fits the type as the principal sees it. A template that reads a field that went would give no URL, so it is none,
    // as a title field that went is. Outside an operation there is no site, and so no template.
    private async Task<HashSet<string>> PreviewableAsync(IEnumerable<SchemaType> visible, EffectivePermissions? permissions, CancellationToken cancellationToken)
    {
        if (permissions is null || accessor.Current is not { } operation || !MayMint(operation.Principal))
        {
            return [];
        }

        var target = new AccessTarget(operation.Site, operation.Locale);
        List<SchemaType> drafts = [.. visible.Where(type => permissions.CanReadDraft(schema.FindContentType(type.Name)!, target))];
        if (drafts.Count == 0)
        {
            return [];
        }

        var settings = await previews.GetAsync(operation.Site, cancellationToken);
        return drafts.Where(type => settings.TemplateOf(type) is not null).Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static bool MayMint(Principal principal) =>
        principal.Kind is not (PrincipalKind.System or PrincipalKind.Anonymous)
        && (principal.Claim(TokenScopes.Claim) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(TokenScopes.Management, StringComparer.Ordinal);

    // The schema with what the permissions do not let the principal read there left out, as said above.
    public static SchemaModel Narrow(SchemaModel schema, EffectivePermissions permissions, AccessTarget target)
    {
        var readable = schema.ContentTypes
            .Where(type => permissions.Allows(type, ContentOperation.Read, target))
            .ToDictionary(type => type.Name, StringComparer.Ordinal);

        Dictionary<string, HashSet<string>> fieldsOf = new(StringComparer.Ordinal);
        foreach (var type in readable.Values)
        {
            var allowed = permissions.ReadableFieldsOf(type, target);
            fieldsOf[type.Name] = type.Fields
                .Where(field => (allowed is null || allowed.Contains(field.Name)) && Reaches(field, readable))
                .Select(field => field.Name)
                .ToHashSet(StringComparer.Ordinal);
        }

        List<SchemaType> contentTypes = [.. readable.Values.Select(type => Narrowed(
            schema.FieldTypes,
            type,
            type.Fields.Where(field => fieldsOf[type.Name].Contains(field.Name)),
            type.ReverseRelations.Where(relation => fieldsOf.TryGetValue(relation.SourceType, out var source) && source.Contains(relation.SourceField))))];

        var used = UsedByModel.GetValue(schema, static model => Used(model, model.ContentTypes));
        var stillUsed = Used(schema, contentTypes);
        List<SchemaType> parts = [.. schema.Components.Concat(schema.Blocks)
            .Where(part => !used.Contains(part) || stillUsed.Contains(part))
            .Select(part => Narrowed(schema.FieldTypes, part, part.Fields.Where(field => Reaches(field, readable)), part.ReverseRelations))];

        HashSet<SchemaType> originals = [.. schema.ContentTypes, .. schema.Components, .. schema.Blocks];
        List<SchemaType> types = [.. contentTypes, .. parts];
        return types.Count == originals.Count && types.All(originals.Contains) ? schema : new SchemaModel(types, schema.FieldTypes);
    }

    private static bool Reaches(SchemaField field, Dictionary<string, SchemaType> readable) =>
        field.Relation is not { } relation || readable.ContainsKey(relation.Target);

    // The components and blocks that entries of these types can hold: through component, blocks and rich text fields at any depth.
    private static HashSet<SchemaType> Used(SchemaModel schema, IEnumerable<SchemaType> roots)
    {
        HashSet<SchemaType> used = [];
        Queue<SchemaType> pending = new(roots);
        while (pending.TryDequeue(out var type))
        {
            foreach (var field in type.Fields)
            {
                IEnumerable<SchemaType?> parts = field.FieldType switch
                {
                    FieldTypeNames.Component => [SettingValues.Text(field, FieldSettings.Component) is { } name ? schema.FindComponent(name) : null],
                    FieldTypeNames.Blocks or FieldTypeNames.RichText => SettingValues.List(field, FieldSettings.Blocks).Select(schema.FindBlock),
                    _ => [],
                };

                foreach (var part in parts.OfType<SchemaType>().Where(used.Add))
                {
                    pending.Enqueue(part);
                }
            }
        }

        return used;
    }

    // The original when nothing of it was left out, so that a model nothing was taken from is the instance's own.
    private static SchemaType Narrowed(IFieldTypeRegistry fieldTypes, SchemaType type, IEnumerable<SchemaField> fields, IEnumerable<ReverseRelation> reverseRelations)
    {
        List<SchemaField> keptFields = [.. fields];
        List<ReverseRelation> keptReverse = [.. reverseRelations];
        if (keptFields.Count == type.Fields.Count && keptReverse.Count == type.ReverseRelations.Count)
        {
            return type;
        }

        HashSet<string> kept = [.. keptFields.Select(field => field.Name)];
        keptFields = [.. keptFields.Select(field => Narrowed(fieldTypes, field, kept))];

        // Every property of SchemaType, as SchemaModelFactory sets them.
        return new SchemaType
        {
            Name = type.Name,
            Kind = type.Kind,
            Origin = type.Origin,
            Id = type.Id,
            Retired = type.Retired,
            Localized = type.Localized,
            Scope = type.Scope,
            UnpublishedReferences = type.UnpublishedReferences,
            MaxVersions = type.MaxVersions,
            TrashRetentionDays = type.TrashRetentionDays,
            DisplayName = type.DisplayName,
            TitleField = type.TitleField is { } title && kept.Contains(title) ? title : null,
            ClrType = type.ClrType,
            DeclaredFields = keptFields.AsReadOnly(),
            ReverseRelations = keptReverse.AsReadOnly(),
        };
    }

    // A condition, a slug source or a field reference that reads a field that went would name it, so it goes as that field
    // did. A condition goes whole: what is left of it would state a rule other than the one declared.
    private static SchemaField Narrowed(IFieldTypeRegistry fieldTypes, SchemaField field, HashSet<string> kept)
    {
        var visibleWhen = field.VisibleWhen is { } visible && !Reads(visible, kept) ? null : field.VisibleWhen;
        var requiredWhen = field.RequiredWhen is { } required && !Reads(required, kept) ? null : field.RequiredWhen;
        var references = fieldTypes.Find(field.FieldType)?.Settings.Where(setting => setting.Kind == FieldSettingKind.FieldReference).Select(setting => setting.Key) ?? [];
        HashSet<string> dropped = [.. (field.FieldType == FieldTypeNames.Slug ? references.Append(FieldSettings.Source) : references)
            .Where(key => SettingValues.Text(field, key) is { } name && !kept.Contains(name))];
        if (visibleWhen == field.VisibleWhen && requiredWhen == field.RequiredWhen && dropped.Count == 0)
        {
            return field;
        }

        var settings = dropped.Count > 0
            ? new ReadOnlyDictionary<string, object>(new SortedDictionary<string, object>(
                field.Settings.Where(setting => !dropped.Contains(setting.Key)).ToDictionary(), StringComparer.Ordinal))
            : field.Settings;

        // Every property of SchemaField, as SchemaModelFactory sets them.
        return new SchemaField
        {
            Name = field.Name,
            FieldType = field.FieldType,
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
            FormerNames = field.FormerNames,
            Display = field.Display,
            DefaultValue = field.DefaultValue,
            MinLength = field.MinLength,
            MaxLength = field.MaxLength,
            Minimum = field.Minimum,
            Maximum = field.Maximum,
            Pattern = field.Pattern,
            VisibleWhen = visibleWhen,
            RequiredWhen = requiredWhen,
            Relation = field.Relation,
            Settings = settings,
        };
    }

    private static bool Reads(Condition condition, HashSet<string> kept) =>
        condition.FieldName is { } name ? kept.Contains(name) : condition.Operands.All(operand => Reads(operand, kept));
}
