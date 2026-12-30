namespace FluentCMS.Schema;

/// <summary>What a change of the types defined at run time would do.</summary>
/// <param name="Version">The version the plan was made against, for <see cref="IRuntimeSchema.ApplyAsync"/>.</param>
/// <param name="Changes">The changes, by type and field.</param>
/// <param name="Problems">Why the change would be refused; empty when it can be applied.</param>
public sealed record RuntimeSchemaPlan(long Version, IReadOnlyList<RuntimeSchemaChange> Changes, IReadOnlyList<RuntimeSchemaProblem> Problems);
