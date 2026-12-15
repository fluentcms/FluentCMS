using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Plugins;

namespace FluentCMS.Admin.Lists;

/// <summary>
/// The list cells by field type, which the generated lists draw their columns with. A field type without a cell of its own
/// is shown by <see cref="TextListCell"/> when its value reads as text, and is offered as no column otherwise. The cells of
/// an admin half that is not loaded yet are added with <c>AddLazy</c> and found with <c>CellForAsync</c>, which loads the half.
/// Where two halves of the app provide a cell for one field type, a site uses the one of the first half by name whose plugin
/// is enabled in it.
/// </summary>
public sealed class ListCellRegistry
{
    private readonly Dictionary<string, Registration> _cells = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LazyFieldComponent> _lazy = new(StringComparer.Ordinal);
    private readonly HashSet<string> _populated = new(StringComparer.Ordinal);

    // The cells of the app's admin halves, which the admin declares apart from AddLazy, so that the core cells stay their
    // fallback whatever the order they are registered in.
    private readonly HalfComponents<HalfCell> _halves = new(cell => cell.Lazy.Available);

    /// <summary>Registers the cell of a field type, in place of the one before.</summary>
    /// <typeparam name="TCell">The cell component.</typeparam>
    /// <param name="fieldType">The field type, as <see cref="SchemaFieldDescription.Type"/> names it.</param>
    public void Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TCell>(string fieldType)
        where TCell : ListCellBase
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        _lazy.Remove(fieldType);
        _populated.Remove(fieldType);
        _cells[fieldType] = new Registration(typeof(TCell));
    }

    /// <summary>
    /// Registers the cell of a field type that an admin half provides, in place of the one before. A cell registered with
    /// <c>Add</c>, as the admin's of a core field type, stays as the fallback: the type has it while
    /// <paramref name="isAvailable"/> answers <see langword="false"/>, as when the half's plugin is disabled in the site, and
    /// while the half is not loaded or failed to load, or <see cref="TextListCell"/> for a type with no such cell.
    /// </summary>
    /// <param name="fieldType">The field type, as <see cref="SchemaFieldDescription.Type"/> names it.</param>
    /// <param name="isAvailable">Whether the half may be used now.</param>
    /// <param name="load">Loads the half and answers the cell, a <see cref="ListCellBase"/>.</param>
    /// <param name="populate">Whether a list reads the field populated for the cell (<c>ListCellAttribute.Populate</c>).</param>
    public void AddLazy(string fieldType, Func<bool> isAvailable, Func<CancellationToken, Task<Type>> load, bool populate = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        ArgumentNullException.ThrowIfNull(isAvailable);
        ArgumentNullException.ThrowIfNull(load);
        _lazy[fieldType] = new LazyFieldComponent(isAvailable, load, typeof(ListCellBase));
        if (populate)
        {
            _populated.Add(fieldType);
        }
        else
        {
            _populated.Remove(fieldType);
        }
    }

    // The cell of a half of the app's catalog, in the order of the halves' names.
    internal void AddHalf(string half, string fieldType, Func<bool> isAvailable, Func<CancellationToken, Task<Type>> load, bool populate) =>
        _halves.Add(fieldType, half, new HalfCell(new LazyFieldComponent(isAvailable, load, typeof(ListCellBase)), populate));

    /// <summary>
    /// Whether a list reads a field of the type populated: the half's cell asks for it and is loaded while its plugin is
    /// enabled, so the read-only text shown otherwise keeps the field as it is.
    /// </summary>
    /// <param name="fieldType">The field type.</param>
    /// <returns><see langword="true"/> when the field is read populated.</returns>
    public bool Populates(string fieldType)
    {
        if (fieldType is null)
        {
            return false;
        }

        if (_halves.Current(fieldType) is { } half && half.Lazy.Loaded(out _))
        {
            return half.Populate;
        }

        return _populated.Contains(fieldType) && _lazy.TryGetValue(fieldType, out var lazy) && lazy.Loaded(out _);
    }

    /// <summary>
    /// Whether a column can show the field: it is not hidden, and its type has a cell, which an admin half that may be used
    /// provides once loaded, or reads as text.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when a list may offer the field as a column.</returns>
    public bool Shows(SchemaFieldDescription field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return !field.Hidden && (_cells.ContainsKey(field.Type) || _halves.Current(field.Type) is not null
            || (_lazy.TryGetValue(field.Type, out var lazy) && lazy.Available) || TextListCell.Shows(field.Type));
    }

    /// <summary>
    /// The cell of a field type: the one of an admin half once <c>CellForAsync</c> has loaded it and while the half may be
    /// used, else the one registered for it with <c>Add</c>, else <see cref="TextListCell"/>.
    /// </summary>
    /// <param name="fieldType">The field type.</param>
    /// <returns>The component type of the cell.</returns>
    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    public Type CellFor(string fieldType)
    {
        if (fieldType is not null)
        {
            foreach (var lazy in Lazies(fieldType))
            {
                if (lazy.Loaded(out var cell))
                {
                    return cell;
                }
            }
        }

        return fieldType is not null && _cells.TryGetValue(fieldType, out var registration) ? registration.Cell : typeof(TextListCell);
    }

    /// <summary>
    /// The cell of a field type, as <c>CellFor</c> answers it once the admin half that provides it is loaded. It throws when
    /// the half fails to load, and <c>CellFor</c> then answers the fallback.
    /// </summary>
    /// <param name="fieldType">The field type.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>The component type of the cell.</returns>
    /// <exception cref="Exception">The half failed to load.</exception>
    public async ValueTask<Type> CellForAsync(string fieldType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fieldType);
        ExceptionDispatchInfo? failure = null;
        foreach (var lazy in Lazies(fieldType))
        {
            try
            {
                if (await lazy.LoadAsync(cancellationToken))
                {
                    break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failure ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        failure?.Throw();
        return CellFor(fieldType);
    }

    private IEnumerable<LazyFieldComponent> Lazies(string fieldType)
    {
        if (_halves.Current(fieldType) is { } half)
        {
            yield return half.Lazy;
        }

        if (_lazy.TryGetValue(fieldType, out var lazy))
        {
            yield return lazy;
        }
    }

    private sealed record HalfCell(LazyFieldComponent Lazy, bool Populate);

    private sealed record Registration(
        [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)][param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type Cell);
}
