namespace FluentCMS.Admin.Api;

// The schema the host serves, by the opaque version each answer of the Management API names in X-Cms-Schema (ADR 0017). A
// server that sends none leaves it null, and the schema is then read once, as before the header.
internal sealed class ServedSchema
{
    // An answer other than a read of the schema or of the access came.
    public event Action? Answered;

    public string? Version { get; private set; }

    // The reads of the schema and of the access carry their version to who asked for them, which compares it then.
    public void Take(string? version, bool tell)
    {
        if (version is null)
        {
            return;
        }

        Version = version;
        if (tell)
        {
            Answered?.Invoke();
        }
    }
}
