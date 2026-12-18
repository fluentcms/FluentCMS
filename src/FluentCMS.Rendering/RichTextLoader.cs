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
    // With the id filter's own node, 99 ids are core's default MaxFilterNodes of 100.
    internal const int BatchSize = 99;

    private const string InvalidParameterCode = "FCMS2201";
    private const string LimitExceededCode = "FCMS2207";
    private const string MediaRoute = "media";
    private const int MediaReads = 4;

    private readonly IServiceProvider services;
    private readonly RenderingOptions options;
    private readonly RichTextLoaderState state;
    private readonly ILogger logger;

    internal RichTextLoader(IServiceProvider services, IOptions<RenderingOptions> options, RichTextLoaderState state, ILogger<RichTextLoader> logger)
    {
        this.services = services;
        this.options = options.Value;
        this.state = state;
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
            foreach (var row in await EntriesAsync(cms, route, [.. ids], wanted, cancellationToken))
            {
                if (row.TryGetProperty("id", out var value) && value.TryGetGuid(out var id) && ids.Contains(id) && PathOf(route, id, wanted, row) is { } path)
                {
                    paths[(type, id)] = path;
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

    // The rows of the linked entries of a type, in batches that shrink while the host's MaxFilterNodes refuses them. A
    // singleton refuses a filter, so it is read whole, once known for the app's lifetime; the ids keep only its own.
    private async Task<List<JsonElement>> EntriesAsync(FluentCmsClient cms, ContentRoute route, Guid[] ids, string locale, CancellationToken cancellationToken)
    {
        List<JsonElement> rows = [];
        var at = 0;
        while (at < ids.Length)
        {
            if (state.Singletons.ContainsKey(route.Type))
            {
                rows.AddRange(await SingletonAsync(cms, route, locale, cancellationToken));
                break;
            }

            var batch = ids[at..Math.Min(at + state.BatchSize, ids.Length)];
            var outcome = await BatchAsync(cms, route, batch, locale, rows, cancellationToken);
            if (outcome == Outcome.FilterTooLarge && batch.Length > 1)
            {
                state.BatchSize = Math.Max(1, batch.Length / 2);
                continue;
            }

            if (outcome == Outcome.Singleton)
            {
                state.Singletons.TryAdd(route.Type, 0);
                continue;
            }

            if (outcome == Outcome.Failed)
            {
                break;
            }

            at += batch.Length;
        }

        return rows;
    }

    private enum Outcome
    {
        Read,
        Failed,
        FilterTooLarge,
        Singleton,
    }

    // One batch, paged by cursor, and at most a page per id so that a host repeating a cursor cannot hold the page. A host
    // whose MaxPageSize is under the batch's refuses the page size, and the rest is read in its default page size.
    private async Task<Outcome> BatchAsync(FluentCmsClient cms, ContentRoute route, Guid[] batch, string locale, List<JsonElement> rows, CancellationToken cancellationToken)
    {
        var query = new ContentQuery
        {
            Filter = new FieldFilter("id", FilterOperator.In, batch),
            Fields = route.Fields,
            Locale = locale,
            PageSize = state.PageSizeRefused ? null : batch.Length,
        };

        for (var pages = 0; pages < batch.Length;)
        {
            Read read;
            try
            {
                read = await cms.GetSingletonAsync<Read>(route.Type, query, cancellationToken);
            }
            catch (FluentCmsProblemException problem) when (problem.Code == LimitExceededCode && Names(problem, "pageSize") && query.PageSize is not null)
            {
                state.PageSizeRefused = true;
                query = query with { PageSize = null };
                continue;
            }
            catch (FluentCmsProblemException problem) when (problem.Code == LimitExceededCode && Names(problem, "filter"))
            {
                if (batch.Length == 1)
                {
                    NotRead(problem, route.Type);
                    return Outcome.Failed;
                }

                return Outcome.FilterTooLarge;
            }
            catch (FluentCmsProblemException problem) when (problem.Code == InvalidParameterCode && problem.Errors.Any(error => error.Path?.StartsWith("filter[", StringComparison.Ordinal) == true))
            {
                return Outcome.Singleton;
            }
            catch (Exception exception) when (IsReadFailure(exception, cancellationToken))
            {
                NotRead(exception, route.Type);
                return Outcome.Failed;
            }

            pages++;

            // A host that ignores the filter on a singleton answers its entry.
            if (read.Id != Guid.Empty)
            {
                rows.Add(JsonSerializer.SerializeToElement(read, JsonSerializerOptions.Web));
                return Outcome.Read;
            }

            if (read.Values?.GetValueOrDefault("items") is { ValueKind: JsonValueKind.Array } items)
            {
                rows.AddRange(items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object));
            }

            if (read.Values?.GetValueOrDefault("nextCursor") is not { ValueKind: JsonValueKind.String } next)
            {
                return Outcome.Read;
            }

            query = query with { Cursor = next.GetString() };
        }

        return Outcome.Read;
    }

    private async Task<List<JsonElement>> SingletonAsync(FluentCmsClient cms, ContentRoute route, string locale, CancellationToken cancellationToken)
    {
        try
        {
            var read = await cms.GetSingletonAsync<Read>(route.Type, new ContentQuery { Fields = route.Fields, Locale = locale }, cancellationToken);
            return read.Id == Guid.Empty ? [] : [JsonSerializer.SerializeToElement(read, JsonSerializerOptions.Web)];
        }
        catch (Exception exception) when (IsReadFailure(exception, cancellationToken))
        {
            NotRead(exception, route.Type);
            return [];
        }
    }

    private static bool Names(FluentCmsProblemException problem, string path) => problem.Errors.Any(error => error.Path == path);

    // A type the key cannot read or that is gone fails on every page, so it is a warning once and then a debug line.
    private void NotRead(Exception exception, string type)
    {
        var level = LevelOf($"entries:{type}");
        LogEntriesNotRead(logger, level, exception, type);
    }

    private LogLevel LevelOf(string key) => state.Warned.TryAdd(key, 0) ? LogLevel.Warning : LogLevel.Debug;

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
            var level = LevelOf($"path:{route.Type}");
            LogNoPath(logger, level, exception, route.Type, id);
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
                var level = LevelOf("media");
                LogMediaNotRead(logger, level, exception, id);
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

    // The host answered with a problem, with what the client cannot read, or not at all; the page still renders, with the
    // links it could resolve.
    private static bool IsReadFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is FluentCmsProblemException or HttpRequestException or JsonException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    [LoggerMessage("The entries of '{Type}' that rich text links to could not be read; their links have no href.")]
    private static partial void LogEntriesNotRead(ILogger logger, LogLevel level, Exception exception, string type);

    [LoggerMessage("The media asset {Id} of rich text could not be read; its node renders nothing.")]
    private static partial void LogMediaNotRead(ILogger logger, LogLevel level, Exception exception, Guid id);

    [LoggerMessage("The route of '{Type}' gave no path of the site for the entry {Id}; links to it have no href.")]
    private static partial void LogNoPath(ILogger logger, LogLevel level, Exception exception, string type, Guid id);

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
