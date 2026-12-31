namespace FluentCMS.Schema;

/// <summary>How the deletion of a type or a field for good stands.</summary>
public enum RuntimeSchemaPurgeStatus
{
    /// <summary>A job of it waits for its time.</summary>
    Waiting,

    /// <summary>A job of it runs.</summary>
    Running,

    /// <summary>Its job ran out of attempts. Asked for again, the deletion starts again.</summary>
    Failed,

    /// <summary>The entries or the values are gone.</summary>
    Done,
}

/// <summary>What a deletion for good came to when it was asked for.</summary>
/// <param name="State">The definitions in force now.</param>
/// <param name="JobId">The id of the job that was queued, or of the one that waits or runs already. It is <see langword="null"/> for a component, which has no entries and is gone at once.</param>
public sealed record RuntimeSchemaPurgeResult(RuntimeSchemaState State, Guid? JobId);

/// <summary>A deletion of a type or a field for good.</summary>
/// <param name="TypeId">The id of the type, which for a field is the type that had it.</param>
/// <param name="FieldId">The id of the field, or <see langword="null"/> when the type itself is deleted.</param>
/// <param name="JobId">The id of its job that runs or waits, else of the one that ended last.</param>
/// <param name="Status">How it stands.</param>
public sealed record RuntimeSchemaPurge(string TypeId, string? FieldId, Guid JobId, RuntimeSchemaPurgeStatus Status)
{
    /// <summary>The error of the last attempt, while the deletion has failed or waits for another attempt.</summary>
    public string? Error { get; init; }
}
