using System.Globalization;
using System.Text.Json.Nodes;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema.FieldTypes;

internal sealed class DecimalFieldType()
    : CoreFieldType(
        FieldTypeNames.Decimal,
        [typeof(decimal), typeof(decimal?)],
        FilterSets.Ordered,
        sortable: true,
        indexable: true,
        new FieldSettingDescriptor { Key = FieldSettings.Precision, Kind = FieldSettingKind.Integer },
        new FieldSettingDescriptor { Key = FieldSettings.Scale, Kind = FieldSettingKind.Integer })
{
    public override bool TryCoerce(object? value, SchemaField field, out object? result, out string? message)
    {
        var raw = RawValue.Unwrap(value);
        decimal number;
        switch (raw)
        {
            case null:
                return Ok(null, out result, out message);
            case string text:
                if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out number))
                {
                    return Fail("is not a number", out result, out message);
                }

                break;
            case not null when raw is not bool && RawValue.IsNumber(raw):
                if (!RawValue.TryToDecimal(raw, out number))
                {
                    return Fail("is not a number that fits in a decimal", out result, out message);
                }

                break;
            default:
                return Expected("a number", raw, out result, out message);
        }

        number = SchemaValue.NormalizeDecimal(number);
        return Fits(number, field) is { } problem ? Fail(problem, out result, out message) : Ok(number, out result, out message);
    }

    public override JsonObject OpenApiSchema(SchemaField field)
    {
        var schema = new JsonObject { ["type"] = "number" };
        if (field.Minimum is { } min)
        {
            schema["minimum"] = min;
        }

        if (field.Maximum is { } max)
        {
            schema["maximum"] = max;
        }

        return schema;
    }

    // Precision counts all significant digits and scale those after the decimal point. A precision without a scale
    // means scale 0, as the column is stored, so a fraction would be lost there.
    private static string? Fits(decimal number, SchemaField field)
    {
        var precision = SettingValues.Int(field, FieldSettings.Precision);
        return Fits(number, precision, SettingValues.Int(field, FieldSettings.Scale) ?? (precision is null ? null : 0));
    }

    internal static string? Fits(decimal number, int? precision, int? scale)
    {
        var fraction = (decimal.GetBits(number)[3] >> 16) & 0xFF;
        var whole = decimal.Truncate(Math.Abs(number));
        var wholeDigits = whole == 0 ? 0 : whole.ToString(CultureInfo.InvariantCulture).Length;

        if (scale is { } places && fraction > places)
        {
            return $"has {fraction} decimal places, more than the {places} the field allows";
        }

        if (precision is { } digits)
        {
            var allowedWholeDigits = digits - (scale ?? fraction);
            if (wholeDigits > allowedWholeDigits)
            {
                return $"has more than the {digits} significant digits the field allows";
            }
        }

        return null;
    }
}
