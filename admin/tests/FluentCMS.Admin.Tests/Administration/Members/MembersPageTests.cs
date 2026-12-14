using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Administration.Members;

// The list of the members (admin/design/members-list.html) and its filter by group.
public sealed class MembersPageTests : MembersTestContext
{
    // "Any group" drops the group from the address, so the list reads every member again.
    [Fact]
    public async Task AnyGroupDropsTheGroupFilter()
    {
        var app = Load($"members?group={Readers:D}");
        app.WaitForAssertion(() => GroupValue(app).ShouldBe("readers"));
        app.WaitForAssertion(() => Management.Requests.ShouldContain(request => request.Path == "members"));

        var menu = OnRenderer(() => app.FindComponents<FlMenu>().Single(found => found.Find("[popover]").Id == "members-group-menu").FindComponent<FlMenuGroup>());
        await menu.InvokeAsync(() => menu.Instance.ValueChanged.InvokeAsync(""));

        app.WaitForAssertion(() => Navigation.Uri.ShouldNotContain("group="));
        app.WaitForAssertion(() => GroupValue(app).ShouldBe("Any group"));
    }

    private static string GroupValue(IRenderedComponent<AdminApp> app) =>
        app.Find("button[popovertarget='members-group-menu'] .fl-toolbar__value").TextContent;
}
