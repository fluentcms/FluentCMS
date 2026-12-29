using System.Text.Json.Nodes;

namespace FluentCMS.Admin.Api;

// The answer of GET and PUT .../autosave (ADR 0015, section 4): the version the changes were made on and the entry's own now,
// both 0 for an entry or a locale not saved yet, and the changed fields, which the answer of a PUT leaves out.
internal sealed record AutosaveAnswer
{
    public int BaseVersion { get; init; }

    public int CurrentVersion { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public JsonObject? Fields { get; init; }
}

internal sealed record AutosaveRead(AutosaveAnswer Answer, string EntityTag)
{
    // What a write sends while the server keeps nothing.
    public const string NoTag = "\"0\"";
}
