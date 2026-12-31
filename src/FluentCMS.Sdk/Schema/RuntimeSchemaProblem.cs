namespace FluentCMS.Schema;

/// <summary>One reason why a change of the types defined at run time is refused.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Message">What is wrong, for people.</param>
public sealed record RuntimeSchemaProblem(string Code, string Message)
{
    /// <summary>The name of the type, or <see langword="null"/> when only the message names it.</summary>
    public string? Type { get; init; }

    /// <summary>The name of the field, or <see langword="null"/> when there is none or only the message names it.</summary>
    public string? Field { get; init; }

    /// <summary>How many entries stand in the way, or <see langword="null"/> when that is not the reason.</summary>
    public long? Entries { get; init; }
}
