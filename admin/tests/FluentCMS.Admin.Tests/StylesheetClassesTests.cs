using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

// A rule of the admin's stylesheet that no code renders is dead weight that hides the rules still in use (#3992): each class
// of the admin's own in fluentcms-admin.css is named whole in the admin's code or the templates, or starts with the prefix
// of a family the code builds by interpolation.
public sealed partial class StylesheetClassesTests
{
    private static readonly string Root = ResourceKeysTests.FindRoot();

    // The families of classes the code builds, each with its value as the hole: the span of a field, the crop of the focal
    // point's previews and the width of the preview's frame.
    private static readonly string[] Built = ["admin-span-", "admin-focal__crop--", "admin-preview__frame--"];

    [Fact]
    public void EveryClassOfTheAdminStylesheetHasAMatchInTheCode()
    {
        var stylesheet = File.ReadAllText(Path.Combine(Root, "admin", "src", "FluentCMS.Admin", "wwwroot", "fluentcms-admin.css"));
        var code = string.Join('\n', Sources().Select(file => SourceText.WithoutComments(File.ReadAllText(file), script: Path.GetExtension(file) == ".js")));

        var classes = Classes(stylesheet);
        var unmatched = classes.Where(name => !IsUsed(name, code)).ToList();

        classes.Count.ShouldBeGreaterThan(30);
        unmatched.ShouldBeEmpty();
        Built.Where(prefix => !code.Contains(prefix + "{", StringComparison.Ordinal)).ShouldBeEmpty("a built family no code builds any more");
    }

    [Fact]
    public void TheClassCheckTellsAUsedClassFromAnUnusedOne()
    {
        const string code = """<div class="admin-checks admin-header__title">; Class = $"admin-span-{span}"; """;

        Classes("/* .admin-gone in a comment */ .admin-checks > .admin-header__title, .admin-span-4:hover, .admin-gone2 { }")
            .ShouldBe(["admin-checks", "admin-gone2", "admin-header__title", "admin-span-4"]);
        IsUsed("admin-checks", code).ShouldBeTrue();
        IsUsed("admin-header__title", code).ShouldBeTrue();
        IsUsed("admin-span-4", code).ShouldBeTrue();
        IsUsed("admin-header", code).ShouldBeFalse();
        IsUsed("admin-gone2", code).ShouldBeFalse();
    }

    // An id, a reference to one, or a name in a comment is no use of a class.
    [Fact]
    public void TheClassCheckTakesNoIdOrCommentForAUse()
    {
        const string razor = """
            <div id="admin-pane" aria-controls="admin-list"><label for="admin-field"></label></div> @* <p class="admin-razor"> *@
            <!-- <p class="admin-html"> --> // admin-line
            <div class="admin-used"></div>
            """;
        const string script = "document.querySelector('#admin-script'); el.classList.add('admin-added'); // admin-line2";
        var code = SourceText.WithoutComments(razor) + "\n" + SourceText.WithoutComments(script, script: true);

        string[] unused = ["admin-pane", "admin-list", "admin-field", "admin-razor", "admin-html", "admin-line", "admin-script", "admin-line2"];
        unused.Where(name => IsUsed(name, code)).ShouldBeEmpty();
        IsUsed("admin-used", code).ShouldBeTrue();
        IsUsed("admin-added", code).ShouldBeTrue();
    }

    private static List<string> Classes(string stylesheet) =>
        [.. Selector().Matches(Comment().Replace(stylesheet, "")).Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];

    // A whole name that is not an id, a selector of one, or the reference of an attribute to one.
    private static bool IsUsed(string name, string code) =>
        Regex.IsMatch(code, $@"(?<![A-Za-z0-9_#-])(?<!\b(?:id|for|href|aria-[a-z]+)\s*=\s*[""']){Regex.Escape(name)}(?![A-Za-z0-9_-])")
        || Built.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal) && code.Contains(prefix + "{", StringComparison.Ordinal));

    private static IEnumerable<string> Sources() =>
        new[] { Path.Combine(Root, "admin", "src"), Path.Combine(Root, "templates") }
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Where(file => Path.GetExtension(file) is ".cs" or ".razor" or ".js" or ".html")
            .Where(file => !file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment => segment is "bin" or "obj" or "node_modules"));

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"\.(admin-[A-Za-z0-9_-]+)")]
    private static partial Regex Selector();
}
