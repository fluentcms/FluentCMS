namespace FluentCMS.Publishing;

/// <summary>What asks an <see cref="IPublishGate"/>.</summary>
public enum PublishGateOperation
{
    /// <summary>A publish of one entry, or a read that tells whether one would be let through.</summary>
    Publish = 1,

    /// <summary>A schedule of a publish, when it is made or moved to another time.</summary>
    Schedule = 2,

    /// <summary>The job that publishes a scheduled entry at its time.</summary>
    ScheduledRun = 3,

    /// <summary>One item of a bulk publish.</summary>
    Bulk = 4,
}
