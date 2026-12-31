using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// What a row, a plan and a conflict say of a field (admin/design/types-type.html, types-review.html).
internal static class FieldTexts
{
    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    // "Text", or the name a plugin gave its type.
    public static string TypeName(string type, FieldCatalogue catalogue, IStringLocalizer<ContentTypesResources> L) =>
        catalogue.Of(type).BuiltIn ? L[$"Types.FieldType.{type}"] : type;

    // "Text · Up to 120 characters".
    public static string TypeLine(FieldDraft field, TypeDraft type, FieldCatalogue catalogue, TypeNames names, IStringLocalizer<ContentTypesResources> L)
    {
        var name = TypeName(field.Type, catalogue, L);
        return Detail(field, type, catalogue, names, L) is { } detail ? L["Types.Row.TypeWith", name, detail] : name;
    }

    // "Required, per locale, searchable", or nothing.
    public static string SetLine(FieldDraft field, IStringLocalizer<ContentTypesResources> L)
    {
        List<string> set = [];
        foreach (var key in (string[])["required", "unique", "localizable", "searchable", "indexed", "readOnly", "hidden"])
        {
            if (field.Flag(key))
            {
                set.Add(L[$"Types.Row.Set.{key}"]);
            }
        }

        if (field.Json["visibleWhen"] is not null)
        {
            set.Add(L["Types.Row.Set.visibleWhen"]);
        }

        if (field.Json["requiredWhen"] is not null)
        {
            set.Add(L["Types.Row.Set.requiredWhen"]);
        }

        return Capital(string.Join(", ", set));
    }

    // "Tab Content", "Above the tabs", with the group when there is one.
    public static string Place(FieldDraft field, IStringLocalizer<ContentTypesResources> L)
    {
        var tab = FormParts.Tab(field) is { } name ? L["Types.Place.Tab", name].Value : L["Types.Place.Above"].Value;
        return FormParts.Group(field) is { } group ? L["Types.Place.InGroup", tab, group] : tab;
    }

    public static string WidthName(int? width, IStringLocalizer<ContentTypesResources> L) => width switch
    {
        null or 12 => L["Types.Width.Whole"],
        3 or 4 or 6 or 8 or 9 => L[$"Types.Width.Of{width}"],
        _ => L["Types.Width.Columns", width.Value],
    };

    public static string ValueText(JsonNode? value, IStringLocalizer<ContentTypesResources> L) => value switch
    {
        null => L["Types.Value.None"],
        JsonValue one when one.TryGetValue(out bool flag) => L[flag ? "Types.Value.Yes" : "Types.Value.No"],
        JsonValue one when one.TryGetValue(out string? text) => text,
        JsonArray items => string.Join(", ", items.Select(item => ValueText(item, L))),
        _ => value.ToJsonString(),
    };

    // The value of a setting of the type in the words its input has, and what counts where the type says nothing.
    public static string SettingText(TypeDraft type, string key, IStringLocalizer<ContentTypesResources> L) => key switch
    {
        "displayName" => TypeNames.Of(type),
        "titleField" => type.TitleField is { } name ? type.Fields.FirstOrDefault(field => field.Name == name) is { } field ? TypeNames.Field(field) : name : L["Types.Settings.FirstText"],
        "localized" => L[type.Localized ? "Types.Value.Yes" : "Types.Value.No"],
        "scope" => L[type.Global ? "Types.New.ScopeGlobal" : "Types.New.ScopeSite"],
        "unpublishedReferences" => L[type.BlocksUnpublishedReferences ? "Types.Settings.Refuse" : "Types.Settings.Warn"],
        "maxVersions" => Number(type.MaxVersions ?? TypeDefaults.Versions),
        "trashRetentionDays" => Number(type.TrashRetentionDays ?? TypeDefaults.TrashDays),
        _ => ValueText(type.Settings[key], L),
    };

    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    private static string? Detail(FieldDraft field, TypeDraft type, FieldCatalogue catalogue, TypeNames names, IStringLocalizer<ContentTypesResources> L)
    {
        switch (field.Type)
        {
            case FieldCatalogue.Slug when field.Text("source") is { } source:
                return L["Types.Row.MadeFrom", type.Fields.FirstOrDefault(other => other.Name == source) is { } from ? TypeNames.Field(from) : source];
            case FieldCatalogue.Select:
                return L[field.Multiple ? "Types.Row.SeveralOf" : "Types.Row.OneOf", field.List("options").Count];
            case FieldCatalogue.RichText when field.List("blocks").Count is > 0 and var count:
                return L[count == 1 ? "Types.Row.Block" : "Types.Row.Blocks", count];
            case FieldCatalogue.Blocks:
                var allowed = field.List("blocks").Count;
                return L[allowed == 1 ? "Types.Row.Block" : "Types.Row.Blocks", allowed];
            case FieldCatalogue.Component when field.Text("component") is { } component:
                return L[field.Multiple ? "Types.Row.ComponentSeveral" : "Types.Row.ComponentOne", names.Of(TypeKinds.Component, component)];
            case FieldCatalogue.Relation when field.Text("target") is { } target:
                return L[!field.Multiple ? "Types.Row.RelationOne" : field.Flag("ordered") ? "Types.Row.RelationOrdered" : "Types.Row.RelationSeveral", names.OfEntries(target)];
            case FieldCatalogue.Media:
                var images = field.List("accept") is ["image/*"];
                return L[(field.Multiple, images) switch
                {
                    (false, true) => "Types.Row.OneImage",
                    (false, false) => "Types.Row.OneFile",
                    (true, true) => "Types.Row.SeveralImages",
                    _ => "Types.Row.SeveralFiles",
                }];
            case FieldCatalogue.Boolean when field.Json["defaultValue"] is JsonValue value && value.TryGetValue(out bool on):
                return L["Types.Row.StartsAs", L[on ? "Types.Value.Yes" : "Types.Value.No"]];
            default:
                return catalogue.Of(field.Type).Length == "Characters" && field.Number("maxLength") is { } most ? L[most == 1 ? "Types.Row.UpToOne" : "Types.Row.UpTo", Number((long)most)].Value : null;
        }
    }
}
