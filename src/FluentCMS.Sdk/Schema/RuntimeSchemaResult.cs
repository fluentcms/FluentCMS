namespace FluentCMS.Schema;

/// <summary>The answer to a change that was applied.</summary>
/// <param name="State">What is in force now.</param>
/// <param name="Changes">What changed.</param>
public sealed record RuntimeSchemaResult(RuntimeSchemaState State, IReadOnlyList<RuntimeSchemaChange> Changes);
