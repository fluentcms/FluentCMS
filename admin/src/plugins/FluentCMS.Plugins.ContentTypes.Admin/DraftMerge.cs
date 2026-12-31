using System.Text.Json.Nodes;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A field, a setting of the type or the order of the fields that both sides changed, each in its own way.
public sealed record MergeClash(string Key, FieldDraft? Mine, FieldDraft? Theirs, string? Setting = null)
{
    public const string Order = "order-of-fields";
}

// Lost are the fields the user changed and the other side retired or deleted, whose changes cannot be kept.
public sealed record MergeResult(TypeDraft Merged, IReadOnlyList<MergeClash> Clashes, IReadOnlyList<FieldDraft> Lost);

// What the user has not saved, put on a version someone else saved (decided in types-decisions.md, T18): what one side alone
// changed is taken from that side, field by field and setting by setting, and what both changed is asked.
internal static class DraftMerge
{
    public static MergeResult Merge(TypeDraft before, TypeDraft mine, TypeDraft theirs, IReadOnlySet<string>? takeTheirs = null)
    {
        List<MergeClash> clashes = [];
        List<FieldDraft> lost = [];
        var merged = theirs.Clone();

        foreach (var key in DraftChanges.Differing(before.Settings, mine.Settings).Concat(before.Name == mine.Name ? [] : ["name"]))
        {
            var clash = !JsonNode.DeepEquals(before.Settings[key], theirs.Settings[key]) && !JsonNode.DeepEquals(mine.Settings[key], theirs.Settings[key]);
            if (clash)
            {
                clashes.Add(new MergeClash(key, null, null, key));
            }

            if (clash && takeTheirs?.Contains(key) == true)
            {
                continue;
            }

            if (mine.Settings[key] is { } value)
            {
                merged.Settings[key] = value.DeepClone();
            }
            else
            {
                merged.Settings.Remove(key);
            }
        }

        foreach (var field in mine.Fields)
        {
            if (before.Field(field.Key) is not { } was)
            {
                // A save whose answer was lost did add the field, which is then in the version read after it.
                if (theirs.Fields.Any(other => before.Field(other.Key) is null && SameButId(field, other)))
                {
                    continue;
                }

                Insert(merged.Fields, mine.Fields, field.Clone());
                continue;
            }

            if (was.SameAs(field))
            {
                continue;
            }

            if (theirs.Field(field.Key) is not { } other)
            {
                lost.Add(field);
                continue;
            }

            var clash = !was.SameAs(other) && !field.SameAs(other);
            if (clash)
            {
                clashes.Add(new MergeClash(field.Key, field, other));
            }

            if (!clash || takeTheirs?.Contains(field.Key) != true)
            {
                merged.Replace(field.Clone());
            }
        }

        var reordered = DraftChanges.IsReordered(before, mine);
        if (reordered && DraftChanges.IsReordered(before, theirs) && DraftChanges.IsReordered(mine, theirs))
        {
            clashes.Add(new MergeClash(MergeClash.Order, null, null));
            reordered = takeTheirs?.Contains(MergeClash.Order) != true;
        }

        if (reordered)
        {
            List<FieldDraft> ordered = [.. mine.Fields.Select(field => merged.Field(field.Key)).OfType<FieldDraft>()];
            foreach (var field in merged.Fields.Where(field => mine.Field(field.Key) is null).ToList())
            {
                Insert(ordered, merged.Fields, field);
            }

            merged.Fields.Clear();
            merged.Fields.AddRange(ordered);
        }

        return new MergeResult(merged, clashes, lost);
    }

    private static bool SameButId(FieldDraft mine, FieldDraft theirs)
    {
        var json = theirs.Json.DeepClone().AsObject();
        json.Remove("id");
        return JsonNode.DeepEquals(mine.Json, json);
    }

    // Behind the nearest field that stands before it in the order it comes from.
    internal static void Insert(List<FieldDraft> fields, List<FieldDraft> order, FieldDraft field)
    {
        var place = 0;
        for (var index = order.FindIndex(other => other.Key == field.Key) - 1; index >= 0 && place == 0; index--)
        {
            place = fields.FindIndex(other => other.Key == order[index].Key) + 1;
        }

        fields.Insert(place, field);
    }
}
