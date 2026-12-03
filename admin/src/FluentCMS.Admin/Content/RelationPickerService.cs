using System.Text.Json;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Pickers;

namespace FluentCMS.Admin.Content;

// The relation picker (spec 4.9): one dialog, which the overlay outlet draws once, for the relation fields of every form and
// the relation filters of the list. A type the schema does not have, which the caller may not read, has no picker and answers
// null. A pick that starts while another is open answers the other with null.
internal sealed class RelationPickerService(SiteMetadata metadata) : IRelationPicker
{
    private int _dialogs;

    public event Action? Changed;

    public RelationPick? Current { get; private set; }

    public Task<IReadOnlyList<ContentEntry>?> PickAsync(RelationPickerRequest request, CancellationToken cancellationToken = default) =>
        PickAsync(request, create: null, cancellationToken);

    // With create, a type with no entry yet offers "New {type}" in the empty picker, which closes it without a choice; create
    // runs once it has closed. A relation field passes it for a caller who may create entries of the target.
    internal async Task<IReadOnlyList<ContentEntry>?> PickAsync(RelationPickerRequest request, Func<Task>? create, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_dialogs == 0)
        {
            // A pick nobody draws would wait for an answer forever.
            throw new InvalidOperationException("The shell draws no relation picker: AdminOverlayOutlet is not rendered.");
        }

        // A schema that cannot be read opens no picker, as a type it does not have.
        SchemaDescription schema;
        try
        {
            schema = await metadata.GetSchemaAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }

        if (schema.Types.FirstOrDefault(type => type.Name == request.Type) is not { } target)
        {
            return null;
        }

        Current?.Answer(null);
        var pick = Current = new RelationPick(target, request, () => Changed?.Invoke()) { CanCreate = create is not null };
        Changed?.Invoke();
        IReadOnlyList<ContentEntry>? answer;
        using (cancellationToken.Register(() => pick.Answer(null)))
        {
            answer = await pick.Answered;
        }

        if (pick.Creating && create is not null)
        {
            await create();
        }

        return answer;
    }

    internal void Attach() => _dialogs++;

    internal void Detach() => _dialogs--;
}

// One opening of the picker, answered once: with the chosen entries, or null when it closed without a choice.
internal sealed class RelationPick(SchemaTypeDescription target, RelationPickerRequest request, Action answered)
{
    private readonly TaskCompletionSource<IReadOnlyList<ContentEntry>?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SchemaTypeDescription Target => target;

    public RelationPickerRequest Request => request;

    public bool CanCreate { get; init; }

    // "New {type}" closed the picker.
    public bool Creating { get; private set; }

    public Task<IReadOnlyList<ContentEntry>?> Answered => _answer.Task;

    public bool Done => _answer.Task.IsCompleted;

    public void Answer(IReadOnlyList<ContentEntry>? entries)
    {
        if (_answer.TrySetResult(entries))
        {
            answered();
        }
    }

    public void AnswerCreate()
    {
        Creating = !Done;
        Answer(null);
    }
}
