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
}
