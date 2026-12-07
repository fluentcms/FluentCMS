using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Components;
using FluentCMS.Plugins.Webhooks.Admin.Api;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.Webhooks.Admin;

// The texts the list, the page and the drawer of a delivery share (admin/design/webhooks.html, webhooks-webhook.html).
internal static class WebhookTexts
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    // The events by group as names, "Content: Published, Unpublished" (decided in slice S5, P7); an event the half does not
    // list keeps its code, on a line of its own.
    public static IReadOnlyList<string> Events(IReadOnlyList<string> events, IStringLocalizer<WebhooksResources> L)
    {
        List<string> lines = [];
        foreach (var (group, names) in WebhookEvents.Groups)
        {
            var chosen = names.Where(events.Contains).Select(name => L[$"Webhooks.Event.{name}"].Value).ToList();
            if (chosen.Count > 0)
            {
                lines.Add(L["Webhooks.List.EventGroup", L[$"Webhooks.Form.Group.{group}"], string.Join(", ", chosen)]);
            }
        }

        if (events.Where(item => !WebhookEvents.All.Contains(item)).ToList() is { Count: > 0 } other)
        {
            lines.Add(string.Join(", ", other));
        }

        return lines;
    }

    // The content types by the names the schema gives them, or their own names while it is not read (P8).
    public static string? Types(IReadOnlyList<string> types, IReadOnlyList<SchemaTypeDescription> schema) =>
        types.Count == 0 ? null : string.Join(", ", types.Select(name => schema.FirstOrDefault(type => type.Name == name) is { } known ? TypeName(known) : name));

    // A content type as the sidebar names it: "site-settings" with no display name is "Site settings".
    public static string TypeName(SchemaTypeDescription type) =>
        string.IsNullOrWhiteSpace(type.DisplayName) ? Readable(type.Name) : type.DisplayName;

    private static string Readable(string name)
    {
        var words = name.Replace('-', ' ').Trim();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static bool IsDone(string state) => state is "succeeded" or "failed" or "dead";

    public static string State(string state, IStringLocalizer<WebhooksResources> L) =>
        L[$"Webhooks.State.{state}"] is { ResourceNotFound: false } text ? text : state;

    public static FlBadgeTone Tone(string state) => state switch
    {
        "succeeded" => FlBadgeTone.Success,
        "failed" => FlBadgeTone.Warning,
        "dead" => FlBadgeTone.Danger,
        "pending" => FlBadgeTone.Pending,
        _ => FlBadgeTone.Neutral,
    };

    // "503 in 1,204 ms" (P10); nothing while the attempt has not been sent.
    public static string Answer(WebhookDeliveryRecord attempt, IStringLocalizer<WebhooksResources> L) => !IsDone(attempt.State)
        ? string.Empty
        : L["Webhooks.Log.AnswerIn", attempt.StatusCode is { } status ? Number(status) : L["Webhooks.Log.NoStatus"], Milliseconds(attempt.DurationMs, L)];

    public static string Milliseconds(long value, IStringLocalizer<WebhooksResources> L) => L["Webhooks.Log.Milliseconds", Number(value)];

    // The body as sent, indented when it is JSON.
    public static string Indented(string body)
    {
        try
        {
            return JsonNode.Parse(body)?.ToJsonString(IndentedJson) ?? body;
        }
        catch (JsonException)
        {
            return body;
        }
    }
}
