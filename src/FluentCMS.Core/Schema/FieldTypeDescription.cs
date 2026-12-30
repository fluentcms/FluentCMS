using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// A field type as a schema builder draws it: what a field of it may set.
internal sealed record FieldTypeDescription(string Name, bool SupportsMultiple, bool AcceptsAnySetting, IReadOnlyList<FieldSettingDescription> Settings)
{
    public static FieldTypeDescription Of(IFieldType fieldType) => new(
        fieldType.Name,
        fieldType.SupportsMultiple,
        fieldType.AcceptsAnySetting,
        [.. fieldType.Settings.Select(setting => new FieldSettingDescription(setting.Key, setting.Kind, setting.Required))]);
}

internal sealed record FieldSettingDescription(string Key, FieldSettingKind Kind, bool Required);
