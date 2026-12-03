using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluentCMS.Admin.Dashboard;

// A row of GET /activity, with the members the home page shows. An entry of content is named by its type and id only, since
// a reader of the log may not be allowed to read it.
internal sealed record ActivityRecord
{
    public Guid Id { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public string ActorKind { get; init; } = "";

    public string ActorName { get; init; } = "";

    public string Origin { get; init; } = "";

    public string Action { get; init; } = "";

    public string? TargetType { get; init; }

    public string? TargetId { get; init; }

    public string? Locale { get; init; }

    public IReadOnlyDictionary<string, string?> Details { get; init; } = new Dictionary<string, string?>();
}

internal sealed record ActivityPage
{
    public IReadOnlyList<ActivityRecord> Items { get; init; } = [];
}

// GET /system/health, which is 200 whatever the status: Healthy, Degraded or Unhealthy, for the host and each check.
internal sealed record HealthAnswer
{
    public string Status { get; init; } = "";

    public IReadOnlyList<HealthCheckAnswer> Checks { get; init; } = [];
}

internal sealed record HealthCheckAnswer
{
    public string Status { get; init; } = "";
}

// GET /system/diagnostics, of which the card shows the version and the database.
internal sealed record DiagnosticsAnswer
{
    public string Version { get; init; } = "";

    public DataProviderAnswer DataProvider { get; init; } = new();
}

internal sealed record DataProviderAnswer
{
    public string Provider { get; init; } = "";

    public string ProviderVersion { get; init; } = "";
}

// GET /jobs with a page of one, read for its total.
internal sealed record JobCountAnswer
{
    public long Total { get; init; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ActivityPage))]
[JsonSerializable(typeof(HealthAnswer))]
[JsonSerializable(typeof(DiagnosticsAnswer))]
[JsonSerializable(typeof(JobCountAnswer))]
internal sealed partial class DashboardJsonContext : JsonSerializerContext;
