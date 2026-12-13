using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Members;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// The password check of a sign-in, of an admin user and of a member alike: each takes a place in the lockout's count before
// it is checked, so wrong passwords sent at once check no more than the limit, and a right one gives its place back
// (decision record 0012, #4015).
public sealed class SignInPasswordGuessTests : IDisposable
{
    private readonly RecordingHasher<CmsUser> _userHasher = new();
    private readonly RecordingHasher<CmsMember> _memberHasher = new();
    private readonly IdentityFixture _fixture;

    public SignInPasswordGuessTests() =>
        _fixture = new IdentityFixture(cms =>
        {
            cms.Services.AddSingleton<IPasswordHasher<CmsUser>>(_userHasher);
            cms.Services.AddSingleton<IPasswordHasher<CmsMember>>(_memberHasher);
        });

    public void Dispose() => _fixture.Dispose();

    // Every request of the burst read the account before any of them counted. The place that reaches the limit locks the
    // account out, and the requests after it are refused with their guess unchecked: as many are checked as the limit. A
    // place before the last answers a wrong password, or a lockout when the last was taken before its own was read back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongPasswordsSentAtOnceCheckNoMoreThanTheLimit(bool member)
    {
        var (id, hash) = await CreateAsync(member);
        var limit = Limit(member);
        var gate = new Gate(limit + 3);

        var answers = await Task.WhenAll(Enumerable.Range(0, gate.Count).Select(index => SignInAsync(member, id, $"wrong-{index}", gate.PassAsync)))
            .WaitAsync(TimeSpan.FromMinutes(1), Token);

        answers.ShouldAllBe(answer => !answer.Succeeded);
        answers.Count(answer => answer.IsLockedOut).ShouldBeGreaterThanOrEqualTo(4);
        Verified(member).Count(verified => verified.Hash == hash).ShouldBe(limit);
        var (count, end) = Stored(member, id);
        (count, end).ShouldBe((0, Start + Lockout(member).DefaultLockoutTimeSpan));

        (await SignInAsync(member, id, Password)).IsLockedOut.ShouldBeTrue();
        Verified(member).Count.ShouldBe(limit);
    }

    // The right password takes the last place, which locks the account out while it is checked, and gives it back: the count
    // starts again and the lockout it set is lifted. Before, it stayed counted. The clock is off whole microseconds, which
    // PostgreSQL does not keep of the end.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARightPasswordThatTookTheLastPlaceLocksNobodyOut(bool member)
    {
        var (id, _) = await CreateAsync(member);
        await GuessWrongAsync(member, id, Limit(member) - 1);
        _fixture.Clock.Advance(TimeSpan.FromTicks(3));
        var during = (Count: -1, End: (DateTimeOffset?)null);
        Hasher(member).BeforeCheck = provided =>
        {
            if (provided == Password)
            {
                during = Stored(member, id);
            }
        };

        (await SignInAsync(member, id, Password)).Succeeded.ShouldBeTrue();

        during.Count.ShouldBe(0);
        during.End.ShouldNotBeNull().ShouldBe(_fixture.Clock.GetUtcNow() + Lockout(member).DefaultLockoutTimeSpan, TimeSpan.FromMicroseconds(1));
        Stored(member, id).ShouldBe((0, null));
        (await SignInAsync(member, id, Password)).Succeeded.ShouldBeTrue();
    }

    // Another request locks the account out while the right password that took the last place is checked. The right one
    // signs in, gives its place back and lifts its own lockout only: the other one stays for the next sign-in.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARightPasswordKeepsALockoutAnotherRequestSetWhileItWasChecked(bool member)
    {
        var (id, _) = await CreateAsync(member);
        await GuessWrongAsync(member, id, Limit(member) - 1);
        var later = Start.AddDays(1);
        var set = 0;
        Hasher(member).BeforeCheck = provided =>
        {
            if (provided == Password && Interlocked.Exchange(ref set, 1) == 0)
            {
                SetLockout(member, id, later);
            }
        };

        (await SignInAsync(member, id, Password)).Succeeded.ShouldBeTrue();

        set.ShouldBe(1);
        Stored(member, id).ShouldBe((0, later));
        (await SignInAsync(member, id, Password)).IsLockedOut.ShouldBeTrue();
    }

    // A right password whose place was not the last also keeps a lockout that the places after it set meanwhile.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARightPasswordKeepsALockoutThePlacesAfterItSet(bool member)
    {
        var (id, _) = await CreateAsync(member);
        var limit = Limit(member);
        var others = 0;
        Hasher(member).BeforeCheck = provided =>
        {
            if (provided == Password && Interlocked.Exchange(ref others, 1) == 0)
            {
                GuessWrongAsync(member, id, limit).GetAwaiter().GetResult();
            }
        };

        (await SignInAsync(member, id, Password)).Succeeded.ShouldBeTrue();

        Stored(member, id).ShouldBe((0, Start + Lockout(member).DefaultLockoutTimeSpan));
        (await SignInAsync(member, id, Password)).IsLockedOut.ShouldBeTrue();
    }

    private static int Limit(bool member) => Lockout(member).MaxFailedAccessAttempts;

    private static LockoutOptions Lockout(bool member) => member ? new MemberOptions().Lockout : new AdminUserOptions().Lockout;

    private RecordingHasher Hasher(bool member) => member ? _memberHasher : _userHasher;

    private System.Collections.Concurrent.ConcurrentQueue<(string Hash, string Provided)> Verified(bool member) => Hasher(member).Verified;

    private async Task GuessWrongAsync(bool member, Guid id, int times)
    {
        for (var guess = 0; guess < times; guess++)
        {
            (await SignInAsync(member, id, $"wrong-{guess}")).Succeeded.ShouldBeFalse();
        }
    }

    // A sign-in on its own scope, as a request makes it; gate runs once the account is read.
    private Task<SignInResult> SignInAsync(bool member, Guid id, string password, Func<Task>? gate = null) => _fixture.WithAsync(async services =>
    {
        if (member)
        {
            var members = services.GetRequiredService<MemberSignInManager>();
            var mia = (await members.UserManager.FindByIdAsync(id.ToString("D")))!;
            await (gate?.Invoke() ?? Task.CompletedTask);
            return await members.CheckPasswordSignInAsync(mia, password, lockoutOnFailure: true);
        }

        var users = services.GetRequiredService<SignInManager<CmsUser>>();
        var ann = (await users.UserManager.FindByIdAsync(id.ToString("D")))!;
        await (gate?.Invoke() ?? Task.CompletedTask);
        return await users.CheckPasswordSignInAsync(ann, password, lockoutOnFailure: true);
    });

    private (int Count, DateTimeOffset? End) Stored(bool member, Guid id)
    {
        var stored = _fixture.Read(context => member
            ? context.Set<CmsMember>().Where(row => row.Id == id).Select(row => new StoredLockout(row.AccessFailedCount, row.LockoutEnd)).Single()
            : context.Set<CmsUser>().Where(row => row.Id == id).Select(row => new StoredLockout(row.AccessFailedCount, row.LockoutEnd)).Single());
        return (stored.Count, stored.End);
    }

    private void SetLockout(bool member, Guid id, DateTimeOffset end) => _fixture.Read(context => member
        ? context.Set<CmsMember>().Where(row => row.Id == id).ExecuteUpdate(setters => setters
            .SetProperty(row => row.LockoutEnd, end)
            .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()))
        : context.Set<CmsUser>().Where(row => row.Id == id).ExecuteUpdate(setters => setters
            .SetProperty(row => row.LockoutEnd, end)
            .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString())));

    private async Task<(Guid Id, string Hash)> CreateAsync(bool member)
    {
        Guid id;
        if (member)
        {
            var mia = new CmsMember { Email = "mia@example.com", EmailConfirmed = true };
            await _fixture.WithAsync(async services =>
            {
                Succeeded(await services.GetRequiredService<MemberManager>().CreateAsync(mia, Password));
                return true;
            });
            id = mia.Id;
        }
        else
        {
            id = (await _fixture.CreateUserAsync("ann")).Id;
        }

        var hash = _fixture.Read(context => member
            ? context.Set<CmsMember>().Where(row => row.Id == id).Select(row => row.PasswordHash).Single()
            : context.Set<CmsUser>().Where(row => row.Id == id).Select(row => row.PasswordHash).Single())!;
        _userHasher.Clear();
        _memberHasher.Clear();
        return (id, hash);
    }

    private sealed record StoredLockout(int Count, DateTimeOffset? End);

    private abstract class RecordingHasher
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Hash, string Provided)> Verified { get; } = new();

        public Action<string>? BeforeCheck { get; set; }

        public void Clear() => Verified.Clear();
    }

    // Identity's hasher, which records each check of a password: the hash it was checked against, and the guess.
    private sealed class RecordingHasher<TUser> : RecordingHasher, IPasswordHasher<TUser>
        where TUser : class
    {
        private readonly PasswordHasher<TUser> _inner = new();

        public string HashPassword(TUser user, string password) => _inner.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(TUser user, string hashedPassword, string providedPassword)
        {
            BeforeCheck?.Invoke(providedPassword);
            Verified.Enqueue((hashedPassword, providedPassword));
            return _inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    // Lets the requests go on only once each has read the account, so that all of them read it as it was before any counted.
    private sealed class Gate(int count)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public int Count => count;

        public Task PassAsync()
        {
            if (Interlocked.Increment(ref _arrived) == count)
            {
                _open.TrySetResult();
            }

            return _open.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        }
    }
}
