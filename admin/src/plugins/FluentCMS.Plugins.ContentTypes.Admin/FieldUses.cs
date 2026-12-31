using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A use of a field in its type, as a text with a gap for the name of what uses it. Key is the field that does, or empty for
// the settings of the type; null offers no way there.
public sealed record FieldUse(string Text, string Label, string? Key)
{
    public const string Gap = "\u001f";

    public string Before => Text.Split(Gap)[0];

    public string After => Text.Split(Gap)[^1];
}

// Where a type names one of its fields: the title of an entry, the source of a slug, a setting of a plugin's field type, and
// conditions. A definition names a field by its name, so a rename has to follow in all of them, and a retire waits for them.
internal static class FieldUses
{
    public static IReadOnlyList<FieldUse> Of(FieldDraft field, TypeDraft type, FieldCatalogue catalogue, IStringLocalizer<ContentTypesResources> L)
    {
        List<FieldUse> uses = [];
        if (type.TitleField == field.Name)
        {
            uses.Add(new FieldUse(L["Types.Uses.Title", FieldUse.Gap], L["Types.Settings.Tab"], ""));
        }

        foreach (var other in type.Fields.Where(other => other.Key != field.Key))
        {
            var label = TypeNames.Field(other);
            if (References(other, catalogue).Any(key => other.Text(key) == field.Name))
            {
                uses.Add(new FieldUse(L[other.Type == FieldCatalogue.Slug ? "Types.Uses.Slug" : "Types.Uses.Setting", FieldUse.Gap], label, other.Key));
            }

            if (Conditions.Fields(other.Json["visibleWhen"]).Concat(Conditions.Fields(other.Json["requiredWhen"])).Contains(field.Name))
            {
                uses.Add(new FieldUse(L["Types.Uses.Condition", FieldUse.Gap], label, other.Key));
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
