using Bunit;
using FluentCMS.Admin.Shell;
using FluentCMS.Components;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests.Shell;

public sealed class StateCardTests : BunitContext
{
    public StateCardTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    [Fact]
    public void AStateIsNamedByItsHeadingAndAStatusByItsLabelOrItsText()
    {
        var state = Render<StateCard>(parameters => parameters.Add(card => card.Heading, "No access").Add(card => card.Icon, FlIcons.Lock));
        var labelled = state.Find(".fl-card").GetAttribute("aria-labelledby");
        labelled.ShouldBe("state-title");
        state.Find($"#{labelled}").TextContent.ShouldBe("No access");

        var named = Render<StateCard>(parameters => parameters.Add(card => card.Heading, "Signing in…").Add(card => card.Icon, FlIcons.LoaderCircle)
            .Add(card => card.Announce, true).Add(card => card.Label, "Sign-in"));
        named.Find(".fl-card").GetAttribute("aria-label").ShouldBe("Sign-in");
        named.Find(".fl-card").HasAttribute("aria-labelledby").ShouldBeFalse();

        var status = Render<StateCard>(parameters => parameters.Add(card => card.Heading, "Signing in…").Add(card => card.Icon, FlIcons.LoaderCircle)
            .Add(card => card.Announce, true));
        status.Find(".fl-card").HasAttribute("aria-labelledby").ShouldBeFalse();
        status.Find(".fl-card").GetAttribute("aria-label").ShouldBe("Signing in…");
    }
}
