using FluentCMS.Core.Commands;
using Microsoft.AspNetCore.Identity;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Commands;

public sealed class PasswordRulesTests
{
    [Fact]
    public void TheRulesFollowTheConfiguredPolicy()
    {
        var policy = new PasswordOptions
        {
            RequiredLength = 20,
            RequiredUniqueChars = 4,
            RequireDigit = false,
            RequireLowercase = true,
            RequireUppercase = false,
            RequireNonAlphanumeric = true,
        };

        AdminCommandSupport.PasswordRules(policy).ShouldBe("A password needs at least 20 characters, 4 different characters, a lowercase letter and a character that is not a letter or a digit.");
    }

    [Fact]
    public void ALengthAloneIsTheWholeRule()
    {
        var policy = new PasswordOptions { RequiredLength = 8, RequireDigit = false, RequireLowercase = false, RequireUppercase = false, RequireNonAlphanumeric = false };

        AdminCommandSupport.PasswordRules(policy).ShouldBe("A password needs at least 8 characters.");
    }
}
