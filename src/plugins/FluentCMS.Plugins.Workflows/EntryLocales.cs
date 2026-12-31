using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Localization;
using FluentCMS.Schema;
using FluentCMS.Sites;

namespace FluentCMS.Plugins.Workflows;

// The locales a request may name to reach an entry by its row: that of the row, or for a type that is not localized, whose
// row has none, each locale of the site. Core checks the locale of the request there too, so a caller whose grants are
// limited to one locale reads and moves such an entry in that one alone.
internal sealed class EntryLocales(ILocaleResolver locales, SchemaModel schema, IEffectiveAccess access, IContentSurface surface, IOperationContextAccessor operations)
{
    private (OperationContext Operation, ContentAccess Access)? _access;

    public bool IsLocalized(string type) => schema.FindContentType(type) is { Localized: true };

    // None for a row from before the type became localized or stopped being so, which no read finds any more.
    public async ValueTask<IReadOnlyList<string>> OfAsync(string type, string locale, SiteId site, CancellationToken cancellationToken)
    {
        if (schema.FindContentType(type) is not { } known || known.Localized == (locale.Length == 0))
        {
            return [];
        }

        try
        {
            return known.Localized
                ? [await locales.ResolveAsync(new LocaleRequest(site) { Parameter = locale }, cancellationToken)]
                : await locales.ListAsync(site, cancellationToken);
        }
        catch (ValidationException)
        {
            // The site no longer has the locale, or is gone.
            return [];
        }
    }

    // Those worth asking for the caller of the current operation. One is enough when a grant without a condition gives
    // what is asked, since the others then answer the same.
    public async ValueTask<IReadOnlyList<string>> OfCallerAsync(string type, string locale, SiteId site, bool update, CancellationToken cancellationToken)
    {
        var all = await OfAsync(type, locale, site, cancellationToken);
        return all.Count > 1 && await ReadsAllAsync(type, cancellationToken) && (!update || await UpdatesAllAsync(type, cancellationToken)) ? [all[0]] : all;
    }

    // Those of the types that the caller of the current operation may read in some locale of the site. What core describes
    // is of the locale of the operation, and a grant may be limited to another. The access is described once, and of another
    // locale only the types it leaves out are asked, since a description is of the whole schema.
    public async Task<IReadOnlyCollection<string>> ReadByCallerAsync(IReadOnlyCollection<string> types, CancellationToken cancellationToken)
    {
        var readable = (await AccessAsync(cancellationToken)).Types;
        HashSet<string> read = [.. types.Where(readable.ContainsKey)];
        if (read.Count == types.Count)
        {
            return read;
        }

        var operation = operations.Current!;
        foreach (var locale in (await locales.ListAsync(operation.Site, cancellationToken)).Where(locale => locale != operation.Locale))
        {
            foreach (var type in types.Where(type => !read.Contains(type)).ToList())
            {
                if (await surface.ReadableFieldsAsync(type, locale, cancellationToken) is not null)
                {
                    read.Add(type);
                }
            }
        }

        return read;
    }

    // The locales of the site of the current operation in which its caller may read the type.
    public async Task<IReadOnlyList<string>> ReadableInAsync(string type, CancellationToken cancellationToken)
    {
        List<string> readable = [];
        foreach (var locale in await locales.ListAsync(operations.Current!.Site, cancellationToken))
        {
            if (await surface.ReadableFieldsAsync(type, locale, cancellationToken) is not null)
            {
                readable.Add(locale);
            }
        }

        return readable;
    }

    // Those in which a grant lets the caller update the type too. The access is described in each, which takes no lock, as
    // asking the content service whether it would write does.
    public async Task<IReadOnlyList<string>> UpdatableInAsync(string type, CancellationToken cancellationToken)
    {
        var operation = operations.Current!;
        List<string> updatable = [];
        try
        {
            foreach (var locale in await locales.ListAsync(operation.Site, cancellationToken))
            {
                operations.Current = operation with { Locale = locale };
                if ((await access.ContentAsync(cancellationToken)).Types.TryGetValue(type, out var held) && held.Update)
                {
                    updatable.Add(locale);
                }
            }
        }
        finally
        {
            operations.Current = operation;
        }

        return updatable;
    }

    // Whether the caller may update every entry of the type in every locale of the site.
    public async ValueTask<bool> UpdatesAllAsync(string type, CancellationToken cancellationToken) =>
        (await AccessAsync(cancellationToken)).Types.TryGetValue(type, out var held) && held.Update && !held.Conditional.Contains("update");

    private async ValueTask<bool> ReadsAllAsync(string type, CancellationToken cancellationToken) =>
        (await AccessAsync(cancellationToken)).Types.TryGetValue(type, out var held) && !held.Conditional.Contains("read");

    private async ValueTask<ContentAccess> AccessAsync(CancellationToken cancellationToken)
    {
        if (_access is not { } known || !ReferenceEquals(known.Operation, operations.Current))
        {
            known = (operations.Current!, await access.ContentAsync(cancellationToken));
            _access = known;
        }

        return known.Access;
    }
}
