using FluentCMS.Components;

namespace FluentCMS.Admin.RichText;

// The drawings of the toolbar that the library's set lacks, from Lucide (THIRD-PARTY-NOTICES.md), on its 24 by 24 grid.
internal static class RichTextIcons
{
    public static FlIconDefinition Underline { get; } = new("""<path d="M6 4v6a6 6 0 0 0 12 0V4" /><line x1="4" x2="20" y1="20" y2="20" />""");

    public static FlIconDefinition Strikethrough { get; } =
        new("""<path d="M16 4H9a3 3 0 0 0-2.83 4" /><path d="M14 12a4 4 0 0 1 0 8H6" /><line x1="4" x2="20" y1="12" y2="12" />""");

    public static FlIconDefinition ListOrdered { get; } =
        new("""<path d="M11 5h10" /><path d="M11 12h10" /><path d="M11 19h10" /><path d="M4 4h1v5" /><path d="M4 9h2" /><path d="M6.5 20H3.4c0-1 2.6-1.925 2.6-3.5a1.5 1.5 0 0 0-2.6-1.02" />""");
}
