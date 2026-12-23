namespace FluentCMS.Publishing;

/// <summary>The answer of an <see cref="IPublishGate"/>: <see cref="Open"/>, or one made with <see cref="Closed"/>.</summary>
public sealed record PublishGateResult
{
    private PublishGateResult(string? code, string? message, string? bypassPermission)
    {
        Code = code;
        Message = message;
        BypassPermission = bypassPermission;
    }

    /// <summary>The gate lets the publish through.</summary>
    public static PublishGateResult Open { get; } = new(null, null, null);

    /// <summary>Whether the gate lets the publish through.</summary>
    public bool IsOpen => Code is null;

    /// <summary>The code of a closed gate, or <see langword="null"/> when it is open.</summary>
    public string? Code { get; }

    /// <summary>The message of a closed gate for people, or <see langword="null"/> when it is open.</summary>
    public string? Message { get; }

    /// <summary>
    /// The permission that lets a principal publish past the closed gate when it asks to, or <see langword="null"/> when none
    /// does. The principal holds it in the site, from a grant with no site limit when the type is global. The system principal,
    /// outside a scheduled run, needs none.
    /// </summary>
    public string? BypassPermission { get; }

    /// <summary>The gate refuses the publish.</summary>
    /// <param name="code">A stable code; plugins should use their own prefix.</param>
    /// <param name="message">A message for people. It reaches the client, so it holds nothing that a principal who may read the draft should not see.</param>
    /// <param name="bypassPermission">The permission that lets a principal publish anyway when it asks to, or <see langword="null"/> for none.</param>
    /// <returns>The result.</returns>
    public static PublishGateResult Closed(string code, string message, string? bypassPermission = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentException.ThrowIfNullOrEmpty(message);

        return new(code, message, string.IsNullOrEmpty(bypassPermission) ? null : bypassPermission);
    }
}
