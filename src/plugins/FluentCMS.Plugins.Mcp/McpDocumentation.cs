using System.IO.Compression;
using System.Text.Json;
using FluentCMS.Agents;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Mcp;

// The documentation of this version of the plugin (spec 11.8): the index and the pages of the tables of contents of the
// documentation site, which eng/docs-llms.cs writes and the project embeds when the folder is there at its build. A build
// without it has no pages, which McpPlugin logs when the host starts.
internal sealed class McpDocumentation
{
    public const string Resource = "FluentCMS.Plugins.Mcp.docs.json.gz";

    private readonly Lazy<List<McpDocumentationPage>> pages;

    public McpDocumentation()
        : this(typeof(McpDocumentation).Assembly.GetManifestResourceStream(Resource))
    {
    }

    // From a gzip of the JSON that eng/docs-llms.cs writes, or no pages for a null stream.
    public McpDocumentation(Stream? source)
    {
        pages = new(() =>
        {
            if (source is null)
            {
                return [];
            }

            using (source)
            using (var json = new GZipStream(source, CompressionMode.Decompress))
            {
                return JsonSerializer.Deserialize<List<McpDocumentationPage>>(json, JsonSerializerOptions.Web) ?? [];
            }
        });
    }

    // In the order of the tables of contents, the index first.
    public IReadOnlyList<McpDocumentationPage> Pages => pages.Value;

    public McpDocumentationPage? Find(string path) => pages.Value.Find(page => page.Path == path);
}

internal sealed record McpDocumentationPage(string Path, string Title, string Description, string Text);

// The pages as resources, fluentcms://docs/{path}, such as fluentcms://docs/docker.md. They are the same for every caller
// that the server answers, and FluentCms:Mcp:Documentation turns them off.
internal sealed class McpDocumentationResources(McpDocumentation documentation, IOptions<McpOptions> options) : IMcpResourceProvider
{
    public const string Prefix = "fluentcms://docs/";

    private const string Markdown = "text/markdown";

    public ValueTask<IReadOnlyList<McpResourceDescriptor>> ListResourcesAsync(McpListRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<McpResourceDescriptor>>(options.Value.Documentation
            ? [.. documentation.Pages.Select(page => new McpResourceDescriptor(Prefix + page.Path, page.Path) { Title = page.Title, Description = page.Description, MimeType = Markdown })]
            : []);

    public ValueTask<IReadOnlyList<McpResourceContent>?> ReadResourceAsync(McpResourceRead request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<McpResourceContent>?>(
            options.Value.Documentation && request.Uri.StartsWith(Prefix, StringComparison.Ordinal) && documentation.Find(request.Uri[Prefix.Length..]) is { } page
                ? [McpResourceContent.FromText(request.Uri, page.Text, Markdown)]
                : null);
}
