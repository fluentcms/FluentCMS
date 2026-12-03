using FluentCMS.Admin;

namespace FluentCMS.Plugins.AiAssist.Admin;

// What the panel asks the server for. Images are the media ids the user chooses among for altText, of the entry DocumentId
// names for a field, and Targets the locales translate offers. ForAsset saves an accepted alt text on the asset, and leaves
// the form's draft as it is.
public sealed record AiSuggestionRequest
{
    public required string Action { get; init; }

    public required string Label { get; init; }

    public string? Type { get; init; }

    public string? Field { get; init; }

    public string? Locale { get; init; }

    public string? Text { get; init; }

    public Guid? DocumentId { get; init; }

    public IReadOnlyList<Guid> Images { get; init; } = [];

    public IReadOnlyList<AiTargetLocale> Targets { get; init; } = [];

    public bool ForAsset { get; init; }
}

// A locale translate may write into, with the name the panel shows for it.
public sealed record AiTargetLocale(string Code, string Name);

// The text the user accepted, and for translate the locale it is for.
public sealed record AiAccepted(string Text, string? Locale);

// The panel of a suggestion (spec 5.5) is shown over the page through the shell's overlays and answers what the user
// accepted, or null when the user declined it, stopped it or it failed, so that the draft changes only by an acceptance.
// The panel went with the admin's view layer and comes back in slice S5 of the rebuild (#3743). Until then there is
// nothing to accept a suggestion in, and every request is answered as declined.
internal static class AiSuggestions
{
    public static Task<AiAccepted?> AskAsync(IAdminOverlays overlays, AiSuggestionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<AiAccepted?>(null);
    }
}
