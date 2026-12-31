using System.Diagnostics.CodeAnalysis;
using HotChocolate.Caching.Memory;
using HotChocolate.Language;

namespace FluentCMS.Plugins.GraphQL;

// The documents that one build of the GraphQL schema has validated.
internal sealed class BuildDocumentCache(int capacity) : IDocumentCache
{
    private readonly Cache<CachedDocument> _cache = new(capacity);

    public int Capacity => _cache.Capacity;

    public int Count => _cache.Count;

    public bool TryGetDocument(string documentId, [NotNullWhen(true)] out CachedDocument? document) => _cache.TryGet(documentId, out document);

    public void TryAddDocument(string documentId, CachedDocument document) => _cache.GetOrCreate(documentId, static (_, added) => added, document);
}
