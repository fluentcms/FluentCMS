namespace FluentCMS.Admin.Api;

/// <summary>A schedule of an entry that was refused at its time, as the read of one draft says it.</summary>
public sealed record RefusedScheduleInfo
{
    /// <summary>What was scheduled: <c>publish</c> or <c>unpublish</c>.</summary>
    public string? Action { get; init; }

    /// <summary>When it was refused.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The codes of the refusal, such as <c>FCMS2413</c> and the code of the closed gate. They name no field.</summary>
    public IReadOnlyList<string> Codes { get; init; } = [];
}
