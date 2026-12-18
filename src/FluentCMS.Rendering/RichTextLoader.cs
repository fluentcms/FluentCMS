using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentCMS.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// Reads the references of rich text through the app's FluentCmsClient (AddHttpClient<FluentCmsClient>): the published
// entries of the entry links, one list read per type of up to 99 ids with the fields of the type's route, and each media
// node's asset from the Delivery media route. What cannot be read is left out, so its link keeps its text.
public sealed partial class RichTextLoader
{
    internal const int BatchSize = 99;

    private const string LimitExceededCode = "FCMS2207";
    private const string MediaRoute = "media";
    private const int MediaReads = 4;

    private readonly IServiceProvider services;
    private readonly RenderingOptions options;
    private readonly ILogger logger;

    internal RichTextLoader(IServiceProvider services, IOptions<RenderingOptions> options, ILogger<RichTextLoader> logger)
    {
        this.services = services;
        this.options = options.Value;
        this.logger = logger;
    }

    // In the locale of the page, the site's default when left out.
    public async Task<ResolvedReferences> LoadAsync(RichTextReferences references, string? locale = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);
        var wanted = options.Locales[0];
        if (locale is not null && !LocaleTag.TryNormalize(locale, out wanted))
        {
            throw new ArgumentException($"'{locale}' is not a well-formed BCP 47 language tag.", nameof(locale));
        }

        Dictionary<(string Type, Guid Id), string> paths = [];
        Dictionary<Guid, ImageAsset> images = [];
        var routed = references.Entries.Where(pair => options.Routes.Find(pair.Key) is not null).ToList();
        if (routed.Count == 0 && references.Media.Count == 0)
        {
            return new(paths, images);
        }

        var cms = services.GetService<FluentCmsClient>()
            ?? throw new InvalidOperationException("RichTextLoader reads through the app's FluentCmsClient: register it with AddHttpClient<FluentCmsClient> and set its BaseAddress.");

        foreach (var (type, ids) in routed)
        {
            var route = options.Routes.Find(type)!;
            foreach (var batch in ids.Chunk(BatchSize))
            {
                await foreach (var row in RowsAsync(cms, route, batch, wanted, cancellationToken))
                {
                    if (row.TryGetProperty("id", out var value) && value.TryGetGuid(out var id) && batch.Contains(id) && PathOf(route, id, wanted, row) is { } path)
                    {
                        paths[(type, id)] = path;
                    }
                }
            }
        }

        await Parallel.ForEachAsync(references.Media, new ParallelOptions { MaxDegreeOfParallelism = MediaReads, CancellationToken = cancellationToken }, async (id, token) =>
        {
            if (await ImageAsync(cms, id, token) is { } image)
            {
                lock (images)
                {
                    images[id] = image;
                }
            }
        });

        return new(paths, images);
    }

    // The rows of one batch, paged by cursor, and at most a page per id so that a host repeating a cursor cannot hold the
    // page. A singleton's list route answers its entry, which the same read takes.
    private async IAsyncEnumerable<JsonElement> RowsAsync(FluentCmsClient cms, ContentRoute route, Guid[] batch, string locale, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var query = new ContentQuery
        {
            Filter = new FieldFilter("id", FilterOperator.In, batch),
            Fields = route.Fields,
            Locale = locale,
            PageSize = batch.Length,
        };

        for (var page = 0; page < batch.Length; page++)
        {
            var read = await ReadAsync(cms, route.Type, query, cancellationToken);
            if (read is null)
            {
                yield break;
            }

            if (read.Id != Guid.Empty)
            {
                yield return JsonSerializer.SerializeToElement(read, JsonSerializerOptions.Web);
                yield break;
            }

            if (read.Values?.GetValueOrDefault("items") is { ValueKind: JsonValueKind.Array } items)
            {
                foreach (var item in items.EnumerateArray())
                {
                    yield return item;
                }
            }

            if (read.Values?.GetValueOrDefault("nextCursor") is not { ValueKind: JsonValueKind.String } next)
            {
                yield break;
            }

            query = query with { Cursor = next.GetString() };
        }
    }

    private async Task<Read?> ReadAsync(FluentCmsClient cms, string type, ContentQuery query, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                return await cms.GetSingletonAsync<Read>(type, query, cancellationToken);
            }
            catch (FluentCmsProblemException problem) when (query.PageSize is not null && problem.Code == LimitExceededCode && problem.Errors.Any(error => error.Path == "pageSize"))
            {
                // The host allows fewer entries an answer, so the batch is read in its default page size.
                return await cms.GetSingletonAsync<Read>(type, query with { PageSize = null }, cancellationToken);
            }
        }
        catch (Exception exception) when (IsReadFailure(exception, cancellationToken))
        {
            LogEntriesNotRead(logger, exception, type);
            return null;
        }
    }

    // Null for a row that is no page of the locale, as in the sitemap: a field of its route is empty or was read from
    // another locale. A route that gives a path outside the site leaves the link without one.
    private string? PathOf(ContentRoute route, Guid id, string locale, JsonElement row)
    {
        var hasFallbacks = row.TryGetProperty("fallbacks", out var fallbacks) && fallbacks.ValueKind == JsonValueKind.Object;
        Dictionary<string, string?> values = new(StringComparer.Ordinal);
        foreach (var field in route.Fields)
        {
            var value = ValueOf(row, field);
            if (string.IsNullOrEmpty(value) || (hasFallbacks && fallbacks.TryGetProperty(field.Split('.')[0], out _)))
            {
                return null;
            }

            values[field] = value;
        }

        try
        {
            return route.PathOf(new RouteEntry(route.Type, id, locale, values));
        }
        catch (InvalidOperationException exception)
        {
            LogNoPath(logger, exception, route.Type, id);
            return null;
        }
    }

    private async Task<ImageAsset?> ImageAsync(FluentCmsClient cms, Guid id, CancellationToken cancellationToken)
    {
        DeliveredMedia media;
        try
        {
            media = await cms.GetAsync<DeliveredMedia>(MediaRoute, id, null, cancellationToken);
        }
        catch (Exception exception) when (IsReadFailure(exception, cancellationToken))
        {
            if (exception is not FluentCmsProblemException { Status: HttpStatusCode.NotFound })
            {
                LogMediaNotRead(logger, exception, id);
            }

            return null;
        }

        return media.Id != id || media.IsPrivate != false
            ? null
            : ImageAsset.From(new MediaReference(id) { MimeType = media.MimeType, Width = media.Width, Height = media.Height, Alt = media.Alt, Urls = media.Urls });
    }

    // A field of the route by its path, such as slug or seo.slug; a relation or a media field is read as its id.
    private static string? ValueOf(JsonElement row, string path)
    {
        var value = row;
        foreach (var part in path.Split('.'))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
            {
                return null;
            }
        }

        return Text(value);
    }

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        JsonValueKind.Object when value.TryGetProperty("id", out var id) => Text(id),
        _ => null,
    };

    // The host answered with a problem or not at all; the page still renders, with the links it could resolve.
    private static bool IsReadFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is FluentCmsProblemException or HttpRequestException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    [LoggerMessage(LogLevel.Warning, "The entries of '{Type}' that rich text links to could not be read; their links have no href.")]
    private static partial void LogEntriesNotRead(ILogger logger, Exception exception, string type);

    [LoggerMessage(LogLevel.Warning, "The media asset {Id} of rich text could not be read; its node renders nothing.")]
    private static partial void LogMediaNotRead(ILogger logger, Exception exception, Guid id);

    [LoggerMessage(LogLevel.Warning, "The route of '{Type}' gave no path of the site for the entry {Id}; links to it have no href.")]
    private static partial void LogNoPath(ILogger logger, Exception exception, string type, Guid id);

    // The client reads an answer into an Entry: the entry of a singleton, or a page, whose members are all extension data.
    private sealed class Read : Entry
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Values { get; set; }
    }

    // The answer of GET /api/delivery/v1/media/{id}.
    private sealed class DeliveredMedia : Entry
    {
        public string? MimeType { get; set; }

        public int? Width { get; set; }

        public int? Height { get; set; }

        public string? Alt { get; set; }

        public bool? IsPrivate { get; set; }

        public MediaUrls? Urls { get; set; }
    }
}
