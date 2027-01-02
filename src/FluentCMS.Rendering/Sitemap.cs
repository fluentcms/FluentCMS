using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using FluentCMS.Client;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Rendering;

// The published entries of the routed types as sitemap URLs, read from the Delivery API, and the XML of the sitemap and
// of its index.
internal static partial class Sitemap
{
    // The most URLs a file may hold by the sitemap protocol.
    public const int UrlLimit = 50_000;

    private const int PageSize = 100;
    private const string NotFoundCode = "FCMS3104";
    private const string LimitExceededCode = "FCMS2207";
    private const string Namespace = "http://www.sitemaps.org/schemas/sitemap/0.9";
    private const string AlternateNamespace = "http://www.w3.org/1999/xhtml";

    internal sealed record Url(string Location, DateTimeOffset? LastModified, IReadOnlyList<(string Language, string Location)> Alternates);

    private sealed record Translation(string Locale, string Location, DateTimeOffset? LastModified);

    // The entries of a type left out for one kind of fault. WarnedFailures warns of no more of them than its limit, so only
    // the first are kept with what their route threw, which a list of thousands would hold until it is read.
    internal sealed class Fault
    {
        public int Count { get; private set; }

        public List<(Guid Id, RouteRefusal Refusal)> First { get; } = [];

        public void Add(Guid id, RouteRefusal refusal)
        {
            Count++;
            if (First.Count < WarnedFailures.EntryLimit)
            {
                First.Add((id, refusal));
            }
        }
    }

    // LeftOut has the entries left out for what their route made of them, which a new version of the app may mend.
    public static async Task<(IReadOnlyList<Url> Urls, IReadOnlySet<Guid> LeftOut)> ReadAsync(FluentCmsClient client, RenderingOptions options, WarnedFailures warned, ILogger logger, CancellationToken cancellationToken)
    {
        List<Url> urls = [];
        HashSet<Guid> leftOut = [];
        foreach (var route in options.Routes.All.Where(route => route.Sitemap))
        {
            Dictionary<Guid, List<Translation>> entries = [];
            List<(string Locale, FluentCmsProblemException Problem)> notFound = [];
            HashSet<Guid> refused = [];
            Dictionary<string, Fault> faults = [];
            foreach (var locale in options.Locales)
            {
                await foreach (var row in RowsAsync(client, route, locale, problem => notFound.Add((locale, problem)), cancellationToken))
                {
                    var id = row.GetProperty("id").GetGuid();
                    if (TranslationOf(route, id, locale, row, options.Origin!, refusal => Refuse(id, refusal)) is not { } translation)
                    {
                        continue;
                    }

                    if (!entries.TryGetValue(id, out var translations))
                    {
                        entries[id] = translations = [];
                    }

                    // A list that changes while it is paged can give an entry twice.
                    if (!translations.Any(other => other.Locale == locale))
                    {
                        translations.Add(translation);
                    }
                }
            }

            // A singleton that is not translated answers 404 in some locales; a type that is misspelled or that the key does
            // not read answers it in all of them.
            if (notFound.Count == options.Locales.Count)
            {
                // Without an output cache, every request reads the list.
                var level = warned.LevelOf($"sitemap-type:{route.Type}") == LogLevel.Warning ? LogLevel.Error : LogLevel.Debug;
                LogTypeNotFound(logger, level, notFound[0].Problem, route.Type);
            }
            else
            {
                foreach (var (locale, problem) in notFound)
                {
                    LogNotFound(logger, problem, route.Type, locale);
                }
            }

            leftOut.UnionWith(refused);
            foreach (var (kind, fault) in faults)
            {
                // Each is counted, up to the limit of an hour, so that the next read warns only of an entry that is new; the line
                // names such a one.
                var added = fault.First.Where(entry => warned.LevelOf($"sitemap:{route.Type}:{kind}", entry.Id) == LogLevel.Warning).ToList();
                var (id, refusal) = added.Count > 0 ? added[0] : fault.First[0];
                var level = added.Count > 0 ? LogLevel.Warning : LogLevel.Debug;
                var exception = refusal.ExceptionFor(logger, level);
                LogNoPath(logger, level, exception, route.Type, fault.Count, refusal.Text, id);
            }

            urls.AddRange(entries.Values.SelectMany(translations => UrlsOf(translations, options.Locales[0])));

            // An entry counts once, for the first locale that has no path for it.
            void Refuse(Guid id, RouteRefusal refusal)
            {
                if (!refused.Add(id))
                {
                    return;
                }

                if (!faults.TryGetValue(refusal.Kind, out var fault))
                {
                    faults[refusal.Kind] = fault = new Fault();
                }

                fault.Add(id, refusal);
            }
        }

        return (urls, leftOut);
    }

    public static byte[] WriteUrls(IEnumerable<Url> urls) => Write(writer =>
    {
        writer.WriteStartElement("urlset", Namespace);
        writer.WriteAttributeString("xmlns", "xhtml", null, AlternateNamespace);
        foreach (var url in urls)
        {
            writer.WriteStartElement("url", Namespace);
            writer.WriteElementString("loc", Namespace, url.Location);
            if (url.LastModified is { } modified)
            {
                writer.WriteElementString("lastmod", Namespace, modified.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            }

            foreach (var (language, location) in url.Alternates)
            {
                writer.WriteStartElement("xhtml", "link", AlternateNamespace);
                writer.WriteAttributeString("rel", "alternate");
                writer.WriteAttributeString("hreflang", language);
                writer.WriteAttributeString("href", location);
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    });

    public static byte[] WriteIndex(IEnumerable<string> files) => Write(writer =>
    {
        writer.WriteStartElement("sitemapindex", Namespace);
        foreach (var file in files)
        {
            writer.WriteStartElement("sitemap", Namespace);
            writer.WriteElementString("loc", Namespace, file);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    });

    private static byte[] Write(Action<XmlWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) }))
        {
            write(writer);
        }

        return stream.ToArray();
    }

    // One URL for each distinct address of the entry. Locales that share one, as when a route does not read the locale,
    // have no alternates to name unless another has its own.
    private static IEnumerable<Url> UrlsOf(List<Translation> translations, string defaultLocale)
    {
        var locations = translations.GroupBy(translation => translation.Location, StringComparer.Ordinal).ToList();
        List<(string, string)> alternates = [];
        if (locations.Count > 1)
        {
            alternates.AddRange(translations.Select(translation => (translation.Locale, translation.Location)));
            if (translations.Find(translation => translation.Locale == defaultLocale) is { } main)
            {
                alternates.Add(("x-default", main.Location));
            }
        }

        return locations.Select(location => new Url(location.Key, location.Max(translation => translation.LastModified), alternates));
    }

    // Null for a row that is no page of the locale, or whose values give no path of the site.
    private static Translation? TranslationOf(ContentRoute route, Guid id, string locale, JsonElement row, string origin, Action<RouteRefusal> refused)
    {
        if (route.LocalPathOf(row, id, locale, refused) is not { } path)
        {
            return null;
        }

        DateTimeOffset? modified = row.TryGetProperty("updatedAt", out var updatedAt) && updatedAt.ValueKind == JsonValueKind.String
            ? updatedAt.GetDateTimeOffset()
            : null;

        // Percent-encoded, as the protocol asks of a URL.
        return new Translation(locale, new Uri(origin + path).AbsoluteUri, modified);
    }

    private static async IAsyncEnumerable<JsonElement> RowsAsync(FluentCmsClient client, ContentRoute route, string locale, Action<FluentCmsProblemException> notFound, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var query = new ContentQuery { Locale = locale, Fields = [.. route.Fields.Append("updatedAt").Distinct(StringComparer.Ordinal)] };
        Read read;
        try
        {
            // The list route of any type, without a page size, which a singleton refuses.
            read = await client.GetSingletonAsync<Read>(route.Type, query, cancellationToken);
        }
        catch (FluentCmsProblemException problem) when (problem.Status == HttpStatusCode.NotFound && problem.Code == NotFoundCode)
        {
            notFound(problem);
            yield break;
        }

        // A singleton answers its entry, any other type a page of its entries.
        if (read.Id != Guid.Empty)
        {
            yield return ContentRoutes.RowOf(read);
            yield break;
        }

        int? pageSize = PageSize;
        while (true)
        {
            foreach (var item in read.Values!["items"].EnumerateArray())
            {
                yield return item;
            }

            if (!read.Values.TryGetValue("nextCursor", out var next) || next.ValueKind != JsonValueKind.String)
            {
                yield break;
            }

            var page = query with { Cursor = next.GetString(), PageSize = pageSize };
            try
            {
                read = await client.GetSingletonAsync<Read>(route.Type, page, cancellationToken);
            }
            catch (FluentCmsProblemException problem) when (pageSize is not null && problem.Code == LimitExceededCode && problem.Errors.Any(error => error.Path == "pageSize"))
            {
                // The host allows less than 100 an answer, so the rest is read in its default page size.
                pageSize = null;
                read = await client.GetSingletonAsync<Read>(route.Type, page with { PageSize = null }, cancellationToken);
            }
        }
    }

    [LoggerMessage("The sitemap has no entry of '{Type}': the Delivery API found none in any locale. Check the name of the type and what the delivery key reads.")]
    private static partial void LogTypeNotFound(ILogger logger, LogLevel level, Exception exception, string type);

    [LoggerMessage(LogLevel.Debug, "The sitemap has no entry of '{Type}' in the locale '{Locale}'.")]
    private static partial void LogNotFound(ILogger logger, Exception exception, string type, string locale);

    [LoggerMessage("The route of '{Type}' gives no path of the site for {Count} of its entries, so the sitemap leaves those addresses out; it {Result} for the entry {Id}. A path starts with a single '/' and has no spaces.")]
    private static partial void LogNoPath(ILogger logger, LogLevel level, Exception? exception, string type, int count, string result, Guid id);

    // The client reads an answer into an Entry: the entry of a singleton, or a page, whose members are all extension data.
    private sealed class Read : Entry
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Values { get; set; }
    }
}
