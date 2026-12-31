using System.Globalization;
using FluentCMS.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The columns a field takes of the twelve of a row of the entry form.
internal static class FieldWidths
{
    private const string Whole = "whole";

    public static IReadOnlyList<FlSelectOption> Options(IStringLocalizer<ContentTypesResources> L) =>
        [new(Whole, L["Types.Width.Whole"]), .. Enumerable.Range(1, 11).Select(width => new FlSelectOption(width.ToString(CultureInfo.InvariantCulture), FieldTexts.WidthName(width, L)))];

    public static string Value(int? width) => width is null or 12 ? Whole : width.Value.ToString(CultureInfo.InvariantCulture);

    public static int? Read(string? value) => int.TryParse(value, CultureInfo.InvariantCulture, out var width) ? width : null;
}

// What the plan says of one rule of the field that is open.
public sealed record FieldNote(PlanTone Tone, string Text);
