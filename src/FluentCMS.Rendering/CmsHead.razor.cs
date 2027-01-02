using System.Text.Json;
using FluentCMS.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// The SEO head of a page, written through HeadContent and PageTitle, so the app's root has a HeadOutlet.
public sealed partial class CmsHead
{
    private const int ImageWidth = 1200;

    // Each entry is serialised once for a render, however many locales and reads it has.
    private readonly Dictionary<Entry, JsonElement> rows = new(ReferenceEqualityComparer.Instance);

    private string? canonical;
    private bool noIndex;
    private string? locale;
    private string? openGraphLocale;
    private List<(string Language, string Location)> alternates = [];
    private List<string> otherLocales = [];
    private OpenGraphImage? image;

    [Inject]
    private IOptions<RenderingOptions> Options { get; set; } = default!;

    // The preview is looked up and not injected, so the component renders where none is registered.
    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    [Parameter]
    public string? Title { get; set; }

    [Parameter]
    public string? Description { get; set; }

    [Parameter]
    public ImageAsset? Image { get; set; }

    // The entry the page shows: its route gives the canonical URL.
    [Parameter]
    public Entry? Entry { get; set; }

    // The same entry read in other locales of the site, for hreflang.
    [Parameter]
    public IEnumerable<Entry>? Translations { get; set; }

    // The canonical path of a page with no routed entry, or in place of the route's.
    [Parameter]
    public string? Path { get; set; }

    // The locale of the page, where the entry does not say it: no entry, or a type that is not localized.
    [Parameter]
    public string? Locale { get; set; }

    [Parameter]
    public bool NoIndex { get; set; }

    [Parameter]
    public string OpenGraphType { get; set; } = "website";

    protected override void OnParametersSet()
    {
        var site = Options.Value;
        locale = PageLocale(site);
        noIndex = NoIndex || Services.GetService<IPreviewContext>() is { IsActive: true };
        rows.Clear();

        var path = Path;
        if (path is not null && !ContentRoute.IsLocalPath(path))
        {
            throw new InvalidOperationException($"The Path of CmsHead is '{path}'; a path starts with a single '/'.");
        }

        // With several locales and none given, an entry has a canonical URL only when every locale gives it the same one:
        // a guess could contradict its own hreflang, so where they differ neither is written. An entry whose route field was
        // read from a fallback locale has none either, since the sitemap leaves its address out.
        var ambiguous = false;
        if (path is null && Entry is not null)
        {
            var paths = (locale is null ? site.Locales : [locale])
                .Select(language => PathOf(site, Entry, language))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            ambiguous = paths.Count > 1;
            path = paths.Count == 1 ? paths[0] : null;
        }

        canonical = path is null ? null : Absolute(site, path);
        alternates = ambiguous ? [] : AlternatesOf(site);
        openGraphLocale = locale is null ? null : OpenGraphLocale(locale);
        otherLocales = openGraphLocale is null ? [] : [.. alternates.Where(alternate => alternate.Language != "x-default")
            .Select(alternate => OpenGraphLocale(alternate.Language))
            .OfType<string>()
            .Where(other => other != openGraphLocale)
            .Distinct()];
        image = OpenGraphImageOf(site);
    }

    private string? PageLocale(RenderingOptions site)
    {
        if (!string.IsNullOrEmpty(Locale))
        {
            return LocaleTag.TryNormalize(Locale, out var normalized)
                ? normalized
                : throw new InvalidOperationException($"The Locale of CmsHead is '{Locale}'; it must be a BCP 47 language tag.");
        }

        return !string.IsNullOrEmpty(Entry?.Locale) ? Entry.Locale
            : site.Locales.Count == 1 ? site.Locales[0]
            : null;
    }

    // As the sitemap writes them: in the order of the site's locales, only where the entry has more than one address, with
    // x-default for the default locale, and without a locale whose route fields fell back to another one.
    private List<(string Language, string Location)> AlternatesOf(RenderingOptions site)
    {
        List<Entry> translations = [.. new[] { Entry }.Concat(Translations ?? []).OfType<Entry>()];
        List<(string Language, string Location)> found = [];
        foreach (var language in site.Locales)
        {
            // An entry of a type that is not localized is the same in every locale.
            var translation = Entry is { Locale: "" } ? Entry : translations.Find(candidate => candidate.Locale == language);
            if (translation is not null && PathOf(site, translation, language) is { } path)
            {
                found.Add((language, Absolute(site, path)));
            }
        }

        if (found.Select(alternate => alternate.Location).Distinct(StringComparer.Ordinal).Count() < 2)
        {
            return [];
        }

        if (found.FindIndex(alternate => alternate.Language == site.Locales[0]) is >= 0 and var main)
        {
            found.Add(("x-default", found[main].Location));
        }

        return found;
    }

    // The path the entry's route gives in a locale; null when a field the route reads is empty or fell back to another one,
    // or when its values give no path of the site or make the route throw, which is no reason to fail the page.
    private string? PathOf(RenderingOptions site, Entry entry, string language)
    {
        var type = ContentRoutes.TypeOf(entry)
            ?? throw new InvalidOperationException($"{entry.GetType().Name} has no [ContentType] attribute, so CmsHead cannot tell its route.");
        var route = site.Routes.Find(type)
            ?? throw new InvalidOperationException($"The type '{type}' has no route; map one, or give CmsHead a Path and no Entry.");

        if (!rows.TryGetValue(entry, out var row))
        {
            rows[entry] = row = ContentRoutes.RowOf(entry);
        }

        return route.LocalPathOf(row, entry.Id, language, refusal => NoPath(type, entry.Id, refusal));
    }

    // A warning for each of a few entries of a type and a kind of fault and then a debug line, since a visitor can ask for the page again and
    // again.
    private void NoPath(string type, Guid id, RouteRefusal refusal)
    {
        if (Services.GetService<ILogger<CmsHead>>() is { } logger)
        {
            var level = Services.GetService<WarnedFailures>()?.LevelOf($"head:{type}:{refusal.Kind}", id) ?? LogLevel.Warning;
            var exception = refusal.ExceptionFor(logger, level);
            LogNoPath(logger, level, exception, type, refusal.Text, id);
        }
    }

    [LoggerMessage("The route of '{Type}' {Result} for the entry {Id}, so the head of its page has no canonical URL or alternate for it; a path of the site starts with a single '/' and has no spaces.")]
    private static partial void LogNoPath(ILogger logger, LogLevel level, Exception? exception, string type, string result, Guid id);

    // Percent-encoded as the sitemap writes it.
    private static string Absolute(RenderingOptions site, string path) => new Uri(site.Origin + path).AbsoluteUri;

    // The source nearest 1200 pixels wide, or the original of an image with none.
    private OpenGraphImage? OpenGraphImageOf(RenderingOptions site)
    {
        if (Image is not { } asset)
        {
            return null;
        }

        var (url, width) = (asset.Urls.Sources ?? [])
            .Select(source => (Url: MediaAddress.Resolve(site.MediaUrl, source.Url), Width: (int?)source.Width))
            .Where(source => source.Url is not null)
            .OrderBy(source => Math.Abs(source.Width!.Value - ImageWidth))
            .ThenByDescending(source => source.Width)
            .FirstOrDefault();
        if (url is null)
        {
            (url, width) = (MediaAddress.Resolve(site.MediaUrl, asset.Urls.Original), asset.Width);
        }

        if (url is null)
        {
            return null;
        }

        // A crawler reads no URL relative to the page's scheme.
        if (url.StartsWith("//", StringComparison.Ordinal))
        {
            url = new Uri(new Uri(site.Origin!), url).AbsoluteUri;
        }

        return asset is { Width: > 0 and var full, Height: > 0 and var height } && width > 0
            ? new OpenGraphImage(url, width, (int)Math.Round((double)height * width.Value / full))
            : new OpenGraphImage(url, null, null);
    }

    // Open Graph writes a locale as language_TERRITORY, and a consumer ignores one without the territory.
    private static string? OpenGraphLocale(string tag)
    {
        var parts = tag.Split('-');
        var region = parts.Skip(1).TakeWhile(part => part.Length > 1).FirstOrDefault(part => part.Length == 2 || (part.Length == 3 && part.All(char.IsAsciiDigit)));
        return region is null ? null : $"{parts[0].ToLowerInvariant()}_{region.ToUpperInvariant()}";
    }

    private sealed record OpenGraphImage(string Url, int? Width, int? Height);
}
