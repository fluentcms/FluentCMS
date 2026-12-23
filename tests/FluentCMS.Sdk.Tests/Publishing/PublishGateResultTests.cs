using FluentCMS.Publishing;
using Shouldly;
using Xunit;

namespace FluentCMS.Sdk.Tests.Publishing;

public sealed class PublishGateResultTests
{
    [Fact]
    public void AnOpenGateHasNoCodeMessageOrPermission()
    {
        var open = PublishGateResult.Open;

        (open.IsOpen, open.Code, open.Message, open.BypassPermission).ShouldBe((true, null, null, null));
    }

    [Theory]
    [InlineData("acme.bypass", "acme.bypass")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AClosedGateCarriesItsCodeItsMessageAndThePermissionThatBypassesIt(string? permission, string? expected)
    {
        var closed = PublishGateResult.Closed("ACME0001", "Not reviewed.", permission);

        (closed.IsOpen, closed.Code, closed.Message, closed.BypassPermission).ShouldBe((false, "ACME0001", "Not reviewed.", expected));
    }

    [Fact]
    public void AClosedGateNeedsACodeAndAMessage()
    {
        Should.Throw<ArgumentException>(() => PublishGateResult.Closed("", "Not reviewed."));
        Should.Throw<ArgumentException>(() => PublishGateResult.Closed("ACME0001", ""));
    }
}
