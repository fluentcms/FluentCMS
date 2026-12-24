using FluentCMS.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Schema;
using FluentCMS.Sites;

namespace FluentCMS.Core.Authorization;

// Where an operation applies. A null site is every site, so only a grant with no site limit holds for it; an empty
// locale is no locale, so only a grant with no locale limit holds for it. RowLocale is the row a row rule reads when
// that is not Locale's: a write that adds a locale to an entry has no row of its own there yet. EntryLocales is every
// locale the entry has or is about to have, for the fields they share; null means Locale alone. Found says that the caller
// has just read the entry's rows in Site, outside the trash, in its transaction, so that a check of that entry need not
// read them again; it is never set on a target that serves another entry.
internal readonly record struct AccessTarget(SiteId? Site, string? Locale, string? RowLocale = null, IReadOnlyCollection<string>? EntryLocales = null, bool Found = false);

// One row of cms_role_permission, with the site of its role: a role of one site grants nothing in another. The pattern is
// split when the grant is built, which is before it enters EffectiveGrantCache, since every check matches it again.
internal sealed class EffectiveGrant(string pattern, PermissionConstraints constraints, Guid? roleSite)
{
    private const string ContentPrefix = FluentCMS.Authorization.Permission.ContentPrefix + ".";

    private readonly string[]? _segments = PermissionPattern.Segments(pattern);

    private readonly bool _matchesContent = PermissionPattern.Intersect(pattern, ContentPrefix + "*.*") is not null;

    private readonly bool _matchesOutsideContent = !pattern.StartsWith(ContentPrefix, StringComparison.Ordinal);

    public string Pattern { get; } = pattern;

    public PermissionConstraints Constraints { get; } = constraints;

    public Guid? RoleSite { get; } = roleSite;

    public bool Applies(string permission, AccessTarget target) => Constraints.Resources is null && Reaches(permission, target);

    // A grant limited to resources holds only where a plugin asks which resources it reaches, since no other check can say
    // which resource it acts on.
    public bool AppliesInSomeLocale(string permission, AccessTarget target) =>
        Constraints.Resources is null && ReachesInSomeLocale(permission, target);

    public bool Reaches(string permission, AccessTarget target) =>
        ReachesInSomeLocale(permission, target)
        && (Constraints.Locales is null || (!string.IsNullOrEmpty(target.Locale) && Constraints.Locales.Contains(target.Locale, StringComparer.OrdinalIgnoreCase)));

    private bool ReachesInSomeLocale(string permission, AccessTarget target) =>
        PermissionPattern.Matches(_segments, permission)
        && GivesBesideItsRule(permission.StartsWith(ContentPrefix, StringComparison.Ordinal))
        && (RoleSite is null || target.Site?.Value == RoleSite)
        && (Constraints.Sites is null || (target.Site is { } site && Constraints.Sites.Contains(site)));

    // A row rule limits rows of content, so a grant with one gives no other permission, as one limited to resources gives no
    // core one. Roles refuse such a grant, so only one stored before that has it.
    private bool GivesBesideItsRule(bool content) => content || Constraints.RowRule is null;

    // Whether the grant gives some permission in the site as the checks above decide (spec 4.8): one of content, or one
    // outside it. No check asks content by resource, so a grant limited to resources gives only a permission outside content,
    // through ResourcesOf, and only when it names a resource.
    // A principal bound to types holds only content permissions of those types, so only those count then. No check outside
    // content names a locale, so a grant limited to locales gives nothing there.
    public bool GivesSomethingIn(SiteId site, IReadOnlySet<string>? types = null) =>
        (RoleSite is null || site.Value == RoleSite)
        && (Constraints.Sites is null || Constraints.Sites.Contains(site))
        && (types is not null
            ? Constraints.Resources is null && types.Any(type => PermissionPattern.Intersect(Pattern, ContentPrefix + type + ".*") is not null)
            : Constraints.Resources is null
                ? _matchesContent || GivesOutsideContent
                : Constraints.Resources.Count > 0 && GivesOutsideContent);

    private bool GivesOutsideContent => _matchesOutsideContent && GivesBesideItsRule(content: false) && Constraints.Locales is null;

    // A global entry is shared by every site, so what changes it must come from a grant that no site limits.
    public bool IsInstanceWide => RoleSite is null && Constraints.Sites is null;

    // A field that is not localizable has one value for all the locales of an entry, so a grant limited to some of them
    // may change it only when that covers them all.
    public bool ReachesEveryLocale(AccessTarget target) =>
        Constraints.Locales is not { } locales
        || target.EntryLocales is null
        || target.EntryLocales.All(locale => locales.Contains(locale, StringComparer.OrdinalIgnoreCase));
}

// The answers of spec 2.3 for one principal: the union of its roles' grants, narrowed by its token's scopes. Scopes
// only remove: nothing here allows what no grant does. Without a scope claim a principal has no scopes, so a token
// that lost its scopes can read published content and nothing more. Site and locale limits are applied before the
// union, so they stay tied to their grant. A principal bound to sites or types, as an API key may be, is held to them
// on top of everything else. It lives for one request, so the content answers are kept per type, operation, site and
// locale: a list asks the same questions for every entry and field. A token of an MCP client that registered itself is
// also held to the role of its client (limit): every answer is what both the principal's grants and that role's give, each
// worked out as for a principal of its own, so the client's role only removes. A row rule reads the principal with the
// names of the member groups it is in (groups, which the evaluator reads for a member), and only that principal carries
// them, so Principal.IsInGroup throws on the principal of the operation itself. A preview token reads the targets of its
// entry with permissions of their own (publishedTargets).
internal sealed class EffectivePermissions(
    OperationContext context,
    IReadOnlyList<EffectiveGrant> grants,
    RowRuleRegistry rules,
    EffectivePermissions? limit = null,
    IReadOnlyList<string>? groups = null,
    EffectivePermissions? publishedTargets = null)
{
    private readonly Dictionary<Asked, IReadOnlyList<EffectiveGrant>> _grantsOf = [];

    private readonly Dictionary<Asked, IReadOnlySet<string>?> _readableFields = [];

    private readonly Dictionary<Asked, ContentFilter?> _rowRules = [];

    private readonly HashSet<string> _scopes = (context.Principal.Claim(TokenScopes.Claim) ?? "")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .ToHashSet(StringComparer.Ordinal);

    private readonly PrincipalBinding _binding = PrincipalBinding.Of(context.Principal);

    private OperationContext? _ruleContext;

    // The same grants for the operation in another locale.
    public EffectivePermissions In(string locale) =>
        new(context with { Locale = locale }, grants, rules, limit?.In(locale), groups, publishedTargets?.In(locale));

    public bool IsSystem => context.Principal.IsSystem;

    // The role of the client the principal came through, as permissions of its own; null when there is none.
    public EffectivePermissions? Limit => limit;

    // What a preview token reads the targets of its entry's relations and rich text links with, in their published rows
    // alone (spec 4.7): the principal that minted it, with no scope and no binding to the entry. Null for every other
    // principal, which reads targets as itself.
    public EffectivePermissions? PublishedTargets => publishedTargets;

    // Everything beyond reading content needs a scope that says the token is for managing; a Delivery principal has none.
    public bool CanManage =>
        IsSystem
        || _scopes.Contains(TokenScopes.Management)
        || (context.Origin == Origin.Mcp && _scopes.Contains(TokenScopes.Mcp));

    public bool Allows(string permission, AccessTarget target)
    {
        ArgumentNullException.ThrowIfNull(permission);

        return IsSystem
            || (Permits(permission, target) && grants.Any(grant => grant.Applies(permission, target)) && (limit is null || limit.Allows(permission, target)));
    }

    public bool Allows(SchemaType type, ContentOperation operation, AccessTarget target) =>
        IsSystem || GrantsOf(type, operation, target).Count > 0;

    // Whether some grant gives a permission in the site: through a role of the site or of the instance, within the grant's
    // own site limit, the binding of a key and the role of the client. A grant that gives nothing there does not count.
    public bool HoldsGrantIn(SiteId site) =>
        IsSystem
        || ((_binding.Sites is null || _binding.Sites.Contains(site.Value))
            && grants.Any(grant => grant.GivesSomethingIn(site, _binding.Types))
            && (limit is null || limit.HoldsGrantIn(site)));

    // The resources a permission reaches: null when a grant with no resource limit holds it, otherwise the union of the
    // resources of the grants that do, empty when none does.
    public IReadOnlySet<string>? ResourcesOf(string permission, AccessTarget target)
    {
        ArgumentNullException.ThrowIfNull(permission);

        if (IsSystem)
        {
            return null;
        }

        var own = OwnResourcesOf(permission, target);
        return limit is null ? own : Both(own, limit.ResourcesOf(permission, target), StringComparer.Ordinal);
    }

    private HashSet<string>? OwnResourcesOf(string permission, AccessTarget target)
    {
        HashSet<string> resources = new(StringComparer.Ordinal);
        if (!Permits(permission, target))
        {
            return resources;
        }

        foreach (var grant in grants.Where(grant => grant.Reaches(permission, target)))
        {
            if (grant.Constraints.Resources is not { } limited)
            {
                return null;
            }

            resources.UnionWith(limited);
        }

        return resources;
    }

    // Whether the principal holds everything a grant gives, wherever it gives it, with no fewer limits, so that handing it to a
    // role, a user or a key gives nothing the principal does not have. Only managing principals hand anything out. A grant
    // that reaches several sites may be held through a different grant in each, but one site's locales and fields are held
    // through one grant.
    public bool Covers(GrantReach reach)
    {
        ArgumentNullException.ThrowIfNull(reach);

        if (IsSystem)
        {
            return true;
        }

        if (!CanManage)
        {
            return false;
        }

        List<GrantReach> held = [.. grants.SelectMany(grant => GrantReach.Of(grant.Pattern, grant.Constraints, grant.RoleSite, _binding))];
        var covered = reach.Sites is null
            ? held.Any(mine => mine.Includes(reach))
            : reach.Sites.All(site => held.Any(mine => mine.Includes(reach with { Sites = new HashSet<Guid> { site } })));
        return covered && (limit is null || limit.Covers(reach));
    }

    // The roles must allow reading the type. On top of that a Delivery principal needs a preview key or the draft
    // scope, and a managing one is bounded by its roles alone (spec 4.8).
    public bool CanReadDraft(SchemaType type, AccessTarget target) =>
        Allows(type, ContentOperation.Read, target)
        && (CanManage || _scopes.Contains(TokenScopes.Draft) || _scopes.Contains(TokenScopes.Preview));

    // The grants behind an operation, with what the scopes leave. A caller that knows the entry decides per grant.
    public IReadOnlyList<EffectiveGrant> GrantsOf(SchemaType type, ContentOperation operation, AccessTarget target)
    {
        var asked = new Asked(type, operation, target);
        if (!_grantsOf.TryGetValue(asked, out var applying))
        {
            var permission = CorePermissions.Content(type.Name, operation);
            applying = Permits(permission, target) && (limit is null || limit.GrantsOf(type, operation, target).Count > 0)
                ? [.. Applying(type, operation, permission, target)]
                : [];
            _grantsOf[asked] = applying;
        }

        return applying;
    }

    private IEnumerable<EffectiveGrant> Applying(SchemaType type, ContentOperation operation, string permission, AccessTarget target)
    {
        var writesEverySite = type.Scope == ContentScope.Global && operation != ContentOperation.Read;
        return grants.Where(grant => grant.Applies(permission, target) && (!writesEverySite || (grant.IsInstanceWide && _binding.Sites is null)));
    }

    // The locales a read reaches with no row rule to ask, or null when such a grant has no locale limit. A relation's target
    // may be read in another locale than the one asked about, but a rule is only asked of that one, so a grant with a rule
    // cannot vouch for a row elsewhere.
    public IReadOnlySet<string>? ReadLocalesOf(SchemaType type, AccessTarget target)
    {
        if (IsSystem)
        {
            return null;
        }

        var own = OwnReadLocalesOf(type, target);
        return limit is null ? own : Both(own, limit.ReadLocalesOf(type, target), StringComparer.OrdinalIgnoreCase);
    }

    // Whether a read of the type reaches every row in every locale: a grant with no row rule and no locale limit, of the
    // principal and of the role of its client.
    public bool ReadsEveryRow(SchemaType type, AccessTarget target) =>
        GrantsOf(type, ContentOperation.Read, target).Any(grant => grant.Constraints.RowRule is null && grant.Constraints.Locales is null)
        && (limit is null || limit.ReadsEveryRow(type, target));

    private HashSet<string>? OwnReadLocalesOf(SchemaType type, AccessTarget target)
    {
        HashSet<string> locales = new(StringComparer.OrdinalIgnoreCase);
        var permission = CorePermissions.Content(type.Name, ContentOperation.Read);
        if (Permits(permission, target))
        {
            foreach (var grant in grants.Where(grant => grant.Constraints.RowRule is null && grant.AppliesInSomeLocale(permission, target)))
            {
                if (grant.Constraints.Locales is not { } limited)
                {
                    return null;
                }

                locales.UnionWith(limited);
            }
        }

        return locales;
    }

    // Null when every field is readable. A response has one set of fields for all its rows, and rows are the union of
    // the grants, so a list that holds only on some rows cannot count on the others: a field is readable when a grant
    // with no row rule allows it, or when every applying grant does. This fails closed until there is a per-row
    // projection. The same answer serves select, filter, sort and population.
    public IReadOnlySet<string>? ReadableFieldsOf(SchemaType type, AccessTarget target)
    {
        if (IsSystem)
        {
            return null;
        }

        var asked = new Asked(type, ContentOperation.Read, target);
        if (!_readableFields.TryGetValue(asked, out var fields))
        {
            fields = ReadableFields(type, target);
            if (limit is not null)
            {
                fields = Both(fields, limit.ReadableFieldsOf(type, target), StringComparer.Ordinal);
            }

            _readableFields[asked] = fields;
        }

        return fields;
    }

    private HashSet<string>? ReadableFields(SchemaType type, AccessTarget target)
    {
        var applying = GrantsOf(type, ContentOperation.Read, target);
        if (applying.Count == 0)
        {
            return new HashSet<string>();
        }

        HashSet<string> withoutRule = new(StringComparer.Ordinal);
        HashSet<string>? inEvery = null;
        foreach (var constraints in applying.Select(grant => grant.Constraints))
        {
            if (constraints.Fields is null)
            {
                if (constraints.RowRule is null)
                {
                    return null;
                }

                continue;
            }

            if (constraints.RowRule is null)
            {
                withoutRule.UnionWith(constraints.Fields);
            }

            inEvery ??= new HashSet<string>(constraints.Fields, StringComparer.Ordinal);
            inEvery.IntersectWith(constraints.Fields);
        }

        if (inEvery is null)
        {
            return null;
        }

        withoutRule.UnionWith(inEvery);
        return withoutRule;
    }

    // An allow-list is about the fields of the type. System fields are the same for every type, and only the two that
    // identify a person, which exist for row rules, and the pending schedules are closed: they are outside the Delivery
    // response shape.
    public bool CanReadField(SchemaType type, string field, AccessTarget target)
    {
        if (!Allows(type, ContentOperation.Read, target))
        {
            return false;
        }

        if (SystemField.Find(field) is not null)
        {
            return CanManage || !SystemField.OnlyForManagers(field);
        }

        return ReadableFieldsOf(type, target) is not { } fields || fields.Contains(field);
    }

    // Null when the operation reaches every row: a grant with no rule does. Rules of several grants are a union. A rule
    // this version does not have adds no rows, which is the same as what an unknown constraint does: never widen. One
    // answer is one instance for the request, since the query compiler recognises the rule in a filter by reference.
    public ContentFilter? RowRuleOf(SchemaType type, ContentOperation operation, AccessTarget target)
    {
        if (IsSystem)
        {
            return null;
        }

        var asked = new Asked(type, operation, target);
        if (!_rowRules.TryGetValue(asked, out var rule))
        {
            rule = OnlyBoundEntry(RowRuleOfGrants(type, GrantsOf(type, operation, target)));
            if (limit is not null)
            {
                rule = Both(rule, limit.RowRuleOf(type, operation, target));
            }

            _rowRules[asked] = rule;
        }

        return rule;
    }

    // No grant, whether the scopes or a binding left none or none applies, is no rows.
    private ContentFilter? RowRuleOfGrants(SchemaType type, IReadOnlyList<EffectiveGrant> applying)
    {
        SortedSet<string> names = new(StringComparer.Ordinal);
        foreach (var grant in applying)
        {
            if (grant.Constraints.RowRule is not { } name)
            {
                return null;
            }

            names.Add(name);
        }

        List<ContentFilter> filters = [];
        foreach (var name in names)
        {
            if (RuleFilter(name, type) is { } filter)
            {
                filters.Add(filter);
            }
        }

        return filters.Count switch
        {
            0 => RowRule.NoRows,
            1 => filters[0],
            _ => new Or(filters),
        };
    }

    // A principal bound to one entry reaches no other row, whatever its grants' rules let through.
    private ContentFilter? OnlyBoundEntry(ContentFilter? rule)
    {
        if (_binding.Entry is not { } entry || ReferenceEquals(rule, RowRule.NoRows))
        {
            return rule;
        }

        var only = entry == Guid.Empty ? RowRule.NoRows : new FieldFilter("id", FilterOperator.Equal, entry);
        return rule is null ? only : new And(rule, only);
    }

    // The rows both rules let through; null is every row.
    private static ContentFilter? Both(ContentFilter? own, ContentFilter? other) =>
        own is null ? other
        : other is null ? own
        : ReferenceEquals(own, RowRule.NoRows) || ReferenceEquals(other, RowRule.NoRows) ? RowRule.NoRows
        : new And(own, other);

    // What both sets hold; null is everything.
    private static HashSet<string>? Both(IReadOnlySet<string>? own, IReadOnlySet<string>? other, StringComparer comparer)
    {
        if (own is null || other is null)
        {
            return (own ?? other) is { } only ? new HashSet<string>(only, comparer) : null;
        }

        HashSet<string> both = new(own, comparer);
        both.IntersectWith(other);
        return both;
    }

    // One rule for this operation, or null when it can match no row.
    public ContentFilter? RuleFilter(string name, SchemaType type) =>
        rules.Find(name, type.Name)?.For(RuleContext) is { } filter && !ReferenceEquals(filter, RowRule.NoRows) ? filter : null;

    private OperationContext RuleContext => _ruleContext ??= context with { Principal = context.Principal.InRowRule(groups ?? []) };

    private bool Permits(string permission, AccessTarget target) => ScopeAllows(permission) && _binding.Allows(permission, target);

    private bool ScopeAllows(string permission) => CanManage || IsContentRead(permission);

    private static bool IsContentRead(string permission) =>
        permission.StartsWith(FluentCMS.Authorization.Permission.ContentPrefix + ".", StringComparison.Ordinal)
        && permission.EndsWith("." + CorePermissions.OperationName(ContentOperation.Read), StringComparison.Ordinal);

    // What the content answers depend on: the type's name and scope, and the target's site and locale. The row locale and
    // the entry's locales are asked about per grant by the callers that know the entry.
    private readonly record struct Asked(string Type, ContentScope Scope, ContentOperation Operation, SiteId? Site, string? Locale)
    {
        public Asked(SchemaType type, ContentOperation operation, AccessTarget target)
            : this(type.Name, type.Scope, operation, target.Site, target.Locale)
        {
        }
    }
}

// What one write may touch, decided per grant against the entry. Null fields means every field.
internal sealed record WritableFields(bool Allowed, IReadOnlySet<string>? Fields)
{
    public static readonly WritableFields None = new(false, null);

    public static readonly WritableFields All = new(true, null);

    public bool Includes(string field) => Allowed && (Fields is null || Fields.Contains(field));

    // What both let a write touch.
    public WritableFields And(WritableFields other) =>
        !Allowed || !other.Allowed ? None
        : Fields is null ? other
        : other.Fields is null ? this
        : new WritableFields(true, Fields.Intersect(other.Fields, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
}
