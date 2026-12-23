using FluentCMS.Content;
using FluentCMS.Publishing;
using Shouldly;

namespace FluentCMS.Data.Tests.Content;

// What the gates of a test answer, and what they were asked.
internal sealed class GateState
{
    public const string Bypass = "acme.review.bypass";

    public Func<PublishGateContext, PublishGateResult> Answer { get; set; } = _ => PublishGateResult.Open;

    public Func<CancellationToken, Task>? Before { get; set; }

    public List<PublishGateContext> Asked { get; } = [];

    public void Close(string? bypass = Bypass) => Answer = _ => PublishGateResult.Closed("ACME_REVIEW", "This draft needs a review.", bypass);

    public void Open() => Answer = _ => PublishGateResult.Open;
}

// It takes the content service, as a gate that reads the entry does, and that service asks it.
internal sealed class TestGate(GateState state, IContentService content) : IPublishGate
{
    public async ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken)
    {
        if (state.Before is { } before)
        {
            await before(cancellationToken);
        }

        content.ShouldNotBeNull();
        state.Asked.Add(context);
        return state.Answer(context);
    }
}
