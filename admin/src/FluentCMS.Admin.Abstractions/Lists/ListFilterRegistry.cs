using FluentCMS.Admin.Api;
using FluentCMS.Admin.Plugins;

namespace FluentCMS.Admin.Lists;

/// <summary>
/// The filters the generated lists offer, by field type: the operators of the query model each type takes in the admin, and
/// the operand they compare with. The core field types are in it from the start; an admin half names the operators of its
/// own field types with <c>Add</c> when it is loaded, which <c>FindAsync</c> does for a type added with <c>AddLazy</c>. A
/// field type that is in neither is offered no filter. The operators a half names while it is configured count only in a
/// site where the half's plugin is enabled, and where two halves name them for one field type, the first half by name whose
/// plugin is enabled counts.
/// </summary>
public sealed class ListFilterRegistry
{
    private readonly Dictionary<string, (Func<bool> IsAvailable, Func<CancellationToken, Task> Load)> _lazy = new(StringComparer.Ordinal);

    // What a field that holds a list takes: whether it holds a value, or any of some values.
    private static readonly FilterOperator[] ListOperators = [FilterOperator.Contains, FilterOperator.In, FilterOperator.NotIn, FilterOperator.IsNull, FilterOperator.IsNotNull];

    private readonly Dictionary<string, (ListFilterDefinition One, ListFilterDefinition? List)> _filters = new(StringComparer.Ordinal);

    // The core field types' filters, which a core type keeps where an admin half that names its own may not be used.
    private readonly Dictionary<string, (ListFilterDefinition One, ListFilterDefinition? List)> _core;

    // What the app's admin halves name while the admin configures them, which counts only where the half may be used.
    private readonly HalfComponents<HalfFilter> _halves = new(filter => filter.IsAvailable());

    private (string Half, Func<bool> IsAvailable)? _configuring;

    /// <summary>Initializes a registry that holds the filters of the core field types.</summary>
    public ListFilterRegistry()
    {
        FilterOperator[] text = [FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.In, FilterOperator.NotIn, FilterOperator.IsNull, FilterOperator.IsNotNull];
        FilterOperator[] number = [FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.LessThan, FilterOperator.LessThanOrEqual, FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual, FilterOperator.Between, FilterOperator.In, FilterOperator.NotIn, FilterOperator.IsNull, FilterOperator.IsNotNull];
        FilterOperator[] range = [FilterOperator.LessThan, FilterOperator.LessThanOrEqual, FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual, FilterOperator.Between, FilterOperator.IsNull, FilterOperator.IsNotNull];
        FilterOperator[] presence = [FilterOperator.IsNull, FilterOperator.IsNotNull];

        foreach (var type in new[] { "text", "email", "url", "slug" })
        {
            Add(type, FilterOperand.Text, text);
        }

        Add("longText", FilterOperand.Text, FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.IsNull, FilterOperator.IsNotNull);
        Add("richText", FilterOperand.Text, presence);
        Add("json", FilterOperand.Text, presence);
        Add("integer", FilterOperand.WholeNumber, number);
        Add("decimal", FilterOperand.DecimalNumber, number);
        Add("date", FilterOperand.Date, [FilterOperator.Equal, FilterOperator.NotEqual, .. range]);
        Add("dateTime", FilterOperand.DateTime, range);
        Add("boolean", FilterOperand.Boolean, FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.IsNull, FilterOperator.IsNotNull);
        Add("select", FilterOperand.Option, [FilterOperator.Equal, FilterOperator.NotEqual, FilterOperator.In, FilterOperator.NotIn, FilterOperator.IsNull, FilterOperator.IsNotNull], ListOperators);
        FilterOperator[] relation = [FilterOperator.Equal, FilterOperator.In, FilterOperator.IsNull, FilterOperator.IsNotNull];
        Add("relation", FilterOperand.Id, relation, relation);
        Add("blocks", FilterOperand.Option, FilterOperator.HasBlock, FilterOperator.IsNull, FilterOperator.IsNotNull);
        _core = new(_filters, StringComparer.Ordinal);
    }

    /// <summary>
    /// Names the operators of a field type, in place of those named before. A field of the type that holds a list is offered
    /// those of them that test its members: <c>contains</c>, <c>in</c>, <c>nin</c> and the null tests.
    /// </summary>
    /// <param name="fieldType">The field type, as <see cref="SchemaFieldDescription.Type"/> names it.</param>
    /// <param name="operand">What the operators compare with.</param>
    /// <param name="operators">The operators, in the order a filter offers them; the server must take each of them.</param>
    public void Add(string fieldType, FilterOperand operand, params IEnumerable<FilterOperator> operators)
    {
        ArgumentNullException.ThrowIfNull(operators);
        var named = operators.ToArray();
        Add(fieldType, operand, named, ListOperators.Where(named.Contains));
    }

    /// <summary>Names the operators of a field type, and those of a field of the type that holds a list, in place of those named before.</summary>
    /// <param name="fieldType">The field type, as <see cref="SchemaFieldDescription.Type"/> names it.</param>
    /// <param name="operand">What the operators compare with.</param>
    /// <param name="operators">The operators of a field that holds one value, in the order a filter offers them.</param>
    /// <param name="listOperators">The operators of a field that holds a list; none when such a field is offered no filter.</param>
    public void Add(string fieldType, FilterOperand operand, IEnumerable<FilterOperator> operators, IEnumerable<FilterOperator> listOperators)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        ArgumentNullException.ThrowIfNull(operators);
        ArgumentNullException.ThrowIfNull(listOperators);
        var one = operators.Distinct().ToArray();
        if (one.Length == 0)
        {
            throw new ArgumentException("A filter needs at least one operator.", nameof(operators));
        }

        var list = listOperators.Distinct().ToArray();
        var filter = (new ListFilterDefinition(fieldType, operand, one), list.Length == 0 ? null : new ListFilterDefinition(fieldType, operand, list));
        if (_configuring is { } half)
        {
            _halves.Add(fieldType, half.Half, new HalfFilter(half.IsAvailable, filter));
        }
        else
        {
            _filters[fieldType] = filter;
        }
    }

    // While the admin runs the Configure of a half, so that what the half names counts only where it may be used. A half
    // that keeps the registry and names operators later names them for every site.
    internal IDisposable Configuring(string half, Func<bool> isAvailable)
    {
        _configuring = (half, isAvailable);
        return new EndConfiguring(this);
    }

    /// <summary>
    /// Declares a field type whose operators an admin half names with <c>Add</c> when it is loaded. While
    /// <paramref name="isAvailable"/> answers <see langword="false"/>, as when the half's plugin is disabled in the site,
    /// the type is offered no filter, or the core one for a core field type.
    /// </summary>
    /// <param name="fieldType">The field type, as <see cref="SchemaFieldDescription.Type"/> names it.</param>
    /// <param name="isAvailable">Whether the half may be used now.</param>
    /// <param name="load">Loads the half, once loaded a call that does nothing.</param>
    public void AddLazy(string fieldType, Func<bool> isAvailable, Func<CancellationToken, Task> load)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        ArgumentNullException.ThrowIfNull(isAvailable);
        ArgumentNullException.ThrowIfNull(load);
        _lazy[fieldType] = (isAvailable, load);
    }

    /// <summary>
    /// The filter a list offers on a field: the one of its type, which a field that holds a list narrows to the operators
    /// that test its members. A hidden field has none, nor does one whose type names no operators, nor one of an admin
    /// half's type before <c>FindAsync</c> has loaded the half.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns>The filter, or <see langword="null"/> when the field is offered none.</returns>
    public ListFilterDefinition? Find(SchemaFieldDescription field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.Hidden)
        {
            return null;
        }

        var named = _lazy.TryGetValue(field.Type, out var lazy) && !lazy.IsAvailable() ? _core : _filters;
        if (_halves.Current(field.Type) is { } half)
        {
            return field.Multiple ? half.Filter.List : half.Filter.One;
        }

        if (!named.TryGetValue(field.Type, out var filter))
        {
            return null;
        }

        return field.Multiple ? filter.List : filter.One;
    }

    /// <summary>The filter a list offers on a field, as <c>Find</c> answers it once the admin half of its type is loaded.</summary>
    /// <param name="field">The field.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>The filter, or <see langword="null"/> when the field is offered none.</returns>
    public async ValueTask<ListFilterDefinition?> FindAsync(SchemaFieldDescription field, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!field.Hidden && _lazy.TryGetValue(field.Type, out var lazy) && lazy.IsAvailable())
        {
            await lazy.Load(cancellationToken);
        }

        return Find(field);
    }

    private sealed record HalfFilter(Func<bool> IsAvailable, (ListFilterDefinition One, ListFilterDefinition? List) Filter);

    private sealed class EndConfiguring(ListFilterRegistry filters) : IDisposable
    {
        public void Dispose() => filters._configuring = null;
    }
}

/// <summary>The filter of one field type in a <see cref="ListFilterRegistry"/>.</summary>
public sealed class ListFilterDefinition
{
    internal ListFilterDefinition(string fieldType, FilterOperand operand, IReadOnlyList<FilterOperator> operators)
    {
        FieldType = fieldType;
        Operand = operand;
        Operators = operators;
    }

    /// <summary>Gets the field type.</summary>
    public string FieldType { get; }

    /// <summary>Gets what the operators compare with.</summary>
    public FilterOperand Operand { get; }

    /// <summary>Gets the operators, in the order a filter offers them.</summary>
    public IReadOnlyList<FilterOperator> Operators { get; }
}
