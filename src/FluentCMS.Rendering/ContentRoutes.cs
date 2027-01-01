using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;

namespace FluentCMS.Rendering;

// How an entry of each type becomes a path of the site, declared once: entry links, the canonical URL, alternates, the
// preview redirect and the sitemap all use it. It is not routing; the app keeps its own @page routes.
public sealed class ContentRoutes
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 256,
        Converters = { new MomentConverter() },
    };

    private readonly Dictionary<string, ContentRoute> routes = new(StringComparer.Ordinal);

    internal ContentRoutes()
    {
    }

    // The fields are those the path reads, which are read with the entry; the path starts with a single '/'.
    public ContentRoute Map(string type, IReadOnlyList<string> fields, Func<RouteEntry, string> path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(path);

        if (fields.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"A field of the route of '{type}' is empty.", nameof(fields));
        }

        var route = new ContentRoute(type, [.. fields.Distinct(StringComparer.Ordinal)], path);
        if (!routes.TryAdd(type, route))
        {
            throw new ArgumentException($"The type '{type}' has a route already.", nameof(type));
        }

        return route;
    }

    // The path the route of an entry gives it in a locale, for a list page, a menu or a link, computed as the sitemap's is.
    // Null for a type with no route, for an entry that is no page of the locale, since a field of its route is empty, was
    // not read or was read from a fallback locale or the entry was read in another locale, and for an entry whose values
    // give no path of the site or make the route throw. An entry of a type that is not localized has one in every locale.
    public string? PathOf(Entry entry, string locale)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(locale);
        if (!LocaleTag.TryNormalize(locale, out var wanted))
        {
            throw new ArgumentException($"'{locale}' is not a well-formed BCP 47 language tag.", nameof(locale));
        }

        var type = TypeOf(entry) ?? throw new InvalidOperationException($"{entry.GetType().Name} has no [ContentType] attribute, so its route cannot be told.");
        return Find(type) is { } route && (string.IsNullOrEmpty(entry.Locale) || entry.Locale == wanted)
            ? route.LocalPathOf(RowOf(entry), entry.Id, wanted)
            : null;
    }

    internal IReadOnlyCollection<ContentRoute> All => routes.Values;

    internal ContentRoute? Find(string type) => routes.GetValueOrDefault(type);

    internal static string? TypeOf(Entry entry) => entry.GetType().GetCustomAttribute<ContentTypeAttribute>()?.Name;

    // An entry as the row of the Delivery API it was read from, which a route reads its fields of.
    internal static JsonElement RowOf(Entry entry) => JsonSerializer.SerializeToElement(entry, entry.GetType(), Json);

    // A moment as the host writes it (EntryJson.Moment), so that a route reads the same text of an entry's class as of the
    // host's answer: the serializer's own ends in +00:00 and not in Z.
    private sealed class MomentConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDateTimeOffset();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
    }
}
