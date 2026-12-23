namespace FluentCMS.Publishing;

/// <summary>Which locale of an entry a publish acts on, the version that was reviewed, and whether it goes past a closed <see cref="IPublishGate"/>.</summary>
public sealed record PublishOptions
{
    /// <summary>The locale, or <see langword="null"/> for that of the operation.</summary>
    public string? Locale { get; init; }

    /// <summary>The version of the draft that was reviewed, or <see langword="null"/> for whatever the draft holds.</summary>
    public int? ExpectedVersion { get; init; }

    /// <summary>
    /// Publishes although a gate is closed, for a principal that holds the bypass permission of every closed gate in the site,
    /// from a grant with no site limit when the type is global. The bypass is recorded in the activity log. Without a closed gate it changes nothing.
    /// </summary>
    public bool BypassGate { get; init; }
}
