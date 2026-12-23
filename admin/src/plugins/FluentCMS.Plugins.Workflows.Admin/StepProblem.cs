using FluentCMS.Plugins.Workflows.Admin.Api;

namespace FluentCMS.Plugins.Workflows.Admin;

// What a dialog of the panel sends: a step with its comment, or without one who the entry is assigned to.
public sealed record StepRequest(string? Transition, string? Comment, IReadOnlyList<WorkflowUser> People);

// Why a dialog stays open, in the field it is about or over them all; null closes it.
public sealed record StepProblem(string? Alert = null, string? Comment = null, string? People = null);
