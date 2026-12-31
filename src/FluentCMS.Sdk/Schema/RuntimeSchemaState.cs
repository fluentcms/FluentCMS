namespace FluentCMS.Schema;

/// <summary>The definitions in force of the types defined at run time.</summary>
/// <param name="Definitions">The JSON of every type, what is retired included, with the id of each type and field.</param>
/// <param name="Version">The version, which rises with each change. It is 0 before the first.</param>
/// <param name="UpdatedAt">When the last change was applied, or <see langword="null"/> before the first.</param>
/// <param name="UpdatedBy">The id of the user who applied it, or <see langword="null"/> when it was no user.</param>
public sealed record RuntimeSchemaState(string Definitions, long Version, DateTimeOffset? UpdatedAt, Guid? UpdatedBy)
{
    /// <summary>
    /// The ids of the fields whose index is being built, after they were marked as indexed or unique. A query on such a field
    /// gives the same entries as after, only slower.
    /// </summary>
    public IReadOnlyList<string> Building { get; init; } = [];

    /// <summary>Whether the other state has the same values, with the ids of <see cref="Building"/> compared one by one.</summary>
    /// <param name="other">The state to compare with.</param>
    /// <returns><see langword="true"/> when they are the same.</returns>
    public bool Equals(RuntimeSchemaState? other) =>
        other is not null
        && Definitions == other.Definitions
        && Version == other.Version
        && UpdatedAt == other.UpdatedAt
        && UpdatedBy == other.UpdatedBy
        && Building.SequenceEqual(other.Building);

    /// <summary>A hash code that is the same for equal states.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(Definitions, Version, UpdatedAt, UpdatedBy);
}
