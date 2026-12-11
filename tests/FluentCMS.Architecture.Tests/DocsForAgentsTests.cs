using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace FluentCMS.Architecture.Tests;

// llms.txt, llms-full.txt and the pages of the MCP plugin (spec 11.8), as eng/docs-llms.cs writes them: every page of the
// tables of contents of the documentation site, in their order, and no other.
public sealed partial class DocsForAgentsTests : IClassFixture<DocsForAgentsTests.Written>
{
    private readonly Written written;

    public DocsForAgentsTests(Written written) => this.written = written;

    [Fact]
    public void LlmsTxtLinksTheMarkdownOfEveryPageOfTheTablesOfContentsInTheirOrder()
    {
        var index = File.ReadAllText(Path.Combine(written.Folder, "llms.txt"));

        index.ShouldStartWith("# FluentCMS\n\n> ");
        LinkLine().Matches(index).Select(match => match.Groups[1].Value).Where(href => href.EndsWith(".md", StringComparison.Ordinal)).ShouldBe(TablesOfContents());
        LinkLine().Matches(index).Select(match => match.Groups[1].Value).Where(href => !href.EndsWith(".md", StringComparison.Ordinal)).ShouldBe(["https://fluentcms.github.io/FluentCMS/next/rest/delivery.html", "https://fluentcms.github.io/FluentCMS/next/rest/management.html"]);
    }

    [Fact]
    public void LlmsFullTxtHoldsEveryPageOfTheTablesOfContentsInTheirOrder()
    {
        var full = File.ReadAllText(Path.Combine(written.Folder, "llms-full.txt"));

        Source().Matches(full).Select(match => match.Groups[1].Value).ShouldBe(TablesOfContents());
        // The script rewrites the targets of links, so the page is compared without them.
        var page = File.ReadAllText(Path.Combine(ProjectFile.FindRepositoryRoot(), "docs", "backups.md")).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        WithoutTargets(full).ShouldContain(WithoutTargets(page));
    }

    [Fact]
    public void TheMcpPluginGetsTheIndexAndEveryPageOfTheTablesOfContents()
    {
        using var file = File.OpenRead(Path.Combine(written.Folder, "docs.json.gz"));
        using var json = new GZipStream(file, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(json);
        var pages = document.RootElement.EnumerateArray().ToList();

        pages.Select(page => page.GetProperty("path").GetString()).ShouldBe(["llms.txt", .. TablesOfContents()]);
        pages[0].GetProperty("text").GetString().ShouldBe(File.ReadAllText(Path.Combine(written.Folder, "llms.txt")));
        pages.ShouldAllBe(page => page.GetProperty("title").GetString()!.Length > 0 && page.GetProperty("text").GetString()!.Length > 0);
    }

    // The site paths of the Markdown pages that docs/toc.yml and docs/guides/toc.yml name, read here apart from the script:
    // a folder with a table of contents of its own is its pages, and another folder, a generated reference, its index.md.
    private static List<string> TablesOfContents()
    {
        var docs = Path.Combine(ProjectFile.FindRepositoryRoot(), "docs");
        List<string> pages = [];
        foreach (var href in Hrefs(Path.Combine(docs, "toc.yml")))
        {
            if (!href.EndsWith('/'))
            {
                pages.Add(href);
            }
            else if (href == "guides/")
            {
                pages.AddRange(Hrefs(Path.Combine(docs, "guides", "toc.yml")).Select(page => SitePath(Path.GetFullPath(Path.Combine(docs, "guides", page)), docs)));
            }
            else
            {
                pages.Add(href + "index.md");
            }
        }

        return pages;
    }

    private static string WithoutTargets(string markdown) => LinkTarget().Replace(markdown, "]()");

    private static IEnumerable<string> Hrefs(string toc) => Href().Matches(File.ReadAllText(toc)).Select(match => match.Groups[1].Value);

    // A page of docs/ is at its path under docs/, and a README or another file of the repository at its path in it.
    private static string SitePath(string file, string docs)
    {
        var root = ProjectFile.FindRepositoryRoot();
        var underDocs = Path.GetRelativePath(docs, file);
        return (underDocs.StartsWith("..", StringComparison.Ordinal) ? Path.GetRelativePath(root, file) : underDocs).Replace('\\', '/');
    }

    [GeneratedRegex(@"^\s*-?\s*href:\s*(\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex Href();

    [GeneratedRegex(@"^- \[[^\]]+\]\(([^)]+)\)", RegexOptions.Multiline)]
    private static partial Regex LinkLine();

    [GeneratedRegex(@"\]\([^)\s]*(\s+""[^""]*"")?\)")]
    private static partial Regex LinkTarget();

    [GeneratedRegex(@"^---\n\nSource: \[[^\]]+\]\(([^)]+)\)$", RegexOptions.Multiline)]
    private static partial Regex Source();

    // The script run once for the class, in mcp mode, which writes all three files without a built site.
    public sealed class Written : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "fluentcms-docs-llms-" + Guid.NewGuid().ToString("N"));

        public Written()
        {
            var start = new ProcessStartInfo("dotnet", ["run", "eng/docs-llms.cs", "--", "mcp", Folder])
            {
                WorkingDirectory = ProjectFile.FindRepositoryRoot(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("eng/docs-llms.cs did not finish in 5 minutes.");
            }

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"eng/docs-llms.cs failed with {process.ExitCode}: {output.Result}{error.Result}");
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
    }
}
