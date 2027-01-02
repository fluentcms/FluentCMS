namespace FluentCMS.Content;

/// <summary>One problem found while validating an entry.</summary>
/// <param name="Path">The path of the field in the API shape, such as <c>videoUrl</c>, <c>seo.metaTitle</c>, <c>sections[2].heading</c> or <c>tags[1]</c>. Empty for a problem with the entry as a whole.</param>
/// <param name="Code">A stable code, <c>FCMS21xx</c> for the built-in rules; see <see cref="ValidationErrorCodes"/>.</param>
/// <param name="Message">A message for people.</param>
public sealed record ValidationError(string Path, string Code, string Message)
{
    // Set by the rule that refuses a text with U+0000, whose refusal is told apart from that of any other rule.
    // Equality leaves it out, since nobody outside sees it.
    internal bool IsNulText { get; init; }

    /// <summary>Whether the other error has the same path, code and message.</summary>
    /// <param name="other">The error to compare with.</param>
    /// <returns>Whether the two are equal.</returns>
    public bool Equals(ValidationError? other) => other is not null && Path == other.Path && Code == other.Code && Message == other.Message;

    /// <summary>A hash of the path, the code and the message.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => HashCode.Combine(Path, Code, Message);
}
