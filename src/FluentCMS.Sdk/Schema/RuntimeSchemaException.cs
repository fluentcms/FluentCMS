namespace FluentCMS.Schema;

/// <summary>
/// Thrown when <see cref="IRuntimeSchema"/> refuses a change, which has then changed nothing. The HTTP layer answers 409 when
/// what is stored stands in the way, such as a version that moved or a type that has entries, 404 for an id that nothing has,
/// and 400 when the definitions are wrong.
/// </summary>
public sealed class RuntimeSchemaException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="problems">Why the change is refused, at least one.</param>
    /// <param name="current">What is in force, when the change was made against another version.</param>
    public RuntimeSchemaException(IReadOnlyList<RuntimeSchemaProblem> problems, RuntimeSchemaState? current = null)
        : base(Describe(problems))
    {
        Problems = problems;
        Current = current;
    }

    /// <summary>Why the change is refused.</summary>
    public IReadOnlyList<RuntimeSchemaProblem> Problems { get; }

    /// <summary>What is in force, with who applied it and when, when another change came first; otherwise <see langword="null"/>.</summary>
    public RuntimeSchemaState? Current { get; }

    private static string Describe(IReadOnlyList<RuntimeSchemaProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentOutOfRangeException.ThrowIfZero(problems.Count, nameof(problems));

        return string.Join(Environment.NewLine, problems.Select(problem => $"{problem.Code}: {problem.Message}"));
    }
}
