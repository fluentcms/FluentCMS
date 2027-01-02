using System.Linq.Expressions;
using FluentCMS.Content;
using FluentCMS.Core.ProseMirror;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace FluentCMS.Core.Content.Query;

// What a comparison with an indexed text makes of the rows that hold only the beginning of a longer one, where that can equal
// a short text (SQL Server). Data always tells, but then every entry is read; the others leave it out, and the query finds
// nothing while such a row is there. NoneEqualOfFew looks for it among the cut rows, NoneEqual among those with the text.
internal enum CutTexts
{
    ByData,
    NoneThere,
    NoneEqual,
    NoneEqualOfFew,
}

// What one compilation shares: the state, locale and site every joined row must have, and the errors found so far.
internal sealed class QueryScope(CmsDbContext context, SchemaModel schema, IJsonSqlDialect dialect, IContentQueryAccess access, ContentQueryOptions options, short state, string locale, SiteId? site, bool reachesTrash = false, bool management = false, IndexState? indexes = null)
{
    private const int MaxAsked = 17;

    private Tally _tally = new();
    private QueryScope? _targets;

    // Where the targets of relations, and the entry links of rich text, are read and populated at every level: this scope,
    // or for a preview token one of published rows as its minter reads them, which has the errors and the count of
    // populated entries of this one, so that the caps hold for the whole read.
    public QueryScope Targets => _targets ??= access.PublishedTargets is { } published
        ? new QueryScope(context, schema, dialect, published, options, ContentState.Published, locale, site, reachesTrash, indexes: indexes) { _tally = _tally, Links = Links, Budget = Budget }
        : this;

    // The same read by data alone, for a rule compiled while the query runs, when it is too late for ContentQueryEngine to ask
    // whether the index rows still hold.
    public QueryScope ByData => indexes is null
        ? this
        : new(context, schema, dialect, access, options, state, locale, site, reachesTrash, management) { _tally = _tally, Links = Links, Budget = Budget, _namesLocale = _namesLocale };

    // What the request has populated, in this read and in the other locales it reads.
    public PopulateBudget Budget { get; init; } = new();

    // What a read drops from stored rich text (RichTextLinks).
    public SafeUrl Links { get; init; } = SafeUrl.Default;

    public CmsDbContext Context => context;

    public SchemaModel Schema => schema;

    public IJsonSqlDialect Dialect => dialect;

    public IContentQueryAccess Access => access;

    public ContentQueryOptions Options => options;

    public short State => state;

    public string Locale => locale;

    public SiteId? Site => site;

    // The query filter on Document is off for the whole query, because EF cannot turn it off for the root alone. The trash
    // is the root's; every row reached through a relation says explicitly that it is not in it.
    public bool ReachesTrash => reachesTrash;

    // Whether the read answers the Management shape, with the pending schedules of each entry (ManagementShape).
    public bool Management => management;

    public QueryPaths Paths { get; } = new(schema, access, management);

    // The same read of another locale, as the principal reads that one, with the errors and the populate count of this one.
    // What it refuses names that locale, unless this read refused the same already.
    public QueryScope InLocale(string other, IContentQueryAccess otherAccess) =>
        new(context, schema, dialect, otherAccess, options, state, other, site, reachesTrash, management, indexes) { _tally = _tally, Links = Links, Budget = Budget, _namesLocale = true };

    private bool _namesLocale;

    public IQueryable<QueryRow> Rows(SchemaType type, bool trashedRoot = false) => Rows(type, QueryRows.Of(context, type, state, locale), trashedRoot);

    // The rows of a localized type in any of these locales, an entry once for each locale it has.
    public IQueryable<QueryRow> Rows(SchemaType type, IReadOnlyList<string> locales) => Rows(type, QueryRows.Of(context, type, state, locales), trashedRoot: false);

    // Whether the index rows of a field answer for data here. A read across sites has none to look under.
    public IndexedField? Indexed(SchemaType type, StoredField stored)
    {
        if ((site is null && type.Scope != ContentScope.Global) || IndexedFields.Find(schema, type, stored) is not { } field || indexes?.Holds(type, field.IndexForm) != true)
        {
            return null;
        }

        _tally.UsesIndex = true;
        return field;
    }

    // Whether any part of the query so far goes by the index rows.
    public bool UsesIndex => _tally.UsesIndex;

    // Whether what this instance knows of the index rows still holds, when the query goes by them.
    public async Task<bool> KnowsIndexAsync(CancellationToken cancellationToken) => !UsesIndex || await indexes!.IsLatestAsync(context, cancellationToken);

    public CutTexts CutTexts
    {
        get => _tally.CutTexts;
        init => _tally.CutTexts = value;
    }

    // One of the comparisons that a cut row can meet without its text being equal. Those of one field are kept as one, since a
    // filter may have many.
    public void AddComparison(SchemaType type, IndexedField field, Expression<Func<EntryIndexRow, bool>> equal)
    {
        var key = (type.Name, field.Key, state, field.Stored.Localized ? locale : "");
        if (_tally.Comparisons.TryGetValue(key, out var known))
        {
            var row = known.Equal.Parameters[0];
            equal = Expression.Lambda<Func<EntryIndexRow, bool>>(Expression.OrElse(known.Equal.Body, ReplacingExpressionVisitor.Replace(equal.Parameters[0], row, equal.Body)), row);
        }

        _tally.Comparisons[key] = new(AllIndexRows(type, field).Where(row => row.HasValue == EF.Constant((short)1)), CutRows(type, field), equal);
    }

    // The cut rows whose presence makes the query wrong as it is compiled, or null when none can.
    public IQueryable<Guid>? CutRowsInTheWay() => _tally.CutTexts == CutTexts.ByData || _tally.Comparisons.Count == 0
        ? null
        : EachComparison(item => _tally.CutTexts switch
        {
            CutTexts.NoneThere => item.Cut.Select(row => row.DocumentId),
            CutTexts.NoneEqual => item.Cut.Where(row => row.TextValue != null).Where(item.Equal).Select(row => row.DocumentId),
            _ => EqualOfFew(item),
        });

    // Whether a cut text equals an operand, as far as MaxAsked rows tell: null when there are more both of the rows with the
    // text and of the cut ones of one field. IsFew says that it took the cut ones to know.
    public async Task<(bool? IsEqual, bool IsFew)> FindEqualCutTextAsync(CancellationToken cancellationToken)
    {
        var numbers = await EachComparison(item => item.All.Where(row => row.TextValue != null).Where(item.Equal).Select(row => row.NumberValue)).Take(MaxAsked).ToListAsync(cancellationToken);
        if (numbers.Exists(number => number is not null))
        {
            return (true, false);
        }

        if (numbers.Count < MaxAsked)
        {
            return (false, false);
        }

        // Twice the place of the comparison, and one more when the text is equal.
        var asked = await _tally.Comparisons.Values.Select((item, place) => FirstCut(item, MaxAsked).Select(Marked(item, 2 * place))).Aggregate((all, one) => all.Concat(one)).ToListAsync(cancellationToken);
        return asked.Exists(mark => mark % 2 == 1) ? (true, false) : asked.CountBy(mark => mark).All(one => one.Value < MaxAsked) ? (false, true) : (null, false);

        static Expression<Func<EntryIndexRow, int>> Marked(Comparison item, int mark) =>
            Expression.Lambda<Func<EntryIndexRow, int>>(Expression.Condition(item.Equal.Body, Expression.Constant(mark + 1), Expression.Constant(mark)), item.Equal.Parameters);
    }

    // Goes from the marks to the texts, however many rows have the text: the index of the texts does not have the mark. A cut
    // row more than was seen counts as equal. The text is an expression, or SQL Server would seek it all the same.
    private static IQueryable<Guid> EqualOfFew(Comparison item)
    {
        var row = item.Equal.Parameters[0];
        Expression<Func<EntryIndexRow, string>> text = row => row.TextValue + "";
        var asExpression = ReplacingExpressionVisitor.Replace(text.Parameters[0], row, text.Body);
        var equal = Expression.Lambda<Func<EntryIndexRow, bool>>(new TextReplacer(asExpression).Visit(item.Equal.Body), row);
        return FirstCut(item, MaxAsked - 1).Where(equal).Select(one => one.DocumentId)
            .Concat(InOrder(item.Cut).Skip(MaxAsked - 1).Select(one => one.DocumentId));
    }

    // Found by their number alone and then read by their key, since SQL Server expects many of them, and would read the whole
    // table for their texts.
    private static IQueryable<EntryIndexRow> FirstCut(Comparison item, int count) =>
        InOrder(item.Cut).Take(count).Join(item.All, one => one.DocumentId, one => one.DocumentId, (_, one) => one);

    private static IOrderedQueryable<EntryIndexRow> InOrder(IQueryable<EntryIndexRow> cut) => cut.OrderBy(row => row.NumberValue).ThenBy(row => row.DocumentId);

    private IQueryable<T> EachComparison<T>(Func<Comparison, IQueryable<T>> rows) => _tally.Comparisons.Values.Select(rows).Aggregate((all, one) => all.Concat(one));

    private sealed class TextReplacer(Expression text) : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node) =>
            node.Member.DeclaringType == typeof(EntryIndexRow) && node.Member.Name == nameof(EntryIndexRow.TextValue) ? text : base.VisitMember(node);
    }

    // The index rows of the text field here that hold the beginning of a longer text, by their number alone: asked for a text
    // too, which the index of the numbers does not have, SQL Server may read the whole table.
    public IQueryable<EntryIndexRow> CutRows(SchemaType type, IndexedField field) =>
        AllIndexRows(type, field).Where(row => row.HasValue == EF.Constant((short)1) && row.NumberValue != null);

    // The index rows of the field in this state, locale and site. The state is inlined and the value is said to be there, or
    // no provider serves it from the partial index of its column.
    public IQueryable<EntryIndexRow> IndexRows(SchemaType type, IndexedField field)
    {
        var rows = AllIndexRows(type, field);
        return field.IsText ? rows.Where(row => row.TextValue != null) : rows.Where(row => row.NumberValue != null);
    }

    private IQueryable<EntryIndexRow> AllIndexRows(SchemaType type, IndexedField field)
    {
        var typeName = type.Name;
        var key = field.Key;
        var siteId = type.Scope == ContentScope.Global ? Guid.Empty : site!.Value.Value;
        var fieldLocale = field.Stored.Localized ? locale : "";
        return context.Set<EntryIndexRow>().Where(row => row.Type == typeName && row.Field == key && row.SiteId == siteId && row.Locale == fieldLocale && row.State == EF.Constant(state));
    }

    // A site's query reads that site's entries on every level. Global entries belong to no site, and any site may read them.
    private IQueryable<QueryRow> Rows(SchemaType type, IQueryable<QueryRow> rows, bool trashedRoot)
    {
        if (trashedRoot)
        {
            rows = rows.Where(row => row.Document.DeletedAt != null);
        }
        else if (reachesTrash)
        {
            rows = rows.Where(row => row.Document.DeletedAt == null);
        }

        if (site is not { } only || type.Scope != ContentScope.Site)
        {
            return rows;
        }

        var row = Expression.Parameter(typeof(QueryRow), "row");
        var siteType = type.Storage == SchemaStorage.Document ? typeof(Guid?) : typeof(Guid);
        Expression inSite = Expression.Equal(QueryExpressions.Column(Expression.Property(row, nameof(QueryRow.Shared)), StorageNames.SiteId, siteType), QueryExpressions.Bind(only.Value, siteType));
        if (type.Localized)
        {
            // The locale row repeats site_id, and the unique index of a localized field leads with it: without this the
            // lookup scans that index instead of seeking in it.
            inSite = Expression.AndAlso(inSite, Expression.Equal(QueryExpressions.Column(Expression.Property(row, nameof(QueryRow.Localized)), StorageNames.SiteId, siteType), QueryExpressions.Bind(only.Value, siteType)));
        }

        return rows.Where(Expression.Lambda<Func<QueryRow, bool>>(inSite, row));
    }

    public void Report(string path, string code, string message)
    {
        if (_namesLocale)
        {
            if (_tally.Errors.Any(error => error.Path == path && error.Code == code))
            {
                return;
            }

            message = $"{message} This holds in the locale '{locale}', which a list of every locale reads too.";
        }

        ValidationError error = new(path, code, message);
        if (!_tally.Errors.Contains(error))
        {
            _tally.Errors.Add(error);
        }
    }

    // Whether a query in this state and locale may read the rows of a type it reaches through a relation.
    public bool CanEnter(SchemaType target, bool trusted = false)
    {
        var allowed = true;
        if (state == ContentState.Draft && !trusted && !access.CanReadDraft(target))
        {
            Report("status", QueryErrorCodes.DraftNotAllowed, $"Reading drafts of {target.Name} is not allowed.");
            allowed = false;
        }

        if (target.Localized && locale.Length == 0)
        {
            Report("locale", QueryErrorCodes.InvalidParameter, $"Reading {target.Name} through a relation needs one locale.");
            allowed = false;
        }

        return allowed;
    }

    public void CountPopulated(int entries)
    {
        Budget.Populated += entries;
        if (Budget.Populated > options.MaxPopulatedEntries)
        {
            Report("populate", QueryErrorCodes.LimitExceeded, $"The query inlines more than the {options.MaxPopulatedEntries} related entries allowed.");
            ThrowIfInvalid();
        }
    }

    public void ThrowIfInvalid()
    {
        if (_tally.Errors.Count > 0)
        {
            throw new ValidationException(_tally.Errors);
        }
    }

    // The index rows of a compared field, those that are cut, and the condition of the comparison.
    private sealed record Comparison(IQueryable<EntryIndexRow> All, IQueryable<EntryIndexRow> Cut, Expression<Func<EntryIndexRow, bool>> Equal);

    private sealed class Tally
    {
        public List<ValidationError> Errors { get; } = [];

        public Dictionary<(string Type, string Field, short State, string Locale), Comparison> Comparisons { get; } = [];

        public bool UsesIndex { get; set; }

        public CutTexts CutTexts { get; set; }
    }
}
