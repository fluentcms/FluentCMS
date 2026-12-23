namespace FluentCMS.Publishing;

/// <summary>
/// Thrown when an <see cref="IPublishGate"/> is closed for a publish or a schedule of one, and the principal did not ask to
/// bypass it or may not. Nothing is written, and the HTTP layer maps the exception to a 409 problem details response with the
/// code <c>FCMS2413</c>, the message, and the code of the gate in <c>errors</c>.
/// </summary>
public sealed class PublishGateClosedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="gateCode">The code the gate gave.</param>
    /// <param name="message">The message the gate gave.</param>
    public PublishGateClosedException(string gateCode, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrEmpty(gateCode);
        ArgumentException.ThrowIfNullOrEmpty(message);
        GateCode = gateCode;
    }

    /// <summary>The code the gate gave.</summary>
    public string GateCode { get; }
}
