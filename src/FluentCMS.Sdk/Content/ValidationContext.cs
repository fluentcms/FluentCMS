using FluentCMS.Schema;

namespace FluentCMS.Content;

/// <summary>What a custom validator knows about the entry being validated, and where it reports problems.</summary>
public sealed class ValidationContext
{
    private readonly List<ValidationError> _errors;

    /// <summary>Creates a context, for the pipeline or for unit tests of a validator.</summary>
    /// <param name="type">The type of the entry.</param>
    /// <param name="values">The values of the entry, by API field name.</param>
    /// <param name="operation">The operation that causes the validation.</param>
    /// <param name="mode">Whether a draft is saved or the entry is published.</param>
    /// <param name="entry">The typed entry, if there is one.</param>
    /// <param name="field">The field being validated, or <see langword="null"/> for an entry validator.</param>
    /// <param name="path">The path of that field; defaults to its name.</param>
    /// <param name="container">The type that declares the field; defaults to <paramref name="type"/>.</param>
    public ValidationContext(
        SchemaType type,
        IReadOnlyDictionary<string, object?> values,
        OperationContext operation,
        ValidationMode mode,
        object? entry = null,
        SchemaField? field = null,
        string? path = null,
        SchemaType? container = null)
        : this(type, values, operation, mode, entry, field, path, container, [], [])
    {
    }

    private ValidationContext(
        SchemaType type,
        IReadOnlyDictionary<string, object?> values,
        OperationContext operation,
        ValidationMode mode,
        object? entry,
        SchemaField? field,
        string? path,
        SchemaType? container,
        List<ValidationError> errors,
        IReadOnlyList<ValidatedField> fields)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(operation);

        Type = type;
        Container = container ?? type;
        Values = values;
        Operation = operation;
        Mode = mode;
        Entry = entry;
        Field = field;
        Path = field is null ? "" : path ?? field.Name;
        _errors = errors;
        Fields = fields;
    }

    /// <summary>The type of the entry.</summary>
    public SchemaType Type { get; }

    /// <summary>The type that declares <see cref="Field"/>: the entry type at the top level, the component or block type for a field inside one.</summary>
    public SchemaType Container { get; }

    /// <summary>The field being validated, or <see langword="null"/> for an entry validator.</summary>
    public SchemaField? Field { get; }

    /// <summary>The path of <see cref="Field"/> in the API shape, such as <c>seo.metaTitle</c>; empty for an entry validator.</summary>
    public string Path { get; }

    /// <summary>The typed entry, or <see langword="null"/> when the entry is only a set of values.</summary>
    public object? Entry { get; }

    /// <summary>The values next to the field, by API field name. For a field of a component or block, those of the same component or block.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; }

    /// <summary>The operation that causes the validation; it gives the principal, origin, site and locale.</summary>
    public OperationContext Operation { get; }

    /// <summary>Whether a draft is saved or the entry is published.</summary>
    public ValidationMode Mode { get; }

    /// <summary>
    /// Every field the run validates, at any depth, with its path and value, so that a validator that reads for many fields
    /// can read once for all of them. Empty for a context made with the constructor.
    /// </summary>
    public IReadOnlyList<ValidatedField> Fields { get; }

    /// <summary>Every error added so far, by the declarative rules and by validators.</summary>
    public IReadOnlyList<ValidationError> Errors => _errors;

    /// <summary>Adds an error at a path.</summary>
    /// <param name="path">The path in the API shape; empty for the entry as a whole.</param>
    /// <param name="code">A stable code; plugins should use their own prefix. An empty code becomes <see cref="ValidationErrorCodes.Custom"/>.</param>
    /// <param name="message">A message for people.</param>
    public void AddError(string path, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrEmpty(message);
        _errors.Add(new ValidationError(path, string.IsNullOrEmpty(code) ? ValidationErrorCodes.Custom : code, message));
    }

    /// <summary>Adds an error to the field being validated.</summary>
    /// <param name="code">A stable code. An empty code becomes <see cref="ValidationErrorCodes.Custom"/>.</param>
    /// <param name="message">A message for people.</param>
    /// <exception cref="InvalidOperationException">There is no current field, as in an entry validator.</exception>
    public void AddError(string code, string message)
    {
        if (Field is null)
        {
            throw new InvalidOperationException("There is no current field; give the path of the error.");
        }

        AddError(Path, code, message);
    }

    internal void AddError(ValidationError error) => _errors.Add(error);

    // Shares the error list, so what a field validator reports lands in the result of the run.
    internal ValidationContext ForField(SchemaType container, SchemaField field, string path, IReadOnlyDictionary<string, object?> values) =>
        new(Type, values, Operation, Mode, Entry, field, path, container, _errors, Fields);

    // The entry-level view of the same run.
    internal ValidationContext ForEntry() =>
        new(Type, Values, Operation, Mode, Entry, null, null, null, _errors, Fields);

    // The same context with the fields the run validates, once the declarative rules have found them.
    internal ValidationContext WithFields(IReadOnlyList<ValidatedField> fields) =>
        new(Type, Values, Operation, Mode, Entry, Field, Path, Container, _errors, fields);
}

/// <summary>A field that a validation run validates.</summary>
/// <param name="Field">The field.</param>
/// <param name="Path">Its path in the API shape, such as <c>sections[0].image</c>.</param>
/// <param name="Value">Its value, as the field validators get it.</param>
public sealed record ValidatedField(SchemaField Field, string Path, object? Value);
