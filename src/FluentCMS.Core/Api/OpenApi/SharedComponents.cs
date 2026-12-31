using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Api.Management;
using FluentCMS.Core.Idempotency;
using FluentCMS.Publishing;

namespace FluentCMS.Core.Api.OpenApi;

// The components every deployment has: the problem body, the shapes of the content routes that are not an entry, and the
// query parameters of the grammar of spec 4.4 that do not depend on the type.
internal static class SharedComponents
{
    public const string Problem = "problem";
    public const string ProblemResponse = "problem";
    public const string ProblemMediaType = "application/problem+json";
    public const string PublishWarning = "publish-warning";
    public const string BridgeLocale = "bridge-locale";
    public const string SettingsIfMatch = "settings-if-match";
    public const string PreferencesIfMatch = "preferences-if-match";
    public const string VersionIfMatch = "version-if-match";

    public static readonly string[] SingleParameters = ["status", "fallback", "fields", "populate", "depth", "richText"];

    public static readonly string[] PageParameters = ["page", "pageSize", "offset", "limit", "cursor", "withTotal"];

    public static IEnumerable<(string Name, JsonObject Schema)> Schemas()
    {
        yield return (Problem, new JsonObject
        {
            ["type"] = "object",
            ["description"] = "An RFC 9457 problem. code is the FCMS code, errors lists validation errors with the path of each, and current is the entry as it is now on a 412.",
            ["properties"] = new JsonObject
            {
                ["type"] = String("urn:fluentcms:error:{code}"),
                ["title"] = String(),
                ["status"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                ["detail"] = String(),
                ["instance"] = String(),
                ["code"] = String("The FCMS code, such as FCMS3104."),
                ["errors"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject { ["path"] = String(), ["code"] = String(), ["message"] = String() },
                    },
                },
                ["current"] = new JsonObject { ["type"] = "object" },
                ["traceId"] = String(),
            },
        });

        yield return (PublishWarning, new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["path"] = String(),
                ["code"] = String(),
                ["message"] = String(),
                ["targetType"] = String(),
                ["targetId"] = Uuid(),
            },
            ["required"] = new JsonArray("path", "code", "message"),
        });

        yield return ("schedule", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["action"] = Action(),
                ["locale"] = String(),
                ["runAt"] = DateTime(),
                ["timeZone"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                ["version"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
            },
        });

        yield return ("schedule-request", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "at has an offset, or is the wall-clock time in timeZone without one.",
            ["properties"] = new JsonObject
            {
                ["action"] = Action(),
                ["at"] = String("An ISO 8601 date and time, such as 2027-03-01T09:00:00Z."),
                ["timeZone"] = String("An IANA time zone, such as Europe/Berlin."),
                ["bypassGate"] = Boolean("true schedules a publish past a closed publish gate, as bypassGate of a publish. Only for publish."),
            },
            ["required"] = new JsonArray("action", "at"),
            ["additionalProperties"] = false,
        });

        yield return ("autosave-request", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["baseVersion"] = new JsonObject { ["type"] = "integer", ["format"] = "int32", ["minimum"] = 0, ["description"] = "The version of the draft the changes were made on; 0 for an entry or a locale not created yet." },
                ["fields"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = true, ["description"] = "The changed fields with their whole values, which are not validated. A field the type does not have or the caller may not write is left out." },
            },
            ["required"] = new JsonArray("baseVersion", "fields"),
            ["additionalProperties"] = false,
        });
        yield return ("autosave", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "What the signed-in user changed and has not saved. No one else reads it, and the entry does not hold it.",
            ["properties"] = new JsonObject
            {
                ["baseVersion"] = new JsonObject { ["type"] = "integer", ["format"] = "int32", ["description"] = "The version of the draft the changes were made on." },
                ["currentVersion"] = new JsonObject { ["type"] = "integer", ["format"] = "int32", ["description"] = "The version of the draft now, 0 when there is none. It differs from baseVersion when the entry was saved since." },
                ["updatedAt"] = DateTime(),
                ["fields"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = true, ["description"] = "The changed fields. Left out of the answer of a write." },
            },
            ["required"] = new JsonArray("baseVersion", "currentVersion", "updatedAt"),
        });
        yield return ("preview-token-request", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Both may be left out, and so may the body.",
            ["properties"] = new JsonObject
            {
                ["minutes"] = new JsonObject { ["type"] = "integer", ["format"] = "int32", ["minimum"] = 1, ["description"] = "How long the token lasts, up to FluentCms:PreviewTokens:MaximumLifetime; DefaultLifetime when left out." },
                ["locale"] = String("The one locale the token reads, such as fr-CA. Left out, it reads any locale of the entry."),
            },
            ["additionalProperties"] = false,
        });

        yield return ("preview-token", new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Send the token as Authorization: Preview <token> to GET the entry on the Delivery API with status=draft. It reads nothing else and cannot be revoked; it ends at expiresAt, expiresIn seconds after it was issued.",
            ["properties"] = new JsonObject
            {
                ["token"] = String(),
                ["scheme"] = String("The Authorization scheme to send the token with: Preview."),
                ["expiresAt"] = DateTime(),
                ["expiresIn"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["format"] = "int32",
                    ["minimum"] = 60,
                    ["description"] = "How long the token lasts from its issue, in whole seconds: expiresAt less the moment it was issued. A client whose clock differs from the server's ends it that long after its own request.",
                },
                ["type"] = String(),
                ["id"] = Uuid(),
                ["site"] = Uuid(),
                ["locale"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                ["url"] = new JsonObject
                {
                    ["type"] = new JsonArray("string", "null"),
                    ["format"] = "uri",
                    ["description"] = "The type's template of the settings area preview, filled with the draft's values and the token; null when the type has no template, when a placeholder has no value the caller may read, or when the template says {token:post}, which post answers.",
                },
                ["post"] = new JsonObject
                {
                    ["type"] = new JsonArray("object", "null"),
                    ["description"] = "For a template that says {token:post}: the draft's page, which holds no token, and the field of the form (application/x-www-form-urlencoded) that the token is posted to it in; null otherwise, and when a placeholder has no value the caller may read.",
                    ["properties"] = new JsonObject
                    {
                        ["url"] = new JsonObject { ["type"] = "string", ["format"] = "uri" },
                        ["field"] = String(),
                    },
                    ["required"] = new JsonArray("url", "field"),
                },
                ["publishedUrl"] = new JsonObject
                {
                    ["type"] = new JsonArray("string", "null"),
                    ["format"] = "uri",
                    ["description"] = "The same template filled with the published row of the locale that gave the draft, without the token's query parameter; null when the type has no template, when a placeholder has no value the caller may read, or when that locale has no published row.",
                },
            },
            ["required"] = new JsonArray("token", "scheme", "expiresAt", "expiresIn", "type", "id", "site"),
        });

        yield return ("versions", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["items"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["number"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                            ["locale"] = String(),
                            ["status"] = Enum<EntryStatus>(),
                            ["authorId"] = Uuid(),
                            ["authorKind"] = Enum<PrincipalKind>(),
                            ["authorName"] = String(),
                            ["origin"] = Enum<Origin>(),
                            ["clientId"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                            ["message"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                            ["createdAt"] = DateTime(),
                        },
                    },
                },
            },
            ["required"] = new JsonArray("items"),
        });

        yield return ("diff", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["from"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                ["to"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                ["changes"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["path"] = String(),
                            ["kind"] = Enum<VersionChangeKind>(),
                            ["before"] = new JsonObject(),
                            ["after"] = new JsonObject(),
                        },
                    },
                },
            },
        });

        yield return ("bulk-result", new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["items"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["index"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                            ["id"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["format"] = "uuid" },
                            ["status"] = Enum<BulkItemStatus>(),
                            ["version"] = new JsonObject { ["type"] = "integer", ["format"] = "int32" },
                            ["warnings"] = new JsonObject { ["type"] = "array", ["items"] = Ref(PublishWarning) },
                            ["problem"] = Ref(Problem),
                        },
                    },
                },
                ["cancelled"] = new JsonObject { ["type"] = "boolean" },
            },
        });
    }

    public static IEnumerable<(string Name, JsonObject Parameter)> Parameters()
    {
        yield return ("site", Query("site", String("A site id or slug, as the X-Cms-Site header. The default site when neither is given.")));
        yield return ("locale", Query("locale", String("A BCP 47 tag, as the X-Cms-Locale header, or all for every locale of an entry as { id, locales }. The site's default locale when neither is given.")));
        yield return (BridgeLocale, Query("locale", String("A locale of the site, as the X-Cms-Locale header. A route beside content refuses one the site does not have and reads nothing by it.")));
        yield return ("status", Query("status", Enum(["published", "draft"]), "Delivery reads published entries and the Management API drafts unless this says otherwise. Delivery reads drafts only with a preview key or a token with the draft scope."));
        yield return ("fallback", Query("fallback", Enum(["none"]), "none reads only what the locale holds; otherwise empty fields come through the site's fallback chain."));
        yield return ("read-fallback", Query("fallback", Enum(["none"]), "none says the values were read with fallback=none, so each is stored as sent. Otherwise a value of a localizable field that is empty in this locale and equals what the fallback chain serves is taken as an echo of a read with fallback, and is not stored."));
        yield return ("q", Query("q", String(), "Text to search for. The search index finds the matching entries, and the filter, sort and page apply to them. A list whose search reached the most matches the index gives says so with searchTruncated. Refused with FCMS2211 when the instance has no search index."));
        yield return ("fields", Query("fields", String(), "Comma-separated fields to return; a component's field is component.field."));
        yield return ("populate", Query("populate", String(), "Comma-separated relations to return as entries instead of ids, or * for all of them."));
        yield return ("depth", Query("depth", new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, "How deep populate goes. Needs populate."));
        yield return ("richText", Query("richText", Enum(["json", "html", "markdown"]), "The form of rich text fields; json by default."));
        yield return ("page", Query("page", new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, "A page number, with pageSize. Not with offset, limit or cursor."));
        yield return ("pageSize", Query("pageSize", new JsonObject { ["type"] = "integer", ["minimum"] = 1 }));
        yield return ("offset", Query("offset", new JsonObject { ["type"] = "integer", ["minimum"] = 0 }, "How many entries to skip, with limit."));
        yield return ("limit", Query("limit", new JsonObject { ["type"] = "integer", ["minimum"] = 1 }));
        yield return ("versions-limit", Query("limit", new JsonObject { ["type"] = "integer", ["minimum"] = 1 }, "The most versions to answer, the newest; all of them when left out. At most the page size cap of a list (FluentCms:Query:MaxPageSize, 100 by default), as limit on a list."));
        yield return ("bypass-gate", Query("bypassGate", new JsonObject { ["type"] = "boolean" }, "true publishes past a closed publish gate, for a caller that holds the bypass permission of the gate in the site, from a grant with no site limit when the type is global. Otherwise a closed gate refuses the publish with FCMS2413. The bypass is recorded in the activity log."));
        yield return ("cursor", Query("cursor", String(), "The nextCursor of the previous page, sent back as it came. A cursor is neither opaque nor signed, and its form may change, so do not read or build one."));
        yield return ("withTotal", Query("withTotal", new JsonObject { ["type"] = "boolean" }, "Whether the list carries its total, which costs a count. Delivery counts only with true, the Management API unless it is false."));
        yield return ("if-match", Header("If-Match", required: true, "The version read, as its ETag, such as \"7\"; \"0\" adds a locale the entry does not have."));
        yield return ("if-match-optional", Header("If-Match", required: false, "The version read, as its ETag, such as \"7\". Without it, or with *, the current version is used."));
        yield return (SettingsIfMatch, Header("If-Match", required: true, "The version of the setting read, as its ETag, such as \"7\"; \"0\" when nothing is stored for it, as the read says."));
        yield return (PreferencesIfMatch, Header("If-Match", required: false, "The ETag of the preferences read, a hash of their values. Without it, or with *, the write applies to whatever is stored."));
        yield return (VersionIfMatch, Header("If-Match", required: true, "The version read, as its ETag, such as \"7\". Without it the write is refused with a 428."));
        yield return ("autosave-if-match", Header("If-Match", required: true, "The ETag of the autosave last read or written; \"0\" when there was none. Without it the write is refused with a 428, and with another a 412."));
        yield return ("idempotency-key", IdempotencyKey());
    }

    public static JsonObject ProblemResponseBody() => new()
    {
        ["description"] = "A problem.",
        ["headers"] = new JsonObject { [SchemaHeader.Name] = new JsonObject { ["$ref"] = $"#/components/headers/{SchemaHeader.Name}" } },
        ["content"] = new JsonObject { [ProblemMediaType] = new JsonObject { ["schema"] = Ref(Problem) } },
    };

    public static JsonObject SchemaHeaderBody() => new()
    {
        ["description"] = "The version of the schema the host serves, on every response of the Management API to an authenticated caller and on none of the Delivery API. It is an opaque text, the same on every instance with the same schema and another one after any change GET /schema shows, so a client that keeps that answer reads it again when the value differs from the one it came with.",
        ["schema"] = String(),
    };

    public static JsonObject Ref(string schema) => new() { ["$ref"] = $"#/components/schemas/{schema}" };

    public static JsonObject ParameterRef(string parameter) => new() { ["$ref"] = $"#/components/parameters/{parameter}" };

    public static JsonObject String(string? description = null)
    {
        JsonObject json = new() { ["type"] = "string" };
        if (description is not null)
        {
            json["description"] = description;
        }

        return json;
    }

    public static JsonObject Enum(IEnumerable<string> values) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(value => (JsonNode)value)]) };

    public static JsonObject Enum<T>()
        where T : struct, System.Enum => Enum(System.Enum.GetNames<T>().Select(JsonNamingPolicy.CamelCase.ConvertName));

    public static JsonObject Boolean(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Uuid() => new() { ["type"] = "string", ["format"] = "uuid" };

    private static JsonObject DateTime() => new() { ["type"] = "string", ["format"] = "date-time" };

    private static JsonObject Action() => Enum<ScheduleAction>();

    public static JsonObject Query(string name, JsonObject schema, string? description = null)
    {
        JsonObject json = new() { ["name"] = name, ["in"] = "query" };
        if ((description ?? schema["description"]?.GetValue<string>()) is { } text)
        {
            json["description"] = text;
            schema.Remove("description");
        }

        json["schema"] = schema;
        return json;
    }

    private static JsonObject IdempotencyKey()
    {
        var header = Header(
            IdempotencyStore.Header,
            required: false,
            "A key of the client's own, such as a UUID, that makes a repeat of the request answer what the first answered instead of running again. It is kept for the principal and site for FluentCms:Idempotency:Window (24 hours by default). The same key with another request is FCMS3141 (422), and a repeat while the first still runs is FCMS3142 (409).");
        header["schema"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = IdempotencyStore.MaxKeyLength, ["pattern"] = "^[!-~]+$" };
        return header;
    }

    private static JsonObject Header(string name, bool required, string description) => new()
    {
        ["name"] = name,
        ["in"] = "header",
        ["required"] = required,
        ["description"] = description,
        ["schema"] = String(),
    };
}
