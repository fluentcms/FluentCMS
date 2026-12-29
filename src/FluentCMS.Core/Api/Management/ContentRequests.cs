using System.Text.Json;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Identity.PreviewTokens;
using FluentCMS.Publishing;
using Microsoft.AspNetCore.Http;

namespace FluentCMS.Core.Api.Management;

// The bodies of the schedule and bulk routes as the engine's requests. A key the request does not use is refused rather
// than ignored, as the engine refuses a value its operation does not use.
internal static class ContentRequests
{
    private static readonly string[] ScheduleKeys = ["action", "at", "timeZone", "bypassGate"];
    private static readonly string[] PreviewTokenKeys = ["minutes", "locale"];
    private static readonly string[] AutosaveKeys = ["baseVersion", "fields"];
    private static readonly string[] BulkKeys = ["operation", "entries", "items", "cap", "patch", "bypassGate"];
    private static readonly string[] ItemKeys = ["id", "patch", "expectedVersion"];
    private const string FallbackParameter = "fallback";
    private const string LimitParameter = "limit";
    private const string BypassGateKey = "bypassGate";

    // With a time zone, at is the wall-clock time there and has no offset; without one, it is an instant and has one.
    public static ScheduleRequest Schedule(JsonElement body)
    {
        List<ValidationError> errors = [];
        Unknown(body, ScheduleKeys, "", errors);

        var action = body.TryGetProperty("action", out var actionValue) ? ActionOf(actionValue, "action", errors) : Missing<ScheduleAction>("action", errors);
        var zone = body.TryGetProperty("timeZone", out var zoneValue) && zoneValue.ValueKind != JsonValueKind.Null
            ? zoneValue.ValueKind == JsonValueKind.String ? zoneValue.GetString() : Invalid<string>("timeZone", "The time zone is a string, such as Europe/Berlin.", errors)
            : null;
        var (instant, localTime) = body.TryGetProperty("at", out var atValue) ? Moment(atValue, zone is not null, errors) : Missing<(DateTimeOffset, DateTime)>("at", errors);
        var bypass = Bypass(body, errors);

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        return (zone is null ? ScheduleRequest.At(action, instant) : ScheduleRequest.AtLocalTime(action, localTime, zone)) with { BypassGate = bypass };
    }

    // Every key may be left out, and so may the body.
    public static PreviewTokenRequest PreviewToken(JsonElement? body)
    {
        if (body is not { } json)
        {
            return new PreviewTokenRequest(null, null);
        }

        List<ValidationError> errors = [];
        Unknown(json, PreviewTokenKeys, "", errors);
        var minutes = json.TryGetProperty("minutes", out var minutesValue) ? Integer(minutesValue, "minutes", errors) : null;
        var locale = json.TryGetProperty("locale", out var localeValue) && localeValue.ValueKind != JsonValueKind.Null
            ? localeValue.ValueKind == JsonValueKind.String ? localeValue.GetString() : Invalid<string>("locale", "The locale is a string, such as fr-CA.", errors)
            : null;

        return errors.Count > 0 ? throw new ValidationException(errors) : new PreviewTokenRequest(minutes, locale);
    }

    // The fields are not looked into here: the service leaves out those the caller may not write, and checks no value.
    public static (int BaseVersion, JsonElement Fields) Autosave(JsonElement body)
    {
        List<ValidationError> errors = [];
        Unknown(body, AutosaveKeys, "", errors);
        var version = body.TryGetProperty("baseVersion", out var versionValue)
            ? versionValue.ValueKind == JsonValueKind.Number && versionValue.TryGetInt32(out var number) && number >= 0
                ? number
                : Invalid<int>("baseVersion", "'baseVersion' is the version the changes were made on; 0 for an entry or a locale not created yet.", errors)
            : Missing<int>("baseVersion", errors);
        var fields = body.TryGetProperty("fields", out var fieldsValue)
            ? fieldsValue.ValueKind == JsonValueKind.Object ? fieldsValue : Invalid<JsonElement>("fields", "'fields' is an object of the changed fields.", errors)
            : Missing<JsonElement>("fields", errors);

        return errors.Count > 0 ? throw new ValidationException(errors) : (version, fields);
    }

    public static ScheduleAction Action(string action) =>
        Parse(action) ?? throw new ValidationException([new ValidationError("action", QueryErrorCodes.InvalidValue, $"'{action}' is not publish or unpublish.")]);

    // A bulk request takes the filter parameters of a list and nothing else of its grammar.
    public static ContentFilter? BulkFilter(HttpRequest request, ApiRequest api)
    {
        OnlyParameters(request, filter: true);
        return RequestQuery.Parse(request, api, single: false).Filter;
    }

    // A full update says with fallback=none that its values were read without fallback, so that none of them is an echo
    // of the chain and each is stored as sent.
    public static UpdateOptions Update(HttpRequest request) =>
        request.Query[FallbackParameter] switch
        {
            [] => new UpdateOptions(),
            ["none"] => new UpdateOptions { ReadFallback = LocaleFallback.None },
            _ => throw new ValidationException([new ValidationError(FallbackParameter, QueryErrorCodes.InvalidValue, "fallback takes none.")]),
        };

    // The limit of a read of versions, read as a list reads its own; the service holds it to a list's page size.
    public static int? Limit(HttpRequest request) =>
        request.Query[LimitParameter] switch
        {
            [] => null,
            [var text] when int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var limit) && limit >= 1 => limit,
            [_] => throw new ValidationException([new ValidationError(LimitParameter, QueryErrorCodes.InvalidValue, "limit takes a whole number of at least 1.")]),
            _ => throw new ValidationException([new ValidationError(LimitParameter, QueryErrorCodes.InvalidParameter, "'limit' is given more than once.")]),
        };

    // A publish has no body, so it asks for the bypass of a closed gate in its query.
    public static bool BypassGate(HttpRequest request) =>
        request.Query[BypassGateKey] switch
        {
            [] or ["false"] => false,
            ["true"] => true,
            _ => throw new ValidationException([new ValidationError(BypassGateKey, QueryErrorCodes.InvalidValue, "bypassGate takes true or false.")]),
        };

    // What the bridge reads, the site and the locale, for a bulk request its filter, for a full update its fallback, for a
    // read of versions its limit and for a publish its bypass.
    public static void OnlyParameters(HttpRequest request, bool filter, bool fallback = false, bool limit = false, bool bypassGate = false)
    {
        var refused = request.Query.Keys
            .Where(key => key is not (RequestBridge.SiteParameter or RequestBridge.LocaleParameter)
                && !(filter && (key == "filter" || key.StartsWith("filter[", StringComparison.Ordinal)))
                && !(fallback && key == FallbackParameter)
                && !(limit && key == LimitParameter)
                && !(bypassGate && key == BypassGateKey))
            .Select(key => new ValidationError(key, QueryErrorCodes.InvalidParameter, $"'{key}' does not apply to this request."))
            .ToList();
        if (refused.Count > 0)
        {
            throw new ValidationException(refused);
        }
    }

    public static BulkRequest Bulk(JsonElement body, ContentFilter? filter)
    {
        List<ValidationError> errors = [];
        Unknown(body, BulkKeys, "", errors);

        var operation = body.TryGetProperty("operation", out var operationValue) ? OperationOf(operationValue, errors) : Missing<BulkOperation>("operation", errors);
        var request = new BulkRequest
        {
            Operation = operation,
            Entries = body.TryGetProperty("entries", out var entries) ? Array(entries, "entries", errors, (item, path) => Entry(item, path, errors)) : null,
            Items = body.TryGetProperty("items", out var items) ? Array(items, "items", errors, (item, path) => Item(item, path, errors)) : null,
            Filter = filter,
            Cap = body.TryGetProperty("cap", out var cap) ? Integer(cap, "cap", errors) : null,
            Patch = body.TryGetProperty("patch", out var patch) ? Document(patch, "patch", errors) : null,
            BypassGate = Bypass(body, errors),
        };

        return errors.Count > 0 ? throw new ValidationException(errors) : request;
    }

    private static bool Bypass(JsonElement body, List<ValidationError> errors) =>
        body.TryGetProperty(BypassGateKey, out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False or JsonValueKind.Null => false,
            _ => Invalid<bool>(BypassGateKey, "'bypassGate' is true or false.", errors),
        };

    private static BulkItem Item(JsonElement item, string path, List<ValidationError> errors)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return Invalid<BulkItem>(path, "An item is an object with an id.", errors) ?? new BulkItem(Guid.Empty);
        }

        Unknown(item, ItemKeys, path + ".", errors);
        var id = item.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String && Guid.TryParseExact(idValue.GetString(), "D", out var parsed)
            ? parsed
            : Invalid<Guid>(path + ".id", "The id of an item is an entry id.", errors);

        return new BulkItem(id)
        {
            Patch = item.TryGetProperty("patch", out var patch) ? Document(patch, path + ".patch", errors) : null,
            ExpectedVersion = item.TryGetProperty("expectedVersion", out var expected) ? Integer(expected, path + ".expectedVersion", errors) : null,
        };
    }

    private static IReadOnlyList<T>? Array<T>(JsonElement value, string path, List<ValidationError> errors, Func<JsonElement, string, T> read)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return Invalid<IReadOnlyList<T>>(path, $"'{path}' is an array.", errors);
        }

        return [.. value.EnumerateArray().Select((item, index) => read(item, $"{path}[{index}]"))];
    }

    private static ContentDocument Entry(JsonElement value, string path, List<ValidationError> errors) =>
        value.ValueKind == JsonValueKind.Object ? RequestBody.Document(value) : Invalid<ContentDocument>(path, $"'{path}' is an object.", errors) ?? [];

    private static ContentDocument? Document(JsonElement value, string path, List<ValidationError> errors) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Object => RequestBody.Document(value),
        _ => Invalid<ContentDocument>(path, $"'{path}' is an object.", errors),
    };

    private static int? Integer(JsonElement value, string path, List<ValidationError> errors) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number when value.TryGetInt32(out var number) => number,
        _ => Invalid<int?>(path, $"'{path}' is a whole number.", errors),
    };

    // The text decides which: the reader gives a time written without an offset the unspecified kind, and one with an offset another.
    private static (DateTimeOffset Instant, DateTime LocalTime) Moment(JsonElement value, bool inZone, List<ValidationError> errors)
    {
        if (value.ValueKind != JsonValueKind.String || !value.TryGetDateTime(out var parsed))
        {
            return Invalid<(DateTimeOffset, DateTime)>("at", "The time is an ISO 8601 date and time, such as 2027-03-01T09:00:00Z.", errors);
        }

        var hasOffset = parsed.Kind != DateTimeKind.Unspecified;
        if (inZone)
        {
            return hasOffset ? Invalid<(DateTimeOffset, DateTime)>("at", "A time in a time zone is the wall-clock time there, without an offset.", errors) : (default, parsed);
        }

        return hasOffset && value.TryGetDateTimeOffset(out var instant)
            ? (instant, default)
            : Invalid<(DateTimeOffset, DateTime)>("at", "A time without a time zone needs an offset, such as Z.", errors);
    }

    private static ScheduleAction ActionOf(JsonElement value, string path, List<ValidationError> errors) =>
        (value.ValueKind == JsonValueKind.String ? Parse(value.GetString()) : null) ?? Invalid<ScheduleAction>(path, "The action is publish or unpublish.", errors);

    private static ScheduleAction? Parse(string? action) => action switch
    {
        "publish" => ScheduleAction.Publish,
        "unpublish" => ScheduleAction.Unpublish,
        _ => null,
    };

    private static BulkOperation OperationOf(JsonElement value, List<ValidationError> errors) =>
        (value.ValueKind == JsonValueKind.String ? value.GetString() : null) switch
        {
            "create" => BulkOperation.Create,
            "update" => BulkOperation.Update,
            "publish" => BulkOperation.Publish,
            "unpublish" => BulkOperation.Unpublish,
            "delete" => BulkOperation.Delete,
            _ => Invalid<BulkOperation>("operation", "The operation is create, update, publish, unpublish or delete.", errors),
        };

    private static void Unknown(JsonElement body, string[] known, string prefix, List<ValidationError> errors) =>
        errors.AddRange(body.EnumerateObject()
            .Where(property => !known.Contains(property.Name, StringComparer.Ordinal))
            .Select(property => new ValidationError(prefix + property.Name, ValidationErrorCodes.InvalidValue, $"'{property.Name}' is not part of this request.")));

    private static T Missing<T>(string path, List<ValidationError> errors)
        where T : struct
    {
        errors.Add(new ValidationError(path, ValidationErrorCodes.Required, $"'{path}' is required."));
        return default;
    }

    private static T? Invalid<T>(string path, string message, List<ValidationError> errors)
    {
        errors.Add(new ValidationError(path, ValidationErrorCodes.InvalidValue, message));
        return default;
    }
}
