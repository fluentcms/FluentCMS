using System.Globalization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A number of the field while it is typed. The field keeps 1.0 as 1, so the number the input shows is held here with the digits
// it was typed with: given back as another text, it would be written over the one under the user's cursor.
public sealed class NumberEntry(FieldDraft edited, string key, string part, string input, long? most = null) : BoxEntry(part, input)
{
    private const NumberStyles Digits = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    // The largest whole number the input takes, or null where it takes a fraction.
    public long? Most => most;

    public decimal? Value { get; private set; } = edited.Number(key);

    // What the input shows when it is no number the field can have, which Done does not take. The field then has the last one it
    // could, which may be a part of this text.
    public string? Wrong { get; private set; }

    public override bool IsWrong => base.IsWrong || Wrong is not null;

    public void Set(decimal? value)
    {
        State = BoxState.Read;

        // An equal number with other digits is not told to the input's owner by the library, whose text then stays too.
        Value = value == Value ? Value : value;
        Wrong = value is { } number && most is { } limit && (number != decimal.Truncate(number) || Math.Abs(number) > limit) ? number.ToString(CultureInfo.InvariantCulture) : null;
        if (Wrong is null && edited.Number(key) != value)
        {
            edited.SetNumber(key, value);
        }
    }

    // The text as it is typed. The library tells only of a text it can read as a number.
    public void Take(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            Set(null);
        }
        else if (decimal.TryParse(text, Digits, CultureInfo.InvariantCulture, out var number) && IsWhole(text, number))
        {
            Set(number);
        }
        else
        {
            (Wrong, State) = (text, BoxState.Read);
        }
    }

    // The input is gone, and what it alone had goes with it.
    public void Reset() => (Value, Wrong, State) = (edited.Number(key), null, BoxState.Read);

    // Goes on in another edit of the field, whose input is the same one: a text that is no number, or says the same number,
    // stays in it. The value is then the one it was typed over, since the input shows another in its place.
    internal void Follow(NumberEntry typed)
    {
        base.Follow(typed);
        if (typed.IsWrong || typed.Value == Value)
        {
            (Value, Wrong) = (typed.Value, typed.Wrong);
        }
    }

    // A decimal holds 28 digits or so and rounds a fraction with more, which would then be saved as another number.
    private static bool IsWhole(string typed, decimal number) => Significant(typed) == Significant(number.ToString(CultureInfo.InvariantCulture));

    private static (string Whole, string Fraction) Significant(string text)
    {
        var parts = text.Trim().TrimStart('-', '+').Split('.');
        return (parts[0].TrimStart('0'), parts.Length > 1 ? parts[1].TrimEnd('0') : "");
    }
}
