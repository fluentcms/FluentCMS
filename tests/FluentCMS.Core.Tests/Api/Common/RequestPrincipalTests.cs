using System.Security.Claims;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Api.Common;

public sealed class RequestPrincipalTests
{
    private static readonly Guid Id = new("0192f2a4-7b1c-7d2e-9f10-2a3b4c5d6e7f");

    [Fact]
    public void AnUnauthenticatedRequestIsAnonymous()
    {
        RequestPrincipal.From(new ClaimsPrincipal(new ClaimsIdentity())).ShouldBeSameAs(Principal.Anonymous);
    }

    [Fact]
    public void TheClaimsBecomeThePrincipal()
    {
        var principal = RequestPrincipal.From(User(
            new(CmsClaimTypes.Kind, nameof(PrincipalKind.ApiKey)),
            new(CmsClaimTypes.Name, "Website"),
            new(CmsClaimTypes.Scope, "delivery"),
            new(CmsClaimTypes.Scope, "preview"),
            new(CmsClaimTypes.Sites, "a b"),
            new(CmsClaimTypes.Session, "0192f2a4-7b1c-7d2e-9f10-2a3b4c5d6e70"),
            new(CmsClaimTypes.Token, "0192f2a4-7b1c-7d2e-9f10-2a3b4c5d6e71"),
            new("region", "eu")));

        principal.Kind.ShouldBe(PrincipalKind.ApiKey);
        principal.Id.ShouldBe(Id);
        principal.Name.ShouldBe("Website");
        principal.Claim(CmsClaimTypes.Scope).ShouldBe("delivery preview");
        principal.Claim("region").ShouldBe("eu");
        principal.Claims.Keys.ShouldBe([CmsClaimTypes.Scope, CmsClaimTypes.Sites, "region"], ignoreOrder: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("System")]
    [InlineData("Anonymous")]
    [InlineData("3")]
    [InlineData("AdminUser, Member")]
    [InlineData("apikey")]
    public void AKindThatIsNotAnAuthenticatedPrincipalIsRefused(string? kind)
    {
        Claim[] claims = kind is null ? [] : [new(CmsClaimTypes.Kind, kind)];

        Should.Throw<RequestAuthenticationException>(() => RequestPrincipal.From(User(claims)));
    }

    private static ClaimsPrincipal User(params Claim[] claims) =>
        new(new ClaimsIdentity([new Claim(CmsClaimTypes.Subject, Id.ToString()), .. claims], "Test"));
}
