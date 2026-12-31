using System.Globalization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// A number of the field while it is typed. The field keeps 1.0 as 1, so the number the input shows is held here with the digits
// it was typed with: given back as another text, it would be written over the one under the user's cursor.
public sealed class NumberEntry(FieldDraft edited, string key, string part, string input, long? most = null)
{
    // The part of the form the input is in, and its id after the prefix of the form.
    public string Part => part;

    public string Input => input;

    // The largest whole number the input takes, or null where it takes a fraction.
    public long? Most => most;

    public decimal? Value { get; private set; } = edited.Number(key);

    // What the input shows when it is no number the field can have, which Done does not take. The field has the one before it.
    public string? Wrong { get; private set; }

    // The input shows a text the browser cannot read, such as "5e", of which nothing tells but the browser when Done asks.
    public bool IsUnreadable { get; set; }

    public bool IsWrong => IsUnreadable || Wrong is not null;

    public void Set(decimal? value)
    {
        IsUnreadable = false;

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
        else if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
        {
            Set(number);
        }
        else
        {
            (Wrong, IsUnreadable) = (text, false);
        }
    }

    // The input is gone, and what it alone had goes with it.
    public void Reset() => (Value, Wrong, IsUnreadable) = (edited.Number(key), null, false);

    // Goes on with a text that is no number, in another edit of the field.
    internal void Follow(NumberEntry typed) => (Value, Wrong) = typed.Wrong is null ? (Value, Wrong) : (typed.Value, typed.Wrong);
}
