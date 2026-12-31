using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// Where a type names one of its fields: the title of an entry, the source of a slug, a setting of a plugin's field type, and
// conditions. A definition names a field by its name, so a rename has to follow in all of them, and a retire waits for them.
internal static class FieldUses
{
    public static IReadOnlyList<string> Of(FieldDraft field, TypeDraft type, FieldCatalogue catalogue, IStringLocalizer<ContentTypesResources> L)
    {
        List<string> uses = [];
        if (type.TitleField == field.Name)
        {
            uses.Add(L["Types.Uses.Title"]);
        }

        foreach (var other in type.Fields.Where(other => other.Key != field.Key))
        {
            var label = TypeNames.Field(other);
            if (References(other, catalogue).Any(key => other.Text(key) == field.Name))
            {
                uses.Add(L[other.Type == FieldCatalogue.Slug ? "Types.Uses.Slug" : "Types.Uses.Setting", label]);
            }

            if (Conditions.Fields(other.Json["visibleWhen"]).Concat(Conditions.Fields(other.Json["requiredWhen"])).Contains(field.Name))
            {
                uses.Add(L["Types.Uses.Condition", label]);
            }
        }

        return uses;
    }

    public static void Rename(TypeDraft type, string key, string from, string to, FieldCatalogue catalogue)
    {
        if (type.TitleField == from)
        {
            type.TitleField = to;
        }

        foreach (var other in type.Fields.Where(other => other.Key != key))
        {
            foreach (var reference in References(other, catalogue).Where(reference => other.Text(reference) == from))
            {
                other.SetText(reference, to);
            }

            Conditions.Rename(other.Json["visibleWhen"], from, to);
            Conditions.Rename(other.Json["requiredWhen"], from, to);
        }
    }

    private static IEnumerable<string> References(FieldDraft field, FieldCatalogue catalogue) => field.Type == FieldCatalogue.Slug
        ? ["source"]
        : catalogue.Of(field.Type).Settings.Where(setting => string.Equals(setting.Kind, "fieldReference", StringComparison.OrdinalIgnoreCase)).Select(setting => setting.Key);
}
