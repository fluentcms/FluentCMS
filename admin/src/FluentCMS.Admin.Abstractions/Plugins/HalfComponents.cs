using System.Collections.Concurrent;

namespace FluentCMS.Admin.Plugins;

// What the admin halves give for one key, such as the editor of a field type, in the order of the halves' names. In a site
// the first of them whose half may be used counts, so two halves that give the same key are chosen the same way whatever
// the order they are registered in.
internal sealed class HalfComponents<T>(Func<T, bool> isAvailable)
    where T : class
{
    private readonly ConcurrentDictionary<string, (string Half, T Component)[]> _byKey = new(StringComparer.Ordinal);

    // In place of what the same half gave for the key before.
    public void Add(string key, string half, T component) =>
        _byKey.AddOrUpdate(key, _ => [(half, component)], (_, earlier) =>
        [
            .. earlier.Where(entry => !string.Equals(entry.Half, half, StringComparison.Ordinal)).Append((Half: half, Component: component)).OrderBy(entry => entry.Half, StringComparer.Ordinal),
        ]);

    public T? Current(string key) =>
        _byKey.TryGetValue(key, out var entries) ? entries.FirstOrDefault(entry => isAvailable(entry.Component)).Component : null;
}

// The field types that more than one half gives an editor, or a cell, for, with those halves by name.
internal static class HalfConflicts
{
    public static IReadOnlyList<(string FieldType, IReadOnlyList<string> Halves)> Of(IEnumerable<AdminPluginManifest> halves, Func<AdminPluginManifest, IEnumerable<AdminManifestFieldComponent>> components) =>
    [
        .. halves
            .SelectMany(half => components(half).Select(component => component.FieldType).Distinct(StringComparer.Ordinal).Select(fieldType => (fieldType, half.Name)))
            .GroupBy(entry => entry.fieldType, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (group.Key, (IReadOnlyList<string>)[.. group.Select(entry => entry.Name).Order(StringComparer.Ordinal)])),
    ];
}
