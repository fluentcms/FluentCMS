using System.Globalization;

namespace FluentCMS.Core.Content;

// A decimal as text whose byte order is the order of the numbers, the form a decimal field of a document type is stored in,
// because no plain form compares right on every provider (decision record 0017). Zero is "1". A positive number is "2", its
// exponent plus 50 in two digits and its significant digits, so 12.5, which is 0.125 x 10^2, is "252125". A negative one is
// "0", 99 less those two digits, each digit taken from 9, and "~", which puts the shorter of two after the longer.
internal static class DecimalKey
{
    private const int Bias = 50;

    public static string Of(decimal value)
    {
        if (value == 0)
        {
            return "1";
        }

        var text = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
        var point = text.IndexOf('.', StringComparison.Ordinal);
        var whole = point < 0 ? text.Length : point;
        var all = text.Replace(".", "", StringComparison.Ordinal);
        var digits = all.TrimStart('0');
        var exponent = Bias + whole - (all.Length - digits.Length);
        digits = digits.TrimEnd('0');
        return value > 0
            ? string.Create(CultureInfo.InvariantCulture, $"2{exponent:00}{digits}")
            : string.Create(CultureInfo.InvariantCulture, $"0{99 - exponent:00}{Complement(digits)}~");
    }

    // Null for text that is the key of no number.
    public static decimal? Read(string key)
    {
        if (key == "1")
        {
            return 0;
        }

        if (key.Length < 4 || !int.TryParse(key.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var biased))
        {
            return null;
        }

        var negative = key[0] == '0';
        var exponent = (negative ? 99 - biased : biased) - Bias;
        var digits = negative ? Complement(key[3..^1]) : key[3..];
        var text = exponent <= 0 ? $"0.{new string('0', -exponent)}{digits}"
            : exponent >= digits.Length ? digits.PadRight(exponent, '0')
            : $"{digits[..exponent]}.{digits[exponent..]}";
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        value = negative ? -value : value;
        return Of(value) == key ? value : null;
    }

    private static string Complement(string digits) => string.Concat(digits.Select(digit => (char)('9' - digit + '0')));
}
