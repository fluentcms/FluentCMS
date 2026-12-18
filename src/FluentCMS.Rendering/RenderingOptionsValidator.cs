using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// Checked at start, so that a site with no origin or a malformed locale stops the app instead of writing wrong URLs.
internal sealed class RenderingOptionsValidator : IValidateOptions<RenderingOptions>
{
    private const string Section = RenderingOptions.Section;

    public ValidateOptionsResult Validate(string? name, RenderingOptions options)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(options.Origin))
        {
            errors.Add($"{Section}:Origin is not set; it is the public origin of the site, such as https://www.example.com.");
        }
        else if (!IsOrigin(options.Origin))
        {
            errors.Add($"{Section}:Origin is '{options.Origin}'; it must be an http or https origin with no path, query or fragment, such as https://www.example.com.");
        }

        if (options.Locales.Count == 0)
        {
            errors.Add($"{Section}:Locales is empty; it lists the locales of the site, the default first, such as en.");
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < options.Locales.Count; index++)
        {
            var locale = options.Locales[index];
            if (!LocaleTag.IsWellFormed(locale))
            {
                errors.Add($"{Section}:Locales:{index} is '{locale}'; it must be a well-formed BCP 47 language tag, such as en or fr-CA.");
            }
            else if (!seen.Add(locale))
            {
                errors.Add($"{Section}:Locales:{index} is '{locale}', which the list has already.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal static bool IsOrigin(string text) =>
        text.AsSpan().IndexOfAny("?#@") < 0
        && Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0
        && text.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath == "/";
}
