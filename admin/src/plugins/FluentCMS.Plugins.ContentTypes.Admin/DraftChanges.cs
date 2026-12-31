using System.Text.Json.Nodes;
using FluentCMS.Plugins.ContentTypes.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The differences of two states of a type, in the shape of a plan and without what only the server knows: the counts and the
// effects. The page counts what is not saved with it, and a conflict says with it what someone else saved.
internal static class DraftChanges
{
    private static readonly HashSet<string> Apart = ["name", "id", "retired", "purging", "fields", "formerNames"];

    public static IReadOnlyList<TypeChange> Of(TypeDraft before, TypeDraft after)
    {
        List<TypeChange> changes = [];
        TypeChange Change(string kind) => new() { Kind = kind, TypeKind = after.Kind, Type = after.Name };

        if (before.Name != after.Name)
        {
            changes.Add(Change("typeRenamed") with { FormerName = before.Name });
        }

        changes.AddRange(Differing(before.Settings, after.Settings).Select(key => Change("typeChanged") with { Property = key }));

        foreach (var field in after.Fields)
        {
            var was = before.Field(field.Key);
            TypeChange OfField(string kind) => Change(kind) with { Field = field.Name, FieldId = field.IsNew ? null : field.Key };
            if (was is null)
            {
                changes.Add(OfField(before.RetiredFields.Any(retired => retired.Key == field.Key) ? "fieldRestored" : "fieldAdded"));
                continue;
            }

            if (was.Name != field.Name)
            {
                changes.Add(OfField("fieldRenamed") with { FormerName = was.Name });
            }

            changes.AddRange(Differing(was.Json, field.Json).Select(key => OfField("fieldChanged") with { Property = key }));
        }

        changes.AddRange(before.Fields.Where(field => after.Field(field.Key) is null)
            .Select(field => Change("fieldRetired") with { Field = field.Name, FieldId = field.Key }));

        if (IsReordered(before, after))
        {
            changes.Add(Change("fieldsReordered"));
        }

        return changes;
    }

    // What the header counts: a field counts once however much of it changed, a setting of the type each time, and the order once.
    public static int Count(TypeDraft before, TypeDraft after)
    {
        var fields = after.Fields.Count(field => before.Field(field.Key) is not { } was || !was.SameAs(field));
        var settings = Differing(before.Settings, after.Settings).Count() + (before.Name == after.Name ? 0 : 1);
        return fields + settings + (IsReordered(before, after) ? 1 : 0);
    }

    public static bool IsReordered(TypeDraft before, TypeDraft after)
    {
        var was = before.Fields.Select(field => field.Key).Where(key => after.Field(key) is not null);
        var now = after.Fields.Select(field => field.Key).Where(key => before.Field(key) is not null);
        return !was.SequenceEqual(now, StringComparer.Ordinal);
    }

    public static IEnumerable<string> Differing(JsonObject was, JsonObject now) =>
        was.Concat(now).Select(pair => pair.Key).Distinct(StringComparer.Ordinal).Where(key => !Apart.Contains(key) && !JsonNode.DeepEquals(was[key], now[key]));
}
