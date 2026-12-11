// The documentation for agents (spec 11.8), from the tables of contents of the documentation site (docs/toc.yml and
// docs/guides/toc.yml), in their order and by audience:
//
//   site <folder>  after DocFX has built the site into the folder: llms.txt (the index), llms-full.txt (every page of the
//                  tables of contents as Markdown) and the Markdown of every published page beside its .html.
//   mcp <folder>   llms.txt and llms-full.txt, and docs.json.gz: the index and the pages that the MCP plugin embeds when
//                  the folder is there at its build.
//
// Links are relative to the folder of the version, so the files work under any base path. A link of a page to a page of
// another content group of docfx.json, which DocFX moves, is written as the site has it. In mcp mode a link to what is not
// one of the pages, such as a REST page or an image, is to the site of the version. --release names the version of a
// release, whose site is its folder and whose files on GitHub are those of its tag; without it they are next and main.
// Run it from the repository root:
//
//   dotnet run eng/docs-llms.cs -- site artifacts/docs/site [--release 1.0.0]
//   dotnet run eng/docs-llms.cs -- mcp artifacts/docs/mcp [--release 1.0.0]

#:property PublishAot=false

using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

if (args is not [("site" or "mcp") and var mode, var output, .. var options] || options is not ([] or ["--release", _]) || !File.Exists("docfx.json"))
{
    Console.Error.WriteLine("Usage, from the repository root: dotnet run eng/docs-llms.cs -- site|mcp <folder> [--release <version>]");
    return 2;
}

var release = options is [_, var version] ? version : null;
var site = Site.Load();
var docs = new Docs(site, release is null ? "main" : $"v{release}", mode == "mcp" ? $"{Docs.SiteUrl}{release ?? "next"}/" : null);
List<string> problems = [];
var sections = docs.Sections(problems);
if (problems.Count > 0)
{
    problems.ForEach(problem => Console.Error.WriteLine(problem));
    return 1;
}

if (mode == "site" && !File.Exists(Path.Combine(output, "index.html")))
{
    Console.Error.WriteLine($"{output} holds no site: build it with DocFX first.");
    return 1;
}

var listed = sections.SelectMany(section => section.Links).Where(link => link.Page is not null).ToList();
var pages = listed.Select(link => link.Page!).ToList();
docs.Resources.UnionWith(["llms.txt", .. pages.Select(page => page.SitePath)]);
var index = docs.Index(sections);
Directory.CreateDirectory(output);
File.WriteAllText(Path.Combine(output, "llms.txt"), index);
File.WriteAllText(Path.Combine(output, "llms-full.txt"), docs.Full(pages));
Console.WriteLine($"llms.txt: {Size(output, "llms.txt")} B, llms-full.txt: {Size(output, "llms-full.txt")} B, {pages.Count} pages of the tables of contents.");

if (mode == "site")
{
    foreach (var (path, page) in site.Pages)
    {
        var target = Path.Combine(output, page.SitePath);
        if (!File.Exists(Path.ChangeExtension(target, ".html")))
        {
            Console.Error.WriteLine($"{path} is published, but the site has no {Path.ChangeExtension(page.SitePath, ".html")}.");
            return 1;
        }

        File.WriteAllText(target, docs.Markdown(page, page.SitePath));
    }

    Console.WriteLine($"The Markdown of {site.Pages.Count} published pages beside their HTML.");
}
else
{
    var document = new JsonArray(new JsonObject { ["path"] = "llms.txt", ["title"] = "FluentCMS documentation", ["description"] = "The index of the documentation, by audience, with a line for each page.", ["text"] = index });
    foreach (var link in listed)
    {
        document.Add(new JsonObject { ["path"] = link.Page!.SitePath, ["title"] = link.Name, ["description"] = link.Note, ["text"] = docs.Markdown(link.Page, link.Page.SitePath) });
    }

    using (var file = File.Create(Path.Combine(output, "docs.json.gz")))
    using (var zip = new GZipStream(file, CompressionLevel.SmallestSize))
    {
        zip.Write(Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
    }

    Console.WriteLine($"docs.json.gz: {Size(output, "docs.json.gz")} B, the index and the pages for the MCP plugin.");
}

return 0;

static long Size(string folder, string file) => new FileInfo(Path.Combine(folder, file)).Length;

// A Markdown page that DocFX publishes: its path in the repository and in the site, its one-line note and its text.
internal sealed record Page(string RepoPath, string SitePath, string Note, string Body);

internal sealed record Link(string Name, string Href, string Note, Page? Page);

// A section of llms.txt; Reference is the HTML landing page of a generated reference, which has no Markdown.
internal sealed record Section(string Name, string? Reference, List<Link> Links);

// What docfx.json publishes: each file of a content or resource group at its path under the group's src.
internal sealed class Site
{
    private static readonly string[] Skipped = ["bin", "obj", "node_modules", "artifacts"];

    // By the repository path of each Markdown page, and the site path of every published file by its repository path.
    public SortedDictionary<string, Page> Pages { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    // The folders that DocFX writes the .NET API into, whose tables of contents are generated.
    public HashSet<string> Generated { get; } = new(StringComparer.Ordinal);

    public static Site Load()
    {
        var site = new Site();
        var docfx = JsonNode.Parse(File.ReadAllText("docfx.json"))!;
        var build = docfx["build"]!;
        foreach (var metadata in docfx["metadata"]?.AsArray() ?? [])
        {
            site.Generated.Add(metadata!["dest"]!.GetValue<string>().Trim('/') + "/");
        }

        var all = Directory.EnumerateFiles(".", "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(".", path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Any(part => part.StartsWith('.') || Skipped.Contains(part)))
            .ToList();
        foreach (var group in build["content"]!.AsArray().Concat(build["resource"]!.AsArray()))
        {
            var src = group!["src"]!.GetValue<string>().Trim('/') is "." or "" ? "" : group["src"]!.GetValue<string>().Trim('/') + "/";
            var included = Patterns(group["files"]);
            var excluded = Patterns(group["exclude"]);
            foreach (var path in all.Where(path => path.StartsWith(src, StringComparison.Ordinal)))
            {
                var relative = path[src.Length..];
                if (included.Any(pattern => pattern.IsMatch(relative)) && !excluded.Any(pattern => pattern.IsMatch(relative)))
                {
                    site.Files[path] = relative;
                }
            }
        }

        foreach (var (path, sitePath) in site.Files.Where(file => file.Key.EndsWith(".md", StringComparison.Ordinal)))
        {
            site.Pages[path] = Read(path, sitePath);
        }

        return site;
    }

    private static List<Regex> Patterns(JsonNode? node) =>
        node is null ? [] : [.. node.AsArray().Select(pattern => Glob(pattern!.GetValue<string>()))];

    private static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*\*/", "(.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*") + "$");

    private static Page Read(string path, string sitePath)
    {
        var text = File.ReadAllText(path).Replace("\r\n", "\n");
        string? description = null;
        var front = Regex.Match(text, @"\A---\n(.*?)\n---\n", RegexOptions.Singleline);
        if (front.Success)
        {
            description = Regex.Match(front.Groups[1].Value, @"^description:\s*(.+)$", RegexOptions.Multiline) is { Success: true } line ? line.Groups[1].Value.Trim().Trim('"', '\'') : null;
            text = text[front.Length..];
        }

        return new Page(path, sitePath, description ?? FirstSentence(text), text.Trim() + "\n");
    }

    // The first sentence of the first paragraph of prose, without its links and emphasis.
    private static string FirstSentence(string text)
    {
        var fenced = false;
        List<string> paragraph = [];
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            var trimmed = line.Trim();
            if (fenced || trimmed.Length == 0 || Regex.IsMatch(trimmed, @"^(#|\||[-*+] |>|<|!\[|\d+\. |\[!)"))
            {
                if (paragraph.Count > 0)
                {
                    break;
                }

                continue;
            }

            paragraph.Add(trimmed);
        }

        var prose = Regex.Replace(string.Join(' ', paragraph), @"!?\[([^\]]*)\]\([^)]*\)", "$1").Replace("**", "", StringComparison.Ordinal);
        var sentence = Regex.Match(prose, @"^.+?[.!?:](?=\s+[A-Z`(\[""]|$)").Value is { Length: > 0 } found ? found : prose;
        return sentence.EndsWith(':') ? sentence[..^1] + "." : sentence;
    }
}

// gitRef names the files on GitHub that the site does not publish. siteUrl, in mcp mode, is the site of the version, where
// a link to what is not one of the Resources points.
internal sealed partial class Docs(Site site, string gitRef, string? siteUrl)
{
    public const string Repository = "https://github.com/fluentcms/FluentCMS";

    public const string SiteUrl = "https://fluentcms.github.io/FluentCMS/";

    // The site paths of the pages that are served beside the index, in mcp mode as resources.
    public HashSet<string> Resources { get; } = new(StringComparer.Ordinal);

    // The sections of llms.txt: an audience of docs/guides/toc.yml each, then the other entries of docs/toc.yml.
    public List<Section> Sections(List<string> problems)
    {
        List<Section> sections = [];
        foreach (var entry in Toc.Read("docs/toc.yml"))
        {
            if (entry.Href is { } href && href.EndsWith('/'))
            {
                var folder = Normalize("docs/" + href);
                if (!site.Generated.Contains(folder) && File.Exists(folder + "toc.yml"))
                {
                    foreach (var audience in Toc.Read(folder + "toc.yml"))
                    {
                        List<Link> links = [];
                        Collect(audience, folder, null, links, problems);
                        sections.Add(new Section(audience.Name, null, links));
                    }

                    continue;
                }

                // A folder without a table of contents of its own is a generated reference: its landing page is listed,
                // and the reference itself is HTML only.
                var landing = Normalize(folder + "index.md");
                sections.Add(new Section(entry.Name, $"{href}index.html", [PageLink(entry.Name, landing, problems)]));
                continue;
            }

            List<Link> own = [];
            Collect(entry, "docs/", null, own, problems);
            sections.Add(new Section(entry.Name, null, own));
        }

        var listed = sections.SelectMany(section => section.Links).Where(link => link.Page is not null).GroupBy(link => link.Page!.RepoPath).Where(group => group.Count() > 1);
        problems.AddRange(listed.Select(group => $"{group.Key} is in the tables of contents more than once."));
        return sections;
    }

    public string Index(List<Section> sections)
    {
        var overview = site.Pages["docs/index.md"].Body;
        var summary = Regex.Replace(overview.Split("\n\n")[1].Replace('\n', ' '), @"\[([^\]]*)\]\([^)]*\)", "$1");
        var text = new StringBuilder();
        text.Append("# FluentCMS\n\n> ").Append(summary).Append("\n\n");
        text.Append(siteUrl is null
            ? "Each link to a page is to its Markdown, beside its HTML (`.html` in place of `.md`)."
            : "Each link to a page is to its Markdown, beside this index; a link to what is not such a page is to the documentation site of this version.");
        text.Append(" [llms-full.txt](").Append(Href("llms-full.txt", "llms.txt")).Append(") holds every page listed here in one file.\n");
        foreach (var section in sections)
        {
            text.Append("\n## ").Append(section.Name).Append("\n\n");
            if (section.Reference is { } reference)
            {
                text.Append("The reference pages are generated from the code and are HTML only, from [").Append(reference).Append("](").Append(Href(reference, "llms.txt")).Append(").\n\n");
            }

            foreach (var link in section.Links)
            {
                text.Append("- [").Append(link.Name).Append("](").Append(Href(link.Href, "llms.txt")).Append(')');
                if (link.Note.Length > 0)
                {
                    text.Append(": ").Append(link.Note);
                }

                text.Append('\n');
            }
        }

        return text.ToString();
    }

    public string Full(List<Page> pages)
    {
        var text = new StringBuilder();
        text.Append("# FluentCMS documentation\n\nEvery page of the tables of contents of the documentation, in their order, as Markdown. Each starts after a rule with the line `Source:` and its path beside this file. [llms.txt](llms.txt) is the index.\n");
        foreach (var page in pages)
        {
            text.Append("\n---\n\nSource: [").Append(page.SitePath).Append("](").Append(page.SitePath).Append(")\n\n");
            text.Append(Markdown(page, "llms-full.txt"));
        }

        return text.ToString();
    }

    // The page with each relative link written for a reader at the site path given.
    public string Markdown(Page page, string from)
    {
        var fenced = false;
        var lines = page.Body.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (!fenced)
            {
                lines[i] = InlineLink().Replace(lines[i], match => match.Groups[1].Value + Rewrite(page, match.Groups[2].Value, from) + match.Groups[3].Value);
                lines[i] = ReferenceLink().Replace(lines[i], match => match.Groups[1].Value + Rewrite(page, match.Groups[2].Value, from));
            }
        }

        return string.Join('\n', lines);
    }

    private void Collect(Toc.Entry entry, string folder, string? group, List<Link> links, List<string> problems)
    {
        var name = group is null ? entry.Name : $"{group}: {entry.Name}";
        if (entry.Href is { } href)
        {
            links.Add(PageLink(name, Normalize(folder + href), problems));
        }

        foreach (var item in entry.Items)
        {
            Collect(item, folder, entry.Href is null ? name : null, links, problems);
        }

        // The REST pages are HTML that the docs build makes, linked from llms.txt beside the page that introduces them.
        if (entry.Href == "rest-api.md")
        {
            links.Add(new Link("Delivery API reference", "rest/delivery.html", "The routes of the Delivery API, `/api/delivery/v1`, as the OpenAPI document of the reference host with the Blog sample has them.", null));
            links.Add(new Link("Management API reference", "rest/management.html", "The routes of the Management API, `/api/management/v1`, as the OpenAPI document of the reference host with the Blog sample has them.", null));
        }
    }

    private Link PageLink(string name, string path, List<string> problems)
    {
        if (!site.Pages.TryGetValue(path, out var page))
        {
            problems.Add($"The tables of contents name {path}, which docfx.json does not publish.");
            return new Link(name, path, "", null);
        }

        return new Link(name, page.SitePath, page.Note, page);
    }

    private string Rewrite(Page page, string target, string from)
    {
        if (target.Length == 0 || Regex.IsMatch(target, "^[a-zA-Z][a-zA-Z0-9+.-]*:") || target.StartsWith('/') || target.StartsWith('~'))
        {
            return target;
        }

        var split = target.IndexOfAny(['#', '?']);
        var (path, rest) = split < 0 ? (target, "") : (target[..split], target[split..]);
        string sitePath;
        if (path.Length == 0)
        {
            sitePath = page.SitePath;
        }
        else
        {
            var repoPath = Normalize(Path.GetDirectoryName(page.RepoPath)!.Replace('\\', '/') + "/" + Uri.UnescapeDataString(path));
            if (site.Files.TryGetValue(repoPath, out var published))
            {
                sitePath = published;
            }
            else if (File.Exists(repoPath) || Directory.Exists(repoPath))
            {
                return $"{Repository}/{(File.Exists(repoPath) ? "blob" : "tree")}/{gitRef}/{repoPath.TrimEnd('/')}{rest}";
            }
            else
            {
                // A page the docs build makes, such as a REST page, is where the link already points.
                var folder = Path.GetDirectoryName(page.SitePath)!.Replace('\\', '/');
                return siteUrl is null ? target : siteUrl + Normalize((folder.Length > 0 ? folder + "/" : "") + path) + rest;
            }
        }

        if (from == page.SitePath && path.Length == 0)
        {
            return target;
        }

        return Href(sitePath, from) + rest;
    }

    // A file of the site as seen from another: relative, or in mcp mode on the site of the version when it is not a resource.
    private string Href(string sitePath, string from) =>
        siteUrl is not null && !Resources.Contains(sitePath) ? siteUrl + sitePath : Relative(from, sitePath);

    // The path of a file of the site as seen from another file of the site.
    private static string Relative(string from, string to)
    {
        var fromParts = from.Split('/')[..^1];
        var toParts = to.Split('/');
        var common = 0;
        while (common < fromParts.Length && common < toParts.Length - 1 && fromParts[common] == toParts[common])
        {
            common++;
        }

        return string.Concat(Enumerable.Repeat("../", fromParts.Length - common)) + string.Join('/', toParts[common..]);
    }

    private static string Normalize(string path)
    {
        List<string> parts = [];
        foreach (var part in path.Split('/'))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts.Where((part, i) => part.Length > 0 || i == parts.Count - 1));
    }

    [GeneratedRegex(@"(\]\()([^)\s]+)((?:\s+""[^""]*"")?\))")]
    private static partial Regex InlineLink();

    [GeneratedRegex(@"^(\s{0,3}\[[^\]]+\]:\s+)(\S+)")]
    private static partial Regex ReferenceLink();
}

// The subset of YAML that the tables of contents use: a list of entries with a name, an href, a topicHref and items.
internal static class Toc
{
    internal sealed class Entry
    {
        public string Name { get; set; } = "";

        public string? Href { get; set; }

        public List<Entry> Items { get; } = [];
    }

    public static List<Entry> Read(string path)
    {
        List<Entry> root = [];
        List<(int Indent, List<Entry> Items)> levels = [(-1, root)];
        Entry? current = null;
        var currentIndent = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var indent = raw.Length - raw.TrimStart().Length;
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                while (levels[^1].Indent >= indent)
                {
                    levels.RemoveAt(levels.Count - 1);
                }

                current = new Entry();
                levels[^1].Items.Add(current);
                currentIndent = indent;
                line = line[2..];
            }

            var colon = line.IndexOf(':');
            if (current is null || colon < 0)
            {
                throw new InvalidDataException($"{path}: cannot read '{raw}'.");
            }

            var value = line[(colon + 1)..].Trim();
            switch (line[..colon].Trim())
            {
                case "name":
                    current.Name = value;
                    break;
                case "href":
                    current.Href = value;
                    break;
                case "items":
                    levels.Add((currentIndent, current.Items));
                    break;
            }
        }

        return root;
    }
}
