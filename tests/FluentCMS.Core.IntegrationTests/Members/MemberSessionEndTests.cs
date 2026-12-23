using System.Net;
using System.Text.Json;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.IntegrationTests.Identity;
using FluentCMS.Core.IntegrationTests.Management;
using FluentCMS.Core.Storage;
using FluentCMS.Events;
using FluentCMS.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Members;

// A change of a member that ends its sessions and that end are one transaction (#4239): when the end cannot be written the
// change is not made either, so that no access token outlives it, and the same call makes both later.
public sealed class MemberSessionEndTests(MemberSessionEndTests.HostFixture fixture) : IClassFixture<MemberSessionEndTests.HostFixture>
{
    private const string Password = MemberFixture.Password;
    private const string Provider = "corp";

    private readonly SessionRowFailure _failure = fixture.Failure;
    private readonly FluentCmsTestHost _host = fixture.Host;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("end-sessions", SessionEndReasons.Revoked)]
    [InlineData("deactivate", SessionEndReasons.Deactivated)]
    [InlineData("delete", SessionEndReasons.Deleted)]
    [InlineData("remove-login", SessionEndReasons.LoginRemoved)]
    [InlineData("remove-own-login", SessionEndReasons.LoginRemoved)]
    [InlineData("reset-password", SessionEndReasons.PasswordChanged)]
    [InlineData("change-password", SessionEndReasons.PasswordChanged)]
    public async Task AChangeWhoseEndOfTheSessionsCannotBeWrittenIsNotMade(string change, string reason)
    {
        var member = await _host.CreateMemberAsync(password: Password, cancellationToken: Token);
        var link = await WithMemberAsync(member.Id, async (members, stored) =>
        {
            (await members.AddLoginAsync(stored, new UserLoginInfo(Provider, Guid.NewGuid().ToString("N"), "Corp"))).Succeeded.ShouldBeTrue();
            return await members.GeneratePasswordResetTokenAsync(stored);
        });

        // A direct login has no authorization, so its access token is ended by its subject alone.
        var direct = await MemberFixture.DirectLoginAsync(_host, member.Email, Password);
        direct.Status.ShouldBe(HttpStatusCode.OK, direct.Body?.ToJsonString());
        using var own = Bearer(direct.Json["access_token"]!.GetValue<string>());
        using var hosted = Bearer((await _host.SignInAsync(member)).AccessToken);
        var before = await StateAsync(member.Id);
        var failed = _failure.Failed;

        _failure.Over = false;
        (await ChangeAsync()).Status.ShouldBe(HttpStatusCode.InternalServerError);

        _failure.Failed.ShouldBe(failed + 1);
        (await StateAsync(member.Id)).ShouldBe(before);
        (await MeAsync(own)).ShouldBe(HttpStatusCode.OK);
        (await MeAsync(hosted)).ShouldBe(HttpStatusCode.OK);

        _failure.Over = true;
        ((int)(await ChangeAsync()).Status).ShouldBeInRange(200, 204);

        (await StateAsync(member.Id)).ShouldNotBe(before);
        (await MeAsync(own)).ShouldBe(HttpStatusCode.Unauthorized);
        (await MeAsync(hosted)).ShouldBe(HttpStatusCode.Unauthorized);
        var ended = (await MemberFixture.ActivityAsync(_host, "member.sessions_ended", member.Id.ToString("D"))).ShouldHaveSingleItem();
        JsonSerializer.Deserialize<Dictionary<string, string?>>(ended.Details!)!["reason"].ShouldBe(reason);

        Task<ApiResponse> ChangeAsync() => change switch
        {
            "end-sessions" => ManageAsync(HttpMethod.Delete, "/sessions"),
            "deactivate" => ManageAsync(HttpMethod.Post, "/deactivate"),
            "delete" => ManageAsync(HttpMethod.Delete, ""),
            "remove-login" => ManageAsync(HttpMethod.Delete, "/logins/" + Provider),
            "remove-own-login" => MemberFixture.SendAsync(own, HttpMethod.Delete, MemberFixture.Api + "me/logins/" + Provider),
            "reset-password" => ResetAsync(),
            "change-password" => MemberFixture.SendAsync(own, HttpMethod.Post, MemberFixture.Api + "me/change-password", $$"""{ "currentPassword": "{{Password}}", "newPassword": "{{MemberFixture.NewPassword}}" }"""),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };

        Task<ApiResponse> ManageAsync(HttpMethod method, string path) =>
            MemberFixture.SendAsync(fixture.Admin, method, $"{MemberFixture.Management}members/{member.Id:D}{path}");

        async Task<ApiResponse> ResetAsync()
        {
            using var visitor = _host.CreateSecureClient();
            return await MemberFixture.SendAsync(visitor, HttpMethod.Post, MemberFixture.Api + "reset-password", JsonSerializer.Serialize(new { email = member.Email, token = link, password = MemberFixture.NewPassword }));
        }
    }

    // What a change that ends the sessions may touch; null once the member is deleted.
    private sealed record MemberState(string? Stamp, string? PasswordHash, DateTimeOffset? DeactivatedAt, int FailedCount, DateTimeOffset? LockoutEnd, int Logins);

    private async Task<MemberState?> StateAsync(Guid id)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        return await context.Set<CmsMember>().AsNoTracking()
            .Where(member => member.Id == id)
            .Select(member => new MemberState(member.SecurityStamp, member.PasswordHash, member.DeactivatedAt, member.AccessFailedCount, member.LockoutEnd, context.Set<CmsMemberLogin>().Count(login => login.UserId == id)))
            .SingleOrDefaultAsync(Token);
    }

    private async Task<T> WithMemberAsync<T>(Guid id, Func<MemberManager, CmsMember, Task<T>> work)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var members = scope.ServiceProvider.GetRequiredService<MemberManager>();
        return await work(members, (await members.FindByIdAsync(id.ToString("D")))!);
    }

    private HttpClient Bearer(string accessToken)
    {
        var client = _host.CreateSecureClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private static async Task<HttpStatusCode> MeAsync(HttpClient client) =>
        (await MemberFixture.SendAsync(client, HttpMethod.Get, MemberFixture.Api + "me")).Status;

    // A host whose rows of ended sessions fail while a test says so. The tests of the class run one after another.
    public sealed class HostFixture : IAsyncLifetime
    {
        public HostFixture()
        {
            Host = MemberFixture.NewHost(new HostedPagesTests.CapturedEmails(), configure: cms => cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(Failure)));
        }

        internal SessionRowFailure Failure { get; } = new() { Over = true };

        public FluentCmsTestHost Host { get; }

        public HttpClient Admin { get; private set; } = null!;

        public async ValueTask InitializeAsync() =>
            Admin = await Host.AsUserAsync(await Host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));

        public async ValueTask DisposeAsync()
        {
            Admin.Dispose();
            await Host.DisposeAsync();
        }
    }
}
