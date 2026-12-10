using System.Globalization;
using Bunit;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Administration.Roles;

// The list of the roles the caller manages (spec 4.15; admin/design/roles-list.html).
public sealed class RolesPageTests : RolesTestContext
{
    [Fact]
    public void ACallerWhoManagesRolesForTheInstanceSeesEveryRoleWithItsSiteAndMarks()
    {
        RoleOf(Reviewers)["requireTwoFactor"] = true;

        var app = Open("roles");

        app.WaitForAssertion(() => Names(app).ShouldBe(["Super Admin", "Public", "Desk", "Reviewers", "Shop editors"]));
        var publicRow = app.FindAll("main tbody tr")[1];
        publicRow.TextContent.ShouldContain("Built in");
        publicRow.TextContent.ShouldContain("Public");
        publicRow.TextContent.ShouldContain("Every site");
        app.FindAll("main tbody tr")[3].TextContent.ShouldContain("Required");
        app.FindAll("main tbody tr")[4].TextContent.ShouldContain("Shop");
        app.Find("main th a").GetAttribute("href").ShouldBe($"roles/{SuperAdmin:D}");
    }

    [Fact]
    public void ACallerWhoManagesTheRolesOfASiteSeesThatSitesRolesOnly()
    {
        var app = Open("roles", inSite: ["roles.manage"], forInstance: []);

        app.WaitForAssertion(() => Names(app).ShouldBe(["Desk", "Reviewers"]));
    }

    [Fact]
    public void TheSearchFindsRolesByName()
    {
        var app = Open("roles?q=desk");

        app.WaitForAssertion(() => Names(app).ShouldBe(["Desk"]));
    }

    // Under Turkish formats "I" and "i" are not the same letter, so a search by the culture would miss "Reviewers".
    [Fact]
    public void TheSearchIgnoresCaseTheSameInEveryCulture()
    {
        var formats = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            var app = Open("roles?q=REVIEW");

            app.WaitForAssertion(() => Names(app).ShouldBe(["Reviewers"]));
        }
        finally
        {
            CultureInfo.CurrentCulture = formats;
        }
    }

    private static string[] Names(IRenderedComponent<AdminApp> app) =>
        [.. app.FindAll("main tbody tr > th a").Select(link => link.TextContent.Trim())];
}
