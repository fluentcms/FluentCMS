namespace FluentCMS.Schema;

/// <summary>How the values of a <see cref="SchemaType"/> are stored.</summary>
public enum SchemaStorage
{
    /// <summary>In the columns of tables of the type's own. Every type of the host is stored so.</summary>
    Table = 0,

    /// <summary>As JSON documents in tables that all such types share. Every type defined at run time is stored so.</summary>
    Document = 1,
}
