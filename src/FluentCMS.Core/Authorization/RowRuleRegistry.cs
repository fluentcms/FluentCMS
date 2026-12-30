using System.ComponentModel;
using FluentCMS.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Schema;

namespace FluentCMS.Core.Authorization;

// A registered row rule as a grant names it, without what it compares.
internal sealed record RowRuleEntry(
    string Name,
    [property: Description("The content types the rule is registered for, by name; null when it is registered for every type.")] IReadOnlyList<string>? TypeNames);

// The row rules by name. A rule for a type wins over one on ContentItem of the same name. Building this checks every
// rule against the schema, once for each model, and RowRuleStartupCheck builds the first when the host starts.
internal sealed class RowRuleRegistry
{
    private readonly Dictionary<(string Name, string? Type), RowRule> _rules = [];

    private readonly string[] _types;

    public RowRuleRegistry(SchemaModel schema, ContentQueryOptions options, IEnumerable<RowRule> rules)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(rules);

        _types = [.. schema.ContentTypes.Select(type => type.Name).Order(StringComparer.Ordinal)];

        var paths = new QueryPaths(schema, new ContentQueryAccess.Closed());
        foreach (var rule in rules)
        {
            Check(schema, options, paths, rule);
            if (!_rules.TryAdd((rule.Name, rule.TypeName), rule))
            {
                throw new FluentCmsConfigurationException(
                    AuthorizationErrorCodes.DuplicateRowRule,
                    $"Row rule '{rule.Name}' is registered twice for {rule.TypeName ?? "every content type"}.");
            }
        }

        // A rule on ContentItem holds for every type, whatever types it is also registered for.
        Entries = [.. _rules.Keys
            .GroupBy(key => key.Name, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new RowRuleEntry(
                group.Key,
                group.Any(key => key.Type is null) ? null : [.. group.Select(key => key.Type!).Order(StringComparer.Ordinal)]))];
    }

    // By name, and each rule's types by name, so that the list is the same on every instance and start.
    public IReadOnlyList<RowRuleEntry> Entries { get; }

    public RowRule? Find(string name, string typeName) =>
        _rules.GetValueOrDefault((name, typeName)) ?? _rules.GetValueOrDefault((name, null));

    public bool Has(string name) => _rules.Keys.Any(key => string.Equals(key.Name, name, StringComparison.Ordinal));

    // The content types that a grant of the pattern reaches and the rule is not registered for: the type the pattern names, or
    // each type of the schema for one of every type. Null when the pattern is not of content permissions alone, which no row
    // rule limits.
    public IReadOnlyList<string>? TypesWithout(string name, string pattern) =>
        pattern.Split('.') is [FluentCMS.Authorization.Permission.ContentPrefix, var type, _]
            ? [.. (type == "*" ? _types : [type]).Where(item => Find(name, item) is null)]
            : null;

    private static void Check(SchemaModel schema, ContentQueryOptions options, QueryPaths paths, RowRule rule)
    {
        var type = rule.TypeName is null ? null : schema.FindContentType(rule.TypeName) ?? throw new FluentCmsConfigurationException(
            AuthorizationErrorCodes.InvalidRowRule,
            $"Row rule '{rule.Name}' is registered for '{rule.TypeName}', which is not a content type of the schema.");

        foreach (var condition in rule.Conditions)
        {
            var allowed = type is null
                ? SystemField.Find(condition.Path)?.Operators.Contains(condition.Operator) ?? false
                : Allows(schema, options, paths, type, condition.Path, condition.Operator, hops: 0);

            if (!allowed)
            {
                throw new FluentCmsConfigurationException(
                    AuthorizationErrorCodes.InvalidRowRule,
                    $"Row rule '{rule.Name}' uses {condition.Operator} on '{condition.Path}' of {rule.TypeName ?? "every content type"}, which is not a field that allows it.");
            }
        }
    }

    private static bool Allows(SchemaModel schema, ContentQueryOptions options, QueryPaths paths, SchemaType type, string path, FilterOperator filterOperator, int hops)
    {
        switch (paths.Resolve(type, path, trusted: true))
        {
            case SystemPath system:
                return system.Field.Operators.Contains(filterOperator);
            case FieldPath { Rest.Length: 0 } field:
                return schema.FieldTypes.Find(field.Stored.Field.FieldType)!.FilterOperators.Contains(filterOperator);
            case FieldPath { Stored.Kind: FieldStorageKind.Reference, Stored.Field.Relation: { } relation } hop when hops < options.MaxPopulateDepth:
                return schema.FindContentType(relation.Target) is { } target && Allows(schema, options, paths, target, string.Join('.', hop.Rest), filterOperator, hops + 1);
            case FieldPath { Stored.Kind: FieldStorageKind.Json, Rest.Length: 1, Stored.Field.FieldType: FieldTypeNames.Json }:
                return filterOperator is FilterOperator.Equal or FilterOperator.NotEqual or FilterOperator.Contains;
            default:
                return false;
        }
    }
}
