namespace FluentCMS.Plugins.ContentTypes.Admin;

// A run of fields with the same tab and the same group; a null group is what stands in the tab before its groups.
public sealed record FormSection(string? Tab, string? Group, IReadOnlyList<FieldDraft> Fields)
{
    public string Id => $"{Tab}\u001f{Group}";
}

// What stands above the tabs, whose Tab is null, or one tab.
public sealed record FormPart(string? Tab, IReadOnlyList<FormSection> Sections)
{
    public IEnumerable<FieldDraft> Fields => Sections.SelectMany(section => section.Fields);

    public IEnumerable<string> Groups => Sections.Select(section => section.Group).OfType<string>();
}

// The parts of the entry form as core lays them out (ContentFormLayout): the fields without a tab first, then the tabs in the
// order of their first field, and in each the fields without a group before the groups. A tab and a group are only names on
// fields, so every change of the parts is a change of fields or of their order.
internal static class FormParts
{
    public static IReadOnlyList<FormPart> Of(IReadOnlyList<FieldDraft> fields)
    {
        List<FormPart> parts = [Part(null, [.. fields.Where(field => Tab(field) is null)])];
        parts.AddRange(fields.Where(field => Tab(field) is not null).GroupBy(Tab, StringComparer.Ordinal).Select(tab => Part(tab.Key, [.. tab])));
        return parts;
    }

    public static bool HasParts(IReadOnlyList<FieldDraft> fields) => fields.Any(field => Tab(field) is not null || Group(field) is not null);

    public static string? Tab(FieldDraft field) => string.IsNullOrWhiteSpace(field.Tab) ? null : field.Tab;

    public static string? Group(FieldDraft field) => string.IsNullOrWhiteSpace(field.Group) ? null : field.Group;

    // The section in its new order, in the places its fields had among all the fields.
    public static void Reorder(List<FieldDraft> fields, IReadOnlyList<FieldDraft> section)
    {
        var keys = section.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        var next = 0;
        for (var index = 0; index < fields.Count && next < section.Count; index++)
        {
            if (keys.Contains(fields[index].Key))
            {
                fields[index] = section[next++];
            }
        }
    }

    // Puts the field into a tab and a group, after another field there or first when after is null.
    public static void Move(List<FieldDraft> fields, FieldDraft field, string? tab, string? group, string? after)
    {
        fields.Remove(field);
        (field.Tab, field.Group) = (tab?.Trim(), group?.Trim());
        fields.Insert(Place(fields, tab?.Trim(), group?.Trim(), after), field);
    }

    public static void MoveTab(List<FieldDraft> fields, string tab, int by)
    {
        var parts = Of(fields).ToList();
        var index = parts.FindIndex(part => part.Tab == tab);
        var target = index + by;
        if (index < 1 || target < 1 || target >= parts.Count)
        {
            return;
        }

        (parts[index], parts[target]) = (parts[target], parts[index]);
        List<FieldDraft> ordered = [.. parts.SelectMany(part => part.Fields)];
        fields.Clear();
        fields.AddRange(ordered);
    }

    private static int Place(List<FieldDraft> fields, string? tab, string? group, string? after)
    {
        if (after is not null && fields.FindIndex(field => field.Key == after) is >= 0 and var found)
        {
            return found + 1;
        }

        if (fields.FindIndex(field => Tab(field) == tab && Group(field) == group) is >= 0 and var first)
        {
            return first;
        }

        // A new group comes at the end of its tab, and a new tab at the end of the form.
        return fields.FindLastIndex(field => Tab(field) == tab) is >= 0 and var last ? last + 1 : tab is null ? 0 : fields.Count;
    }

    private static FormPart Part(string? tab, List<FieldDraft> fields)
    {
        List<FormSection> sections = [];
        if (fields.Where(field => Group(field) is null).ToList() is { Count: > 0 } loose)
        {
            sections.Add(new FormSection(tab, null, loose));
        }

        sections.AddRange(fields.Where(field => Group(field) is not null).GroupBy(Group, StringComparer.Ordinal).Select(group => new FormSection(tab, group.Key, [.. group])));
        return new FormPart(tab, sections);
    }
}
