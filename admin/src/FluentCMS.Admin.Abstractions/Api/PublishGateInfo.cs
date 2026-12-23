namespace FluentCMS.Admin.Api;

/// <summary>What a publish of the draft by the user would meet at the publish gates, as the read of one draft says it.</summary>
public sealed record PublishGateInfo
{
    /// <summary>Whether a publish is let through.</summary>
    public bool Open { get; init; }

    /// <summary>The code of the closed gate, <c>FCMS2414</c> when a gate could not be asked, or <see langword="null"/> when open.</summary>
    public string? Code { get; init; }

    /// <summary>Why the gate is closed, in the words of the plugin that closes it, or <see langword="null"/> when open.</summary>
    public string? Message { get; init; }

    /// <summary>Whether the user may publish past the closed gate, with <c>bypassGate=true</c>.</summary>
    public bool CanBypass { get; init; }
}
