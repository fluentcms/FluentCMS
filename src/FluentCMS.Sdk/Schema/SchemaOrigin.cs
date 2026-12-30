namespace FluentCMS.Schema;

/// <summary>Where a <see cref="SchemaType"/> is defined.</summary>
public enum SchemaOrigin
{
    /// <summary>In the host: a class, the fluent builder or a schema file. Only a new build or a restart changes it.</summary>
    Host = 0,

    /// <summary>In definitions kept in the database, which change while the host runs.</summary>
    Runtime = 1,
}
