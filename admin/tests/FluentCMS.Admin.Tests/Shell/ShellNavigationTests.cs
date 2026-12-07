using FluentCMS.Admin.Plugins;
using FluentCMS.Admin.Shell;
using FluentCMS.Components;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Shell;

// The icon a half names for a menu item or an action is a member of FlIcons, in PascalCase or in kebab case, in every section.
public sealed class ShellNavigationTests
{
    [Theory]
    [InlineData("MessageSquare")]
    [InlineData("message-square")]
    [InlineData("MESSAGE-SQUARE")]
    public void AnIconIsNamedByAMemberOfTheLibraryInEitherCase(string name) =>
        ShellNavigation.Named(name).ShouldBe(FlIcons.MessageSquare);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("comment")]
    [InlineData("Content")]
    public void ANameTheLibraryDoesNotHaveNamesNoIcon(string? name) => ShellNavigation.Named(name).ShouldBeNull();

    [Theory]
    [InlineData("Content")]
    [InlineData("Media")]
    [InlineData("Administration")]
    [InlineData("Settings")]
    public void AnItemOfEverySectionShowsTheIconItNamesAndOtherwiseTheSections(string name)
    {
        var (kind, section) = (Enum.Parse<ShellSectionKind>(name), Enum.Parse<AdminMenuSection>(name));
        ShellNavigation.IconOf(kind, Link(section, "trash-2")).ShouldBe(FlIcons.Trash2);
        ShellNavigation.IconOf(kind, Link(section, "comment")).ShouldBe(ShellNavigation.SectionIcon(kind));
        ShellNavigation.IconOf(kind, Link(section, null)).ShouldBe(ShellNavigation.SectionIcon(kind));
    }

    [Fact]
    public void TheSectionsKeepTheirOwnIcons()
    {
        ShellNavigation.SectionIcon(ShellSectionKind.Collections).ShouldBe(FlIcons.FileText);
        ShellNavigation.SectionIcon(ShellSectionKind.Singletons).ShouldBe(FlIcons.File);
        ShellNavigation.SectionIcon(ShellSectionKind.Content).ShouldBe(FlIcons.FileText);
        ShellNavigation.SectionIcon(ShellSectionKind.Media).ShouldBe(FlIcons.Image);
        ShellNavigation.SectionIcon(ShellSectionKind.Administration).ShouldBe(FlIcons.Shield);
        ShellNavigation.SectionIcon(ShellSectionKind.Settings).ShouldBe(FlIcons.Settings);
    }

    private static ShellLink Link(AdminMenuSection section, string? icon) =>
        new("notes", Entry: new AdminMenuEntry("notes", "Notes.Menu", section, Plugin: "notes", Item: new AdminManifestMenuItem
        {
            Type = "Notes.NotesPage",
            Label = "Notes.Menu",
            Route = "/notes",
            Icon = icon,
        }));
}
