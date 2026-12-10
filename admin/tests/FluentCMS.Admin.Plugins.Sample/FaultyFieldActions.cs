using FluentCMS.Admin.Actions;

namespace FluentCMS.Admin.Plugins.Sample;

// Field actions the half does not declare: a test's own manifest names them, so that the sample's manifest stays as its
// attributes say.
public sealed class ClearFieldAction : FieldActionBase
{
    public override string Label => "Clear";

    public override string? ConfirmationText(FieldActionContext context) => $"Clear {context.Field.Name}?";

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(FieldActionResult.Replace(null));
}

public sealed class ThrowingFieldAction : FieldActionBase
{
    public override string Label => "Throw";

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The sample's field action failed.");
}

// Offered on no field, whatever its value.
public sealed class NeverFieldAction : FieldActionBase
{
    public override string Label => "Never";

    public override ValueTask<bool> AppliesToAsync(FieldActionContext context, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(FieldActionResult.Unchanged);
}

// A label that ends with "…", as an action that asks in a panel of its own has.
public sealed class AskingFieldAction : FieldActionBase
{
    public override string Label => "Rewrite…";

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(FieldActionResult.Replace(System.Text.Json.Nodes.JsonValue.Create("rewritten")));
}

// Gives an object, which no text field takes.
public sealed class ObjectFieldAction : FieldActionBase
{
    public override string Label => "Object";

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(FieldActionResult.Replace(new System.Text.Json.Nodes.JsonObject { ["a"] = 1 }));
}

// Puts a text into the field of another locale, the one the test names, as a translation does.
public sealed class ElsewhereFieldAction : FieldActionBase
{
    public static string Locale { get; set; } = "fr";

    public static string Text { get; set; } = "ailleurs";

    // Whether the form it ran in was a side panel, by the entry, which each test makes anew.
    public static System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> InSidePanel { get; } = new();

    public override string Label => "Elsewhere";

    public override Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EntryId is { } entry)
        {
            InSidePanel[entry] = context.InSidePanel;
        }

        return Task.FromResult(FieldActionResult.ReplaceIn(Locale, System.Text.Json.Nodes.JsonValue.Create(Text)));
    }
}

// Answers when the test releases it, whatever its token says, with a text for the field.
public sealed class HeldFieldAction : FieldActionBase
{
    public static TaskCompletionSource Release { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Set as the action answers.
    public static TaskCompletionSource Answered { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override string Label => "Held";

    public override async Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken)
    {
        await Release.Task;
        Answered.TrySetResult();
        return FieldActionResult.Replace(System.Text.Json.Nodes.JsonValue.Create("late"));
    }
}

// Throws ObjectDisposedException when the test releases it, as an action that used something of a form that went would.
public sealed class DisposedFieldAction : FieldActionBase
{
    public static TaskCompletionSource Release { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Set as the action throws.
    public static TaskCompletionSource Thrown { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override string Label => "Disposed";

    public override async Task<FieldActionResult> RunAsync(FieldActionContext context, CancellationToken cancellationToken)
    {
        await Release.Task;
        Thrown.TrySetResult();
        throw new ObjectDisposedException("form");
    }
}
