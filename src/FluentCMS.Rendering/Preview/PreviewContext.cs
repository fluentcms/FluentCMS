using System.Reflection;
using FluentCMS.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

internal sealed class PreviewContext(IHttpContextAccessor accessor, PreviewReader reader, PreviewMapped mapped, IOptions<RenderingOptions> options) : IPreviewContext
{
    private PreviewSession? session;
    private bool read;
    private Task<string?>? draftPath;

    public bool IsActive => Session is not null;

    public PreviewEntry? Entry => Session?.Entry;

    private PreviewSession? Session
    {
        get
        {
            if (!read)
            {
                session = mapped.IsMapped && accessor.HttpContext is { } context ? PreviewCookie.Read(context.Request, options.Value) : null;
                read = true;
            }

            return session;
        }
    }

    public async Task<T?> ReadDraftAsync<T>(ContentQuery? query = null, CancellationToken cancellationToken = default)
        where T : Entry
    {
        if (Session is not { } current
            || typeof(T).GetCustomAttribute<ContentTypeAttribute>() is { } attribute && attribute.Name != current.Entry.Type
            || !await IsDraftPageAsync(cancellationToken))
        {
            return null;
        }

        try
        {
            return await reader.DraftClient(current.Token).GetAsync<T>(
                current.Entry.Type,
                current.Entry.Id,
                (query ?? new ContentQuery()) with { Locale = current.Entry.Locale, Status = QueryStatus.Draft },
                cancellationToken);
        }
        catch (FluentCmsProblemException problem) when (PreviewReader.IsRefused(problem))
        {
            return null;
        }
    }

    // The draft shows only at its own path, which its route builds from the draft's fields with the token, so a token the
    // host refuses shows it nowhere; read once a request.
    internal async Task<bool> IsDraftPageAsync(CancellationToken cancellationToken)
    {
        if (Session is not { } current || accessor.HttpContext is not { } context)
        {
            return false;
        }

        draftPath ??= DraftPathAsync(current, cancellationToken);
        return await draftPath is { } path && PathString.FromUriComponent(path) == context.Request.Path;
    }

    // A token the host refuses shows no draft, nor does a route that gives no local path for it, such as after its slug was
    // saved as one.
    private async Task<string?> DraftPathAsync(PreviewSession current, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.DraftPathAsync(current, cancellationToken);
        }
        catch (Exception exception) when (exception is PreviewReader.PreviewRouteException || (exception is FluentCmsProblemException problem && PreviewReader.IsRefused(problem)))
        {
            return null;
        }
    }
}
