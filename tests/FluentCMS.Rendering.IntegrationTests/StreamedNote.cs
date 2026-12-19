using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace FluentCMS.Rendering.IntegrationTests;

// A streaming page of a note, which holds its read until the test has the first part of the answer.
[StreamRendering]
public sealed class StreamedNote : ComponentBase
{
    private string? title;

    [Inject]
    private IPreviewContext Preview { get; set; } = default!;

    [Inject]
    private StreamGate Gate { get; set; } = default!;

    protected override async Task OnInitializedAsync()
    {
        await Gate.Opened;
        title = (await Preview.ReadDraftAsync<NoteRead>())?.Title ?? "published";
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddContent(0, title ?? "loading");
        if (title is not null)
        {
            builder.OpenComponent<PreviewBridge>(1);
            builder.CloseComponent();
        }
    }
}

public sealed class StreamGate
{
    private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Opened => opened.Task;

    public void Open() => opened.TrySetResult();
}
