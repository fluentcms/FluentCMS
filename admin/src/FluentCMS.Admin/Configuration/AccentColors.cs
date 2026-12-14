using System.Globalization;

namespace FluentCMS.Admin.Configuration;

// What the branding's accent brings with it (spec 2.3): the color on the accent, black or white, whichever contrasts more by
// WCAG's relative luminance, which gives at least 4.58:1 for any accent, and the accent as text in each theme, which reaches
// 4.5:1 on every ground the component library draws it on (#3458). The library mixes its grounds and its own text shade in
// OKLab, and so does this. The library works out the other steps of the accent itself. An alpha is left out: the accent is
// taken as opaque.
internal static class AccentColors
{
    public const string OnAccentProperty = "--fl-color-on-accent";

    public const string AccentTextProperty = "--fl-color-accent-text";

    public const double TextContrast = 4.5;

    // A shade is sought at a little more than WCAG's 4.5:1, since the browser mixes the soft grounds itself and may round a
    // channel one step away from this mix; one step costs up to about 0.04 of contrast (#3986).
    public const double SoughtContrast = TextContrast + 0.05;

    private const string Black = "#000000";
    private const string White = "#ffffff";

    // The library's grounds of each theme: its surface and muted surface, and the soft accent and its hover, the accent mixed
    // into the surface.
    private const string LightSurface = "#ffffff";
    private const string LightMuted = "#f0f2f5";
    private const string DarkSurface = "#141922";
    private const string DarkMuted = "#1f2633";

    public static string OnAccent(string accent)
    {
        var luminance = Luminance(accent);
        return (luminance + 0.05) / 0.05 >= 1.05 / (luminance + 0.05) ? Black : White;
    }

    public static string AccentText(string accent) => $"light-dark({LightText(accent)}, {DarkText(accent)})";

    private static IReadOnlyList<double> LightGrounds(string accent) =>
        [Luminance(LightSurface), Luminance(LightMuted), Luminance(Mix(accent, LightSurface, 0.09)), Luminance(Mix(accent, LightSurface, 0.16))];

    private static IReadOnlyList<double> DarkGrounds(string accent) =>
        [Luminance(DarkSurface), Luminance(DarkMuted), Luminance(Mix(accent, DarkSurface, 0.24)), Luminance(Mix(accent, DarkSurface, 0.36))];

    // The accent itself when it reaches the contrast, else mixed with black in steps of 1% until it does.
    public static string LightText(string accent) => Shade(accent, Black, 0, LightGrounds(accent));

    // The library's own dark text, the accent with 45% white, when it reaches the contrast, else with more white until it does.
    public static string DarkText(string accent) => Shade(accent, White, 45, DarkGrounds(accent));

    public static double Contrast(double first, double second) =>
        (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);

    public static double Luminance(string hex) => Lab.Of(hex).Luminance;

    private static string Shade(string accent, string toward, int start, IReadOnlyList<double> grounds)
    {
        for (var share = start; ; share++)
        {
            var shade = Mix(accent, toward, 1 - (share / 100.0));
            if (share >= 100 || grounds.All(ground => Contrast(Luminance(shade), ground) >= SoughtContrast))
            {
                return shade;
            }
        }
    }

    // color-mix(in oklab, first part, second): the first color at the part, the second at the rest.
    public static string Mix(string first, string second, double part) => Blend(first, second, part).Hex;

    private static Lab Blend(string first, string second, double part)
    {
        var (a, b) = (Lab.Of(first), Lab.Of(second));
        return new(
            (a.L * part) + (b.L * (1 - part)),
            (a.A * part) + (b.A * (1 - part)),
            (a.B * part) + (b.B * (1 - part)));
    }

    private readonly record struct Lab(double L, double A, double B)
    {
        public static Lab Of(string hex)
        {
            var digits = hex.TrimStart('#');
            if (digits.Length is 3 or 4)
            {
                digits = string.Concat(digits[..3].Select(digit => new string(digit, 2)));
            }

            var (r, g, b) = (Linear(digits, 0), Linear(digits, 2), Linear(digits, 4));
            var l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
            var m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
            var s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));
            return new(
                (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s),
                (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
                (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s));
        }

        public double Luminance
        {
            get
            {
                var (r, g, b) = LinearRgb;
                return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
            }
        }

        public string Hex
        {
            get
            {
                var (r, g, b) = LinearRgb;
                return $"#{Encoded(r)}{Encoded(g)}{Encoded(b)}";
            }
        }

        private (double R, double G, double B) LinearRgb
        {
            get
            {
                var l = Math.Pow(L + (0.3963377774 * A) + (0.2158037573 * B), 3);
                var m = Math.Pow(L - (0.1055613458 * A) - (0.0638541728 * B), 3);
                var s = Math.Pow(L - (0.0894841775 * A) - (1.2914855480 * B), 3);
                return (
                    Math.Clamp((4.0767416621 * l) - (3.3077115913 * m) + (0.2309699292 * s), 0, 1),
                    Math.Clamp((-1.2684380046 * l) + (2.6097574011 * m) - (0.3413193965 * s), 0, 1),
                    Math.Clamp((-0.0041960863 * l) - (0.7034186147 * m) + (1.7076147010 * s), 0, 1));
            }
        }

        private static double Linear(string digits, int start)
        {
            var value = int.Parse(digits.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        private static string Encoded(double linear)
        {
            var value = linear <= 0.0031308 ? linear * 12.92 : (1.055 * Math.Pow(linear, 1 / 2.4)) - 0.055;
            return ((int)Math.Round(value * 255)).ToString("x2", CultureInfo.InvariantCulture);
        }
    }
}
