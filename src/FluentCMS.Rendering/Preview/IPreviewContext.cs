using FluentCMS.Client;

namespace FluentCMS.Rendering;

// The preview of the current request, scoped to it. Every read but ReadDraftAsync stays published, with the app's key.
public interface IPreviewContext
{
    // The app maps the preview and the request carries a well-formed preview cookie; the token in it is proved again by
    // each draft read.
    bool IsActive { get; }

    PreviewEntry? Entry { get; }

    // The draft of the preview's entry, read with its token, for the page at the entry's route only. Null when no preview
    // is active, T is of another content type, the request is for another path, or the host refuses the token. A 400 of
    // the host for the page's own query, such as a field the type does not have, is thrown, as for a published read.
    Task<T?> ReadDraftAsync<T>(ContentQuery? query = null, CancellationToken cancellationToken = default)
        where T : Entry;
}
