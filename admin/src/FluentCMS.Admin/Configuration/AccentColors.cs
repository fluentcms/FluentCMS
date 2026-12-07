using System.Globalization;

namespace FluentCMS.Admin.Configuration;

// What the branding's accent brings with it (spec 2.3): the color on the accent, black or white, whichever contrasts more by
// WCAG's relative luminance, which gives at least 4.58:1 for any accent, and in the light theme the accent as text, darkened
// until it reaches 4.5:1 on the lightest grounds it is drawn on (#3458). The component library works out the other steps of
// the accent itself, the dark theme's text included. An alpha is left out: the accent is taken as opaque.
internal static class AccentColors
{
    public const string OnAccentProperty = "--fl-color-on-accent";

    public const string AccentTextProperty = "--fl-color-accent-text";

    // The library's own value in the dark theme.
    private const string DarkAccentText = "color-mix(in oklab, var(--fl-color-accent), #FFFFFF 45%)";

    // The library's muted surface; a soft accent background is the accent at 16% over white.
    private const string MutedSurface = "#f0f2f5";
    private const double SoftAccent = 0.16;

    private const string Black = "#000000";
    private const string White = "#ffffff";

    public static string OnAccent(string accent)
    {
        var luminance = Luminance(accent);
        return (luminance + 0.05) / 0.05 >= 1.05 / (luminance + 0.05) ? Black : White;
    }

    public static string AccentText(string accent) => $"light-dark({TextShade(accent)}, {DarkAccentText})";

    // The accent mixed with black in steps of 2% until its contrast with the darker of the two grounds reaches 4.5:1.
    public static string TextShade(string accent)
    {
        var channels = Channels(accent);
        var soft = Hex([.. channels.Select(channel => channel + ((255 - channel) * (1 - SoftAccent)))]);
        var ground = Math.Min(Luminance(MutedSurface), Luminance(soft));
        for (var black = 0; ; black += 2)
        {
            var shade = Hex([.. channels.Select(channel => channel * (100 - black) / 100.0)]);
            if ((ground + 0.05) / (Luminance(shade) + 0.05) >= 4.5 || black >= 100)
            {
                return shade;
            }
        }
    }

    public static double Luminance(string hex)
    {
        var digits = Digits(hex);
        return (0.2126 * Channel(digits, 0)) + (0.7152 * Channel(digits, 2)) + (0.0722 * Channel(digits, 4));
    }

    private static double[] Channels(string hex)
    {
        var digits = Digits(hex);
        return [Channel255(digits, 0), Channel255(digits, 2), Channel255(digits, 4)];
    }

    private static double Channel255(string digits, int start) =>
        int.Parse(digits.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Hex(double[] channels) =>
        "#" + string.Concat(channels.Select(channel => ((int)Math.Round(channel)).ToString("x2", CultureInfo.InvariantCulture)));

    private static string Digits(string hex)
    {
        var digits = hex.TrimStart('#');
        return digits.Length is 3 or 4 ? string.Concat(digits[..3].Select(digit => new string(digit, 2))) : digits;
    }

    private static double Channel(string digits, int start)
    {
        var value = Channel255(digits, start) / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
