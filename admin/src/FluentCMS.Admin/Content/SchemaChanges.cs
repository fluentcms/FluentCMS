using System.Text.Json;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Fields;

namespace FluentCMS.Admin.Content;

internal enum TypeChange
{
    None,
    Changed,
    Gone,
}

// What a newer schema did to a type an open form was drawn from. Two reads of one version differ only by what the user may
// read, which is no change of the type.
internal static class SchemaChanges
{
    public static TypeChange Of(string type, SchemaDescription before, SchemaDescription after) =>
        before.Version is null || after.Version is null || before.Version == after.Version ? TypeChange.None
            : after.Types.FirstOrDefault(item => item.Name == type) is not { } now ? TypeChange.Gone
            : before.Types.FirstOrDefault(item => item.Name == type) is { } then && Shape(before, then).SequenceEqual(Shape(after, now), StringComparer.Ordinal) ? TypeChange.None
            : TypeChange.Changed;

    // The type and the components and blocks its fields hold, at any depth. The preview template is a setting of the site.
    private static List<string> Shape(SchemaDescription schema, SchemaTypeDescription type)
    {
        List<string> shape = [];
        HashSet<string> seen = [];
        Queue<SchemaTypeDescription> pending = new([type]);
        while (pending.TryDequeue(out var next))
        {
            if (!seen.Add($"{next.Kind}/{next.Name}"))
            {
                continue;
            }

            shape.Add(JsonSerializer.Serialize(next with { Previewable = null }, ManagementJsonContext.Default.SchemaTypeDescription));
            foreach (var field in next.Fields)
            {
                foreach (var part in NestedValues.BlocksOf(schema, field).Append(NestedValues.ComponentOf(schema, field)).OfType<SchemaTypeDescription>())
                {
                    pending.Enqueue(part);
                }
            }
        }

        return shape;
    }
}
