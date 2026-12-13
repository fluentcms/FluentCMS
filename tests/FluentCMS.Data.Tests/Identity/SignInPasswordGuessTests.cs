using System.Data.Common;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
    private IdentityFixture _fixture;

    public SignInPasswordGuessTests() => _fixture = NewFixture();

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

    // A host that turns lockout off for new admin users: Identity counts their wrong passwords but locks none of them out,
    // so each is answered as a wrong password and no lockout end is written (#4034).
    [Fact]
    public async Task WrongPasswordsOfAUserWhoseLockoutIsOffAnswerFailedAndSetNoLockout()
    {
        UseFixture(cms => cms.Users.Lockout.AllowedForNewUsers = false);
        var (id, _) = await CreateAsync(member: false);
        var limit = Limit(member: false);

        for (var guess = 0; guess < limit * 2; guess++)
        {
            var answer = await SignInAsync(member: false, id, $"wrong-{guess}");
            answer.Succeeded.ShouldBeFalse();
            answer.IsLockedOut.ShouldBeFalse();
            Stored(member: false, id).End.ShouldBeNull();
        }

        Verified(member: false).Count.ShouldBe(limit * 2);
        (await SignInAsync(member: false, id, Password)).Succeeded.ShouldBeTrue();
        Stored(member: false, id).ShouldBe((0, null));
    }

    // Other requests change the row for real before each update of the count, as a wrong password and a right one that
    // starts the count again would between the two of each try: the first update finds the count at the last place, the
    // second finds it started again. Every update runs and misses. The account is not locked out, so the answer is no
    // lockout: the password is refused unchecked, and the next sign-in gets in (#4035).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACountWhoseRowKeepsChangingIsNotAnsweredAsALockout(bool member)
    {
        var changes = new ChangingRow();
        UseFixture(cms => cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(changes)));
        var (id, _) = await CreateAsync(member);
        var limit = Limit(member);

        changes.BeforeUpdate = update => SetRow(member, id, update % 2 == 0 ? limit - 1 : 0, null);
        var answer = await SignInAsync(member, id, Password);
        changes.BeforeUpdate = null;

        answer.Succeeded.ShouldBeFalse();
        answer.IsLockedOut.ShouldBeFalse();
        (changes.Updates, changes.Missed).ShouldBe((6, 6));
        Verified(member).ShouldBeEmpty();
        Stored(member, id).ShouldBe((0, null));
        (await SignInAsync(member, id, Password)).Succeeded.ShouldBeTrue();
    }

    // The first try misses as above; before the second, another request takes the last place and locks the account out.
    // Both updates of that try miss, the row read again is locked out, and the password is refused unchecked as a lockout.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowFoundLockedOutOnALaterTryIsAnsweredAsALockout(bool member)
    {
        var changes = new ChangingRow();
        UseFixture(cms => cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(changes)));
        var (id, _) = await CreateAsync(member);
        var limit = Limit(member);
        var later = Start.AddHours(1);

        changes.BeforeUpdate = update =>
        {
            switch (update)
            {
                case 0:
                    SetRow(member, id, limit - 1, null);
                    break;
                case 1:
                    SetRow(member, id, 0, null);
                    break;
                case 2:
                    SetRow(member, id, 0, later);
                    break;
            }
        };
        var answer = await SignInAsync(member, id, Password);
        changes.BeforeUpdate = null;

        answer.IsLockedOut.ShouldBeTrue();
        (changes.Updates, changes.Missed).ShouldBe((4, 4));
        Verified(member).ShouldBeEmpty();
        Stored(member, id).ShouldBe((0, later));
    }

    // A failure counted once it is checked, as a wrong recovery code is, of a user whose lockout is off: the count starts
    // again at the limit and no lockout end is written, as for a password at sign-in (#4034).
    [Fact]
    public async Task FailuresCountedAfterTheCheckSetNoLockoutForAUserWhoseLockoutIsOff()
    {
        UseFixture(cms => cms.Users.Lockout.AllowedForNewUsers = false);
        var (id, _) = await CreateAsync(member: false);
        var limit = Limit(member: false);

        for (var failure = 1; failure <= limit; failure++)
        {
            Succeeded(await _fixture.UsersAsync(async users => await users.AccessFailedAsync((await users.FindByIdAsync(id.ToString("D")))!)));
            Stored(member: false, id).ShouldBe((failure % limit, null));
        }
    }

    private static int Limit(bool member) => Lockout(member).MaxFailedAccessAttempts;

    private static LockoutOptions Lockout(bool member) => member ? new MemberOptions().Lockout : new AdminUserOptions().Lockout;

    private IdentityFixture NewFixture(Action<FluentCmsBuilder>? more = null) => new(cms =>
    {
        cms.Services.AddSingleton<IPasswordHasher<CmsUser>>(_userHasher);
        cms.Services.AddSingleton<IPasswordHasher<CmsMember>>(_memberHasher);
        more?.Invoke(cms);
    });

    private void UseFixture(Action<FluentCmsBuilder> more)
    {
        _fixture.Dispose();
        _fixture = NewFixture(more);
    }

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

    // Another request's change of the count and the lockout end, with a new concurrency stamp.
    private void SetRow(bool member, Guid id, int count, DateTimeOffset? end) => _fixture.Read(context => member
        ? context.Set<CmsMember>().Where(row => row.Id == id).ExecuteUpdate(setters => setters
            .SetProperty(row => row.AccessFailedCount, count)
            .SetProperty(row => row.LockoutEnd, end)
            .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString()))
        : context.Set<CmsUser>().Where(row => row.Id == id).ExecuteUpdate(setters => setters
            .SetProperty(row => row.AccessFailedCount, count)
            .SetProperty(row => row.LockoutEnd, end)
            .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString())));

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

    // While BeforeUpdate is set, it runs before each update of the lockout's count, with the number of that update from
    // zero, and the updates that change no row are counted. Its own update is synchronous, so it is not one of them.
    private sealed class ChangingRow : DbCommandInterceptor
    {
        private int _updates;
        private int _missed;

        public Action<int>? BeforeUpdate { get; set; }

        public int Updates => _updates;

        public int Missed => _missed;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeUpdate is { } change && IsCount(command))
            {
                change(Interlocked.Increment(ref _updates) - 1);
            }

            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (BeforeUpdate is not null && IsCount(command) && result == 0)
            {
                Interlocked.Increment(ref _missed);
            }

            return ValueTask.FromResult(result);
        }

        private static bool IsCount(DbCommand command) =>
            command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            && command.CommandText.Contains("access_failed_count", StringComparison.OrdinalIgnoreCase);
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
