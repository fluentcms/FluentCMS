using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using FluentCMS.Admin.Plugins;

namespace FluentCMS.Admin.Fields;

/// <summary>
/// The editors of the field types, by field type, which a generated form looks up for each field. The admin registers the
/// editors of the core field types, and the editors of an admin half that is not loaded yet are added with <c>AddLazy</c>
/// and found with <c>FindAsync</c>, which loads the half; a field type without an editor shows its JSON read-only. A half
/// may provide an editor for a core field type, and the core editor is used where the half may not be. Where two halves of
/// the app provide an editor for one field type, a site uses the one of the first half by name whose plugin is enabled in it.
/// </summary>
public sealed class FieldEditorRegistry
{
    private readonly ConcurrentDictionary<string, FieldEditorRegistration> _editors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, LazyFieldComponent> _lazy = new(StringComparer.Ordinal);

    // The first lazy editor of a type that a later one replaced, such as the admin's own rich text editor, which loads lazily
    // too: the fallback of the later one, as an editor registered with Add is.
    private readonly ConcurrentDictionary<string, LazyFieldComponent> _firstLazy = new(StringComparer.Ordinal);

    // The editors of the app's admin halves, which the admin declares apart from AddLazy, so that the core editors stay their
    // fallback whatever the order they are registered in.
    private readonly HalfComponents<LazyFieldComponent> _halves = new(lazy => lazy.Available);

    /// <summary>Registers the editor of a field type, in place of one registered before.</summary>
    /// <typeparam name="TEditor">The editor.</typeparam>
    /// <param name="fieldType">The field type, as the schema names it, such as <c>text</c> or a plugin's <c>media</c>.</param>
    public void Add<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TEditor>(string fieldType)
        where TEditor : FieldEditorBase
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        _lazy.TryRemove(fieldType, out _);
        _firstLazy.TryRemove(fieldType, out _);
        _editors[fieldType] = new FieldEditorRegistration(fieldType, typeof(TEditor));
    }

    /// <summary>
    /// Registers the editor of a field type that an admin half provides, in place of one registered before. An editor
    /// registered with <c>Add</c>, as the admin's of a core field type, stays as the fallback: the type has it while
    /// <paramref name="isAvailable"/> answers <see langword="false"/>, as when the half's plugin is disabled in the site, and
    /// while the half is not loaded or failed to load. So does the first editor registered with <c>AddLazy</c>, as the admin's
    /// rich text editor, which loads lazily. A type with no such editor has none then.
    /// </summary>
    /// <param name="fieldType">The field type, as the schema names it.</param>
    /// <param name="isAvailable">Whether the half may be used now.</param>
    /// <param name="load">Loads the half and answers the editor, a <see cref="FieldEditorBase"/>.</param>
    public void AddLazy(string fieldType, Func<bool> isAvailable, Func<CancellationToken, Task<Type>> load)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldType);
        ArgumentNullException.ThrowIfNull(isAvailable);
        ArgumentNullException.ThrowIfNull(load);
        var added = new LazyFieldComponent(isAvailable, load, typeof(FieldEditorBase));
        _lazy.AddOrUpdate(fieldType, added, (_, earlier) =>
        {
            _firstLazy.TryAdd(fieldType, earlier);
            return added;
        });
    }

    // The editor of a half of the app's catalog, in the order of the halves' names.
    internal void AddHalf(string half, string fieldType, Func<bool> isAvailable, Func<CancellationToken, Task<Type>> load) =>
        _halves.Add(fieldType, half, new LazyFieldComponent(isAvailable, load, typeof(FieldEditorBase)));

    /// <summary>
    /// Finds the editor of a field type: an admin half's once <c>FindAsync</c> has loaded it and while the half may be used,
    /// else the last one registered with <c>AddLazy</c> once loaded, else the first one registered with <c>AddLazy</c> once
    /// loaded, else the one registered with <c>Add</c>.
    /// </summary>
    /// <param name="fieldType">The field type.</param>
    /// <returns>The registration, or <see langword="null"/> when the type has no editor now.</returns>
    public FieldEditorRegistration? Find(string fieldType)
    {
        ArgumentNullException.ThrowIfNull(fieldType);
        foreach (var lazy in Lazies(fieldType))
        {
            if (lazy.Loaded(out var editor))
            {
                return new FieldEditorRegistration(fieldType, editor);
            }
        }

        return _editors.GetValueOrDefault(fieldType);
    }

    /// <summary>
    /// Finds the editor of a field type, and loads the admin half that provides it first when it is not loaded. Where the half
    /// may not be used or fails to load, the editor registered with <c>AddLazy</c> for the type, or the first one if another
    /// replaced it, is loaded in its place. It throws when the half fails to load, after loading the fallback.
    /// </summary>
    /// <param name="fieldType">The field type.</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    /// <returns>The registration as <c>Find</c> answers it then, or <see langword="null"/> when the type has no editor now.</returns>
    /// <exception cref="Exception">
    /// The half failed to load, the exception of its load also when the fallback failed too; <c>Find</c> then answers the
    /// fallback, or the editor registered with <c>Add</c>.
    /// </exception>
    public async ValueTask<FieldEditorRegistration?> FindAsync(string fieldType, CancellationToken cancellationToken = default)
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
        return Find(fieldType);
    }

    // The lazy editors of a type, the one that counts first.
    private IEnumerable<LazyFieldComponent> Lazies(string fieldType)
    {
        if (_halves.Current(fieldType) is { } half)
        {
            yield return half;
        }

        if (_lazy.TryGetValue(fieldType, out var lazy))
        {
            yield return lazy;
        }

        if (_firstLazy.TryGetValue(fieldType, out var first))
        {
            yield return first;
        }
    }
}

/// <summary>The editor of one field type in a <see cref="FieldEditorRegistry"/>.</summary>
public sealed class FieldEditorRegistration
{
    internal FieldEditorRegistration(string fieldType, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type editor)
    {
        FieldType = fieldType;
        Editor = editor;
    }

    /// <summary>Gets the field type.</summary>
    public string FieldType { get; }

    /// <summary>Gets the editor, a <see cref="FieldEditorBase"/>.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    public Type Editor { get; }
}
