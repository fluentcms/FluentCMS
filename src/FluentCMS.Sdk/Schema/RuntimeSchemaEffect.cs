namespace FluentCMS.Schema;

/// <summary>What a <see cref="RuntimeSchemaChange"/> means for the entries that are stored.</summary>
public enum RuntimeSchemaEffect
{
    /// <summary>Nothing changes for a stored entry.</summary>
    None,

    /// <summary>An entry is held to the new rule when it is next saved or published. It is not rewritten or unpublished.</summary>
    AtNextSave,

    /// <summary>The entries or values are kept but no longer shown.</summary>
    Hidden,

    /// <summary>The entries or values are shown again.</summary>
    Shown,

    /// <summary>Entries in the trash, or old versions of an entry, are deleted sooner than before.</summary>
    KeptShorter,
}
