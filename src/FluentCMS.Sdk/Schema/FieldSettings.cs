namespace FluentCMS.Schema;

/// <summary>The keys of <see cref="SchemaField.Settings"/> that the built-in field types and the media field use.</summary>
public static class FieldSettings
{
    /// <summary>For a slug field, the name of the field the slug is generated from. A string.</summary>
    public const string Source = "source";

    /// <summary>For a select field, the allowed values. A list of strings.</summary>
    public const string Options = "options";

    /// <summary>For a component field, the name of the component. A string.</summary>
    public const string Component = "component";

    /// <summary>For a blocks field, the names of the allowed blocks; for a rich text field, the blocks it may hold inline. A list of strings.</summary>
    public const string Blocks = "blocks";

    /// <summary>For a decimal field, the number of significant digits. A whole number.</summary>
    public const string Precision = "precision";

    /// <summary>For a decimal field, the number of digits after the decimal point. A whole number.</summary>
    public const string Scale = "scale";

    /// <summary>For a media field, the types of asset it takes: MIME types such as <c>image/png</c> or families such as <c>image/*</c>. A list of strings.</summary>
    public const string Accept = "accept";
}
