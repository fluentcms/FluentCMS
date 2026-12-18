namespace FluentCMS.Rendering;

// What a route builds a path from: the entry's type, id and locale and the fields its route lists.
public sealed class RouteEntry
{
    private readonly IReadOnlyDictionary<string, string?> fields;

    internal RouteEntry(string type, Guid id, string locale, IReadOnlyDictionary<string, string?> fields)
    {
        Type = type;
        Id = id;
        Locale = locale;
        this.fields = fields;
    }

    public string Type { get; }

    public Guid Id { get; }

    public string Locale { get; }

    // A field the route does not list was not read, so asking for it is a mistake of the route and not an empty value.
    public string? this[string field] =>
        fields.TryGetValue(field, out var value)
            ? value
            : throw new KeyNotFoundException($"The route of '{Type}' reads the field '{field}', which it does not list.");
}
