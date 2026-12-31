using System.Text.Json.Nodes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

internal enum EntryCount
{
    // Entries of the type itself.
    OfType,

    // Entries in the trash for longer than Limit days.
    TrashedLonger,

    // Entries that hold a value of the field.
    WithValue,

    // Entries with a draft in which the field has no value.
    WithoutValue,

    // Entries that hold one of Values in the field: an option, or a block by its name.
    WithOneOf,

    // Entries whose published value another published entry has too.
    Sharing,

    // Entries that hold a block of the type.
    WithBlock,
}

// What is to be counted for a change. Owner is the type the field is in, which may be a component or a block.
internal sealed record CountRequest(EntryCount Count, SchemaType Owner, SchemaField? Field = null, IReadOnlyList<string>? Values = null, int Limit = 0);

// Field is the field of a change that is refused with entries. PastRetention counts what a restore gives to the next purge
// of the trash.
internal sealed record ComparedChange(RuntimeSchemaChange Change, CountRequest? Count = null, bool RefusedWithEntries = false, SchemaType? Before = null, bool RefusedWhenCounted = false)
{
    public FieldDraft? Field { get; init; }

    public CountRequest? PastRetention { get; init; }
}

// What a merge changes, one item for each key of a definition, with what it means for stored entries and what is to be counted.
internal static class RuntimeSchemaComparison
{
    private static readonly HashSet<string> Apart = ["name", "id", "retired", "purging", "fields", "formerNames"];

    // What an entry is stored by. The target of a relation and the component of a field are here too: the ids and the values
    // that are stored are those of one target and one component.
    private static readonly HashSet<string> StoredByType = ["kind", "localized", "scope"];
    private static readonly HashSet<string> StoredByField = ["type", "multiple", "localizable", "target", FieldSettings.Component];

    private static readonly HashSet<string> FreeInField =
        ["indexed", "searchable", "readOnly", "hidden", "display", "defaultValue", "visibleWhen", "reverse", "ordered", FieldSettings.Source];

    public static List<ComparedChange> Compare(IEnumerable<MergedType> types)
    {
        List<ComparedChange> changes = [];
        foreach (var type in types.OrderBy(type => type.After.Name, StringComparer.Ordinal))
        {
            CompareType(type, changes);
        }

        return changes;
    }

    private static void CompareType(MergedType type, List<ComparedChange> changes)
    {
        var after = SchemaModelFactory.Create(type.After, []);
        RuntimeSchemaChange Change(RuntimeSchemaChangeKind kind, RuntimeSchemaEffect effect = RuntimeSchemaEffect.None) =>
            new(kind, after.Kind, after.Name, effect) { TypeId = after.Id };

        if (type.Before is not { } before)
        {
            changes.Add(new ComparedChange(Change(RuntimeSchemaChangeKind.TypeAdded)));
            return;
        }

        if (before.Name != after.Name)
        {
            changes.Add(new ComparedChange(Change(RuntimeSchemaChangeKind.TypeRenamed) with { FormerName = before.Name }, RefusedWithEntries: true, Before: before));
        }

        var was = WithKind(before);
        var now = WithKind(after);
        foreach (var key in Differing(was, now))
        {
            var change = Change(RuntimeSchemaChangeKind.TypeChanged) with { Property = key };
            changes.Add(key switch
            {
                _ when StoredByType.Contains(key) => new ComparedChange(change, RefusedWithEntries: true, Before: before),
                "trashRetentionDays" when after.TrashRetentionDays < before.TrashRetentionDays =>
                    new ComparedChange(change with { Effect = RuntimeSchemaEffect.KeptShorter }, new CountRequest(EntryCount.TrashedLonger, before, Limit: after.TrashRetentionDays)),
                "maxVersions" when after.MaxVersions < before.MaxVersions => new ComparedChange(change with { Effect = RuntimeSchemaEffect.KeptShorter }),
                "unpublishedReferences" when now[key] is not null => new ComparedChange(change with { Effect = RuntimeSchemaEffect.AtNextSave }),
                _ => new ComparedChange(change),
            });
        }

        if (before.Retired != after.Retired)
        {
            changes.Add(new ComparedChange(
                after.Retired ? Change(RuntimeSchemaChangeKind.TypeRetired, RuntimeSchemaEffect.Hidden) : Change(RuntimeSchemaChangeKind.TypeRestored, RuntimeSchemaEffect.Shown),
                new CountRequest(before.Kind == SchemaTypeKind.Block ? EntryCount.WithBlock : EntryCount.OfType, before))
            {
                PastRetention = !after.Retired && after.Kind is SchemaTypeKind.Collection or SchemaTypeKind.Singleton
                    ? new CountRequest(EntryCount.TrashedLonger, before, Limit: after.TrashRetentionDays)
                    : null,
            });
        }

        foreach (var (field, index) in type.Fields.Select((field, index) => (field, index)))
        {
            CompareField(before, after, field, after.DeclaredFields[index], changes);
        }

        var kept = type.Fields.Select(field => field.Before).OfType<SchemaField>().Where(field => !field.Retired);
        if (!kept.SequenceEqual(before.Fields))
        {
            changes.Add(new ComparedChange(Change(RuntimeSchemaChangeKind.FieldsReordered)));
        }
    }

    private static void CompareField(SchemaType owner, SchemaType after, MergedField field, SchemaField now, List<ComparedChange> changes)
    {
        var was = field.Before;
        RuntimeSchemaChange Change(RuntimeSchemaChangeKind kind, RuntimeSchemaEffect effect = RuntimeSchemaEffect.None) =>
            new(kind, after.Kind, after.Name, effect) { TypeId = after.Id, Field = now.Name, FieldId = now.Id };

        if (was is null)
        {
            changes.Add(now.Required
                ? new ComparedChange(Change(RuntimeSchemaChangeKind.FieldAdded, RuntimeSchemaEffect.AtNextSave), new CountRequest(EntryCount.WithoutValue, owner, now))
                : new ComparedChange(Change(RuntimeSchemaChangeKind.FieldAdded)));
            return;
        }

        if (was.Name != now.Name)
        {
            changes.Add(new ComparedChange(Change(RuntimeSchemaChangeKind.FieldRenamed) with { FormerName = was.Name }));
        }

        var before = SchemaJsonWriter.Properties(was);
        var current = SchemaJsonWriter.Properties(now);
        foreach (var key in Differing(before, current))
        {
            var change = Change(RuntimeSchemaChangeKind.FieldChanged) with { Property = key };
            var tightened = change with { Effect = RuntimeSchemaEffect.AtNextSave };
            changes.Add(key switch
            {
                _ when StoredByField.Contains(key) => new ComparedChange(change, RefusedWithEntries: true, Before: owner) { Field = field.After },
                "required" when now.Required => new ComparedChange(tightened, new CountRequest(EntryCount.WithoutValue, owner, was)),
                "unique" when now.Unique => new ComparedChange(tightened, new CountRequest(EntryCount.Sharing, owner, was), Before: owner, RefusedWhenCounted: true),
                FieldSettings.Options or FieldSettings.Blocks => Narrowed(was, now, key) is { Count: > 0 } gone
                    ? new ComparedChange(tightened, new CountRequest(EntryCount.WithOneOf, owner, was, gone))
                    : new ComparedChange(change),
                _ => new ComparedChange(Tightens(key, was, now) ? tightened : change),
            });
        }

        // A rename adds the name before it, which is part of the rename.
        var former = was.FormerNames.Append(was.Name).Distinct(StringComparer.OrdinalIgnoreCase).Where(name => !string.Equals(name, now.Name, StringComparison.OrdinalIgnoreCase));
        if (now.FormerNames.Except(former, StringComparer.OrdinalIgnoreCase).Any())
        {
            changes.Add(new ComparedChange(Change(RuntimeSchemaChangeKind.FieldChanged) with { Property = "formerNames" }));
        }

        if (was.Retired != now.Retired)
        {
            changes.Add(new ComparedChange(
                now.Retired ? Change(RuntimeSchemaChangeKind.FieldRetired, RuntimeSchemaEffect.Hidden) : Change(RuntimeSchemaChangeKind.FieldRestored, RuntimeSchemaEffect.Shown),
                new CountRequest(EntryCount.WithValue, owner, was)));
        }
    }

    private static bool Tightens(string key, SchemaField was, SchemaField now) => key switch
    {
        "required" or "unique" => false,
        "minLength" => (now.MinLength ?? 0) > (was.MinLength ?? 0),
        "maxLength" => (now.MaxLength ?? int.MaxValue) < (was.MaxLength ?? int.MaxValue),
        "minimum" => now.Minimum is { } least && (was.Minimum is not { } before || least > before),
        "maximum" => now.Maximum is { } most && (was.Maximum is not { } before || most < before),
        "pattern" => now.Pattern is not null,
        "requiredWhen" => now.RequiredWhen is not null,
        _ => !FreeInField.Contains(key),
    };

    // What the list no longer takes. Rich text without a list takes no blocks.
    private static List<string> Narrowed(SchemaField was, SchemaField now, string key) =>
        [.. SettingList(was, key).Except(SettingList(now, key), StringComparer.Ordinal)];

    private static IReadOnlyList<string> SettingList(SchemaField field, string key) =>
        field.Settings.TryGetValue(key, out var value) && value is IReadOnlyList<string> list ? list : [];

    private static JsonObject WithKind(SchemaType type)
    {
        var properties = SchemaJsonWriter.Properties(type);
        properties["kind"] = type.Kind.ToString();
        return properties;
    }

    private static List<string> Differing(JsonObject was, JsonObject now) =>
        [.. was.Concat(now).Select(pair => pair.Key).Distinct(StringComparer.Ordinal)
            .Where(key => !Apart.Contains(key) && !JsonNode.DeepEquals(was[key], now[key]))];
}
