using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;

namespace FluentCMS.Plugins.AiAssist.Admin.Api;

// What a streamed action ended with: the suggestion of its done event, or the problem of its error event.
internal sealed record AiOutcome(JsonNode? Suggestion, AiStreamProblem? Problem);

// The AI routes of the Management API (spec 5.5) over the admin's one client, the media routes the alt text of an asset
// needs, and the read of the draft whose images altText for a field offers. A refusal before the provider is asked is the client's ApiProblemException, which is not sent again, a 429 included.
// A client that only reads, as the usage page, needs no event stream.
internal sealed class AiApi(IManagementApi api, IManagementEvents? events = null)
{
    // Each piece of the suggestion goes to onDelta as it arrives. The stream ends with its done or its error event; one that
    // ends with neither, as when the connection drops, is a failure of the answer.
    public async Task<AiOutcome> RunAsync(string action, AiActionBody body, Action<string> onDelta, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(onDelta);
        var request = new ApiRequest(HttpMethod.Post, $"ai/actions/{Uri.EscapeDataString(action)}")
        {
            Body = JsonSerializer.SerializeToNode(body, AiJsonContext.Default.AiActionBody),
        };

        var stream = events ?? throw new InvalidOperationException("An action streams its suggestion, so its client needs IManagementEvents.");
        await foreach (var sent in stream.ReadAsync(request, cancellationToken))
        {
            switch (sent.Name)
            {
                case "delta" when JsonSerializer.Deserialize(sent.Data, AiJsonContext.Default.AiDelta) is { } delta:
                    onDelta(delta.Text);
                    break;
                case "done":
                    return new AiOutcome(JsonSerializer.Deserialize(sent.Data, AiJsonContext.Default.AiActionAnswer)?.Suggestion, null);
                case "error":
                    return new AiOutcome(null, JsonSerializer.Deserialize(sent.Data, AiJsonContext.Default.AiStreamProblem) ?? new AiStreamProblem());
            }
        }

        throw new HttpRequestException($"POST ai/actions/{action} ended before its last event.");
    }

    public async Task<AiUsageAnswer> UsageAsync(AiUsageQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var answer = await api.SendAsync(new ApiRequest(HttpMethod.Get, "ai/usage" + query.ToQueryString()), AiJsonContext.Default.AiUsageAnswer, cancellationToken);
        return answer.Value;
    }

    // The assets of GET /ai/fields: whether the site's assetAltText is on, the media plugin is enabled for it and the caller
    // holds media.read and media.update there, in every folder or some, which every altText needs.
    public async Task<bool> AssetsAsync(CancellationToken cancellationToken)
    {
        var answer = await api.SendAsync(new ApiRequest(HttpMethod.Get, "ai/fields"), AiJsonContext.Default.JsonObject, cancellationToken);
        return answer.Value["assets"] is JsonValue assets && assets.TryGetValue<bool>(out var allowed) && allowed;
    }

    // Whether GET /me/access in the locale says the caller may change the field of the type there, since a grant may be
    // limited to locales. A read that fails, or times out, offers nothing.
    public async Task<bool> MayUpdateAsync(string type, string field, string locale, CancellationToken cancellationToken)
    {
        try
        {
            var access = (await api.SendAsync(new ApiRequest(HttpMethod.Get, "me/access") { Locale = locale }, AiJsonContext.Default.JsonObject, cancellationToken)).Value;
            return access["types"]?[type] is JsonObject typed
                && typed["update"] is JsonValue update && update.TryGetValue<bool>(out var may) && may
                && typed["updatableFields"] is JsonArray fields && fields.Any(name => name is JsonValue value && value.TryGetValue<string>(out var text) && text == field);
        }
        catch (Exception failure) when (failure is ApiProblemException or HttpRequestException or JsonException
            || (failure is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    // The fields of the entry's saved draft in the locale named, without the fallback chain, as the server reads it for
    // altText; null for an entry that is not saved in that locale, or that the caller may not read.
    public async Task<JsonObject?> DraftAsync(string type, Guid id, IReadOnlyList<string> fields, string? locale, CancellationToken cancellationToken)
    {
        var path = $"content/{Uri.EscapeDataString(type)}/{id:D}?fallback=none&fields={string.Join(',', fields.Select(Uri.EscapeDataString))}";
        try
        {
            return (await api.SendAsync(new ApiRequest(HttpMethod.Get, path) { Locale = locale }, AiJsonContext.Default.JsonObject, cancellationToken)).Value;
        }
        catch (ApiProblemException missing) when (missing.Problem.Status is (int)HttpStatusCode.NotFound or (int)HttpStatusCode.Forbidden)
        {
            return null;
        }
    }

    // The asset with its alt text in the locale named.
    public async Task<AiMediaAsset> AssetAsync(Guid id, string? locale, CancellationToken cancellationToken)
    {
        var answer = await api.SendAsync(new ApiRequest(HttpMethod.Get, $"media/{id:D}") { Locale = locale }, AiJsonContext.Default.AiMediaAsset, cancellationToken);
        return answer.Value with { ETag = answer.EntityTag };
    }

    // In the locale the asset was read in, on its ETag: a change of the asset since is a 412, which is shown as any problem.
    public async Task SetAltAsync(AiMediaAsset asset, string alt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var request = new ApiRequest(HttpMethod.Patch, $"media/{asset.Id:D}") { Body = new JsonObject { ["alt"] = alt }, Locale = asset.Locale, IfMatch = asset.ETag };
        await api.SendAsync(request, cancellationToken);
    }
}

// The filters and the page of GET /ai/usage. From and To are days in UTC, as the daily budget counts them; To is the last day.
internal sealed record AiUsageQuery
{
    public const int PageSize = 50;

    public Guid? PrincipalId { get; init; }

    public string? Action { get; init; }

    public DateOnly? From { get; init; }

    public DateOnly? To { get; init; }

    public int Page { get; init; } = 1;

    public string ToQueryString()
    {
        List<string> parts = [];
        if (PrincipalId is { } principal)
        {
            parts.Add($"principalId={principal:D}");
        }

        if (Action is { Length: > 0 } action)
        {
            parts.Add($"action={Uri.EscapeDataString(action)}");
        }

        if (From is { } from)
        {
            parts.Add($"from={Instant(from)}");
        }

        if (To is { } to)
        {
            parts.Add($"to={Instant(to.AddDays(1))}");
        }

        parts.Add($"page={Page.ToString(CultureInfo.InvariantCulture)}");
        parts.Add($"pageSize={PageSize.ToString(CultureInfo.InvariantCulture)}");
        return "?" + string.Join('&', parts);
    }

    private static string Instant(DateOnly day) => Uri.EscapeDataString(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00Z");
}
