using FluentCMS.Content;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// Wrong current passwords of a member sent at once on /me/change-password: each takes a place in the lockout's count before
// it is checked, so no more are checked than its limit, whatever the answer of a right one (#3597). The login page and the
// direct login grant count the same way (SignInPasswordGuessTests).
public sealed class MemberPasswordGuessTests : IDisposable
{
    private const string NewPassword = "Another-horse-2";

    private static readonly int Limit = new MemberOptions().Lockout.MaxFailedAccessAttempts;

    private readonly MemberHasher _hasher = new();
    private readonly LosingSaves _losing = new();
    private readonly BeforeTransaction _before = new();
    private readonly IdentityFixture _fixture;

    public MemberPasswordGuessTests() =>
        _fixture = new IdentityFixture(cms =>
        {
            cms.Services.AddSingleton<IPasswordHasher<CmsMember>>(_hasher);
            cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_losing, _before));
        });

    public void Dispose() => _fixture.Dispose();

    // Wrong current passwords sent at once all read the member before any of them saved. Each is counted before it is
    // checked, one that lost its save on what is stored then, so that they count as many as they are: the one that reaches
    // the limit locks the member out, and those after it are refused unchecked.
    [Fact]
    public async Task WrongCurrentPasswordsSentAtOnceAreEachCountedAndThoseAfterTheLimitUnchecked()
    {
        var member = await CreateMemberAsync();
        var original = (await StoredAsync(member.Id)).PasswordHash!;
        var gate = new Gate(Limit + 2);

        var answers = await Task.WhenAll(Enumerable.Range(0, gate.Count).Select(index => MembersAsync(async members =>
        {
            var mia = (await members.FindByIdAsync(member.Id.ToString("D")))!;
            await gate.PassAsync();
            return (await members.ChangePasswordAsync(mia, $"wrong-{index}", NewPassword)).Errors.ShouldHaveSingleItem().Code;
        }))).WaitAsync(TimeSpan.FromMinutes(1), Token);

        answers.ShouldAllBe(code => code == nameof(IdentityErrorDescriber.PasswordMismatch));
        _hasher.Verified.Count(verified => verified.Hash == original).ShouldBe(Limit);
        (await MembersAsync(async members => await members.IsLockedOutAsync((await members.FindByIdAsync(member.Id.ToString("D")))!))).ShouldBeTrue();
        (await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword)))
            .Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.PasswordMismatch));
        (await MembersAsync(async members => await members.CheckPasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password))).ShouldBeTrue();
    }

    // On /me/change-password, a wrong password answered after a right one was checked and before the save of its new password
    // began: that save loses to the wrong one's place, is made again on what is stored, and the right one is taken. Before
    // #3597 its save was answered as `MemberChanged`, which told the sender it was right. In the next test the wrong one
    // is answered while the right one is checked.
    [Fact]
    public async Task ARightPasswordOfTheMemberApiWhoseSaveLostToAWrongOneIsAnsweredAsRight()
    {
        var member = await CreateMemberAsync();
        var wrong = "";
        _before.Once(async () => wrong = await ChangeAsync(member, "wrong"));

        var right = await ChangeAsync(member, Password).WaitAsync(TimeSpan.FromMinutes(1), Token);

        wrong.ShouldBe(MemberErrorCodes.WrongPassword);
        right.ShouldBe("");
        var stored = await StoredAsync(member.Id);
        stored.AccessFailedCount.ShouldBe(0);
        (await MembersAsync(members => members.CheckPasswordAsync(stored, NewPassword))).ShouldBeTrue();
    }

    // On /me/change-password, a right password and a wrong one, whose check waits until the right one has reached its own
    // check, which waits until the wrong one is answered. The right one's save then loses to the place of the wrong one,
    // and it is answered as right all the same: before, it was answered with the concurrency failure, which no wrong
    // password gets, and which told the sender it was right.
    [Fact]
    public async Task ARightPasswordOfTheMemberApiWhoseSaveLostWhileItWasCheckedIsAnsweredAsRight()
    {
        var member = await CreateMemberAsync();
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hasher.BeforeCheck = provided =>
        {
            if (provided == Password)
            {
                checking.TrySetResult();
                answered.Task.Wait(TimeSpan.FromSeconds(20), Token);
            }
            else
            {
                checking.Task.Wait(TimeSpan.FromSeconds(20), Token);
            }
        };
        var right = Task.Run(() => ChangeAsync(member, Password), Token);
        var wrong = Task.Run(() => ChangeAsync(member, "wrong"), Token);
        (await wrong.WaitAsync(TimeSpan.FromMinutes(1), Token)).ShouldBe(MemberErrorCodes.WrongPassword);
        answered.TrySetResult();

        (await right.WaitAsync(TimeSpan.FromMinutes(1), Token)).ShouldBe("");
        _hasher.BeforeCheck = null;
        (await MembersAsync(async members => await members.CheckPasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, NewPassword))).ShouldBeTrue();
    }

    // A member deactivated while its right password, on the last place, is checked: the change's save loses to the
    // deactivation and reloads the member, which then changes no password (#3609). The right password gives its place
    // back and lifts the lockout that place set.
    [Fact]
    public async Task APasswordChangeThatLostItsSaveToADeactivationChangesNothing()
    {
        var member = await CreateMemberAsync();
        await GuessWrongAsync(member, Limit - 1);
        var deactivated = 0;
        _hasher.BeforeCheck = provided =>
        {
            if (provided == Password && Interlocked.Exchange(ref deactivated, 1) == 0)
            {
                MembersAsync(async members => (await members.DeactivateAsync((await members.FindByIdAsync(member.Id.ToString("D")))!)).Succeeded)
                    .GetAwaiter().GetResult().ShouldBeTrue();
            }
        };

        var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));

        _hasher.BeforeCheck = null;
        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.ConcurrencyFailure));
        var stored = await StoredAsync(member.Id);
        stored.DeactivatedAt.ShouldNotBeNull();
        (stored.AccessFailedCount, stored.LockoutEnd).ShouldBe((0, null));
        (await MembersAsync(members => members.CheckPasswordAsync(stored, Password))).ShouldBeTrue();
    }

    // As above, but the request that deactivates the member also sets another password: the reload brings both, and the
    // password checked right was the one replaced, so the place is only undone and the count does not start again.
    [Fact]
    public async Task APasswordChangeThatLostItsSaveToADeactivationAndANewPasswordOnlyUndoesItsPlace()
    {
        var member = await CreateMemberAsync();
        await GuessWrongAsync(member, Limit - 1);
        var deactivated = 0;
        _hasher.BeforeCheck = provided =>
        {
            if (provided == Password && Interlocked.Exchange(ref deactivated, 1) == 0)
            {
                MembersAsync(async members => (await members.DeactivateAsync((await members.FindByIdAsync(member.Id.ToString("D")))!)).Succeeded)
                    .GetAwaiter().GetResult().ShouldBeTrue();
                _fixture.Read(context => context.Set<CmsMember>().Where(row => row.Id == member.Id).ExecuteUpdate(setters => setters
                    .SetProperty(row => row.PasswordHash, "another-hash")
                    .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString())));
            }
        };

        var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));

        _hasher.BeforeCheck = null;
        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.ConcurrencyFailure));
        var stored = await StoredAsync(member.Id);
        (stored.DeactivatedAt is not null, stored.PasswordHash).ShouldBe((true, "another-hash"));
        (stored.AccessFailedCount, stored.LockoutEnd).ShouldBe((Limit - 1, null));
    }

    // A right password on the last place whose save is refused for another reason than a lost race, here by the member's
    // validator, on a display name stored before the validator refused it: the refusal is answered, nothing of the change
    // is stored, and the place is given back with its lockout.
    [Fact]
    public async Task APasswordChangeWhoseSaveIsRefusedOtherwiseGivesItsPlaceBack()
    {
        const string Refused = "Mia\u0001";
        var member = await CreateMemberAsync();
        await GuessWrongAsync(member, Limit - 1);
        _fixture.Read(context => context.Set<CmsMember>().Where(row => row.Id == member.Id).ExecuteUpdate(setters => setters.SetProperty(row => row.DisplayName, Refused)));

        var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));

        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(MemberValidator.InvalidDisplayName);
        var stored = await StoredAsync(member.Id);
        (stored.AccessFailedCount, stored.LockoutEnd, stored.DisplayName).ShouldBe((0, null, Refused));
        (await MembersAsync(members => members.CheckPasswordAsync(stored, Password))).ShouldBeTrue();
    }

    // A right current password whose place is the last one takes the new password and lifts the lockout that place set, read
    // back off whole microseconds on PostgreSQL.
    [Fact]
    public async Task ARightPasswordThatTookTheLastPlaceLiftsItsLockout()
    {
        var member = await CreateMemberAsync();
        for (var guess = 0; guess < Limit - 1; guess++)
        {
            (await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, $"wrong-{guess}", NewPassword)))
                .Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.PasswordMismatch));
        }

        _fixture.Clock.Advance(TimeSpan.FromTicks(3));
        var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));

        result.Succeeded.ShouldBeTrue(string.Join(", ", result.Errors.Select(error => error.Code)));
        var stored = await StoredAsync(member.Id);
        (stored.AccessFailedCount, stored.LockoutEnd).ShouldBe((0, null));
    }

    // A right password whose place is the last one lifts the lockout that place set, but not one another request set while
    // it was checked: its save loses to that request, and the lockout it reloads is not its own.
    [Fact]
    public async Task ARightPasswordKeepsALockoutAnotherRequestSetWhileItWasChecked()
    {
        var member = await CreateMemberAsync();
        for (var guess = 0; guess < Limit - 1; guess++)
        {
            (await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, $"wrong-{guess}", NewPassword)))
                .Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.PasswordMismatch));
        }

        var later = await _fixture.WithAsync(services => Task.FromResult(services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(1)));
        var set = 0;
        _hasher.BeforeCheck = provided =>
        {
            if (provided == Password && Interlocked.Exchange(ref set, 1) == 0)
            {
                MembersAsync(async members => (await members.SetLockoutEndDateAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, later)).Succeeded)
                    .GetAwaiter().GetResult().ShouldBeTrue();
            }
        };

        var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));

        _hasher.BeforeCheck = null;
        result.Succeeded.ShouldBeTrue(string.Join(", ", result.Errors.Select(error => error.Code)));
        set.ShouldBe(1);
        var stored = await StoredAsync(member.Id);
        stored.LockoutEnd.ShouldNotBeNull().ShouldBe(later, TimeSpan.FromSeconds(1));
        stored.AccessFailedCount.ShouldBe(0);
        (await MembersAsync(members => members.IsLockedOutAsync(stored))).ShouldBeTrue();
        (await MembersAsync(members => members.CheckPasswordAsync(stored, NewPassword))).ShouldBeTrue();
    }

    // A right current password whose save of the new one lost to another save of the member: it is checked again only when
    // that save changed the password, and then against the password it reloaded, so the old one is refused, as for admin
    // users (UserStoreTests.ACurrentPasswordIsCheckedAgainOnlyWhenTheSaveLostToAnotherPassword).
    [Fact]
    public async Task ACurrentPasswordIsCheckedAgainOnlyWhenTheSaveLostToAnotherPassword()
    {
        var member = await CreateMemberAsync();
        var original = (await StoredAsync(member.Id)).PasswordHash;
        var operators = new PasswordHasher<CmsMember>().HashPassword(new CmsMember(), "Operator-horse-3");
        async Task<(string Answer, int Checks, int Hashes)> AfterAnotherSaveAsync(string? hash)
        {
            _hasher.Clear();
            var saved = 0;
            _hasher.BeforeCheck = _ =>
            {
                if (Interlocked.Exchange(ref saved, 1) == 0)
                {
                    _fixture.Read(context => context.Set<CmsMember>().Where(row => row.Id == member.Id).ExecuteUpdate(setters => setters
                        .SetProperty(row => row.PasswordHash, row => hash ?? row.PasswordHash)
                        .SetProperty(row => row.ConcurrencyStamp, Guid.NewGuid().ToString())));
                }
            };
            var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, Password, NewPassword));
            _hasher.BeforeCheck = null;
            return (result.Succeeded ? "" : result.Errors.ShouldHaveSingleItem().Code, _hasher.Verified.Count, _hasher.Hashed);
        }

        (await AfterAnotherSaveAsync(null)).ShouldBe(("", 1, 1));
        _fixture.Read(context => context.Set<CmsMember>().Where(row => row.Id == member.Id).ExecuteUpdate(setters => setters.SetProperty(row => row.PasswordHash, original)));
        (await AfterAnotherSaveAsync(operators)).ShouldBe((nameof(IdentityErrorDescriber.PasswordMismatch), 2, 1));

        var stored = await StoredAsync(member.Id);
        stored.PasswordHash.ShouldBe(operators);
        stored.AccessFailedCount.ShouldBe(1);
    }

    // Saves that keep losing, as under a flood of other saves of the member. A place is taken in a conditional update, which
    // loses to no save, so each guess is checked once, after the new password is hashed once: a wrong one is answered then
    // and stays counted, and a right one tries its save until the tries run out and is answered as a wrong one. It gives
    // its place back all the same, so that it locks nobody out, even from the last place, where it once stayed counted
    // (#3601, decision record 0012).
    [Fact]
    public async Task AChangeWhoseSavesKeepLosingAnswersTheSameForARightAndAWrongPassword()
    {
        var member = await CreateMemberAsync();
        var tries = 2 * Limit;
        const string Mismatch = nameof(IdentityErrorDescriber.PasswordMismatch);
        async Task<(string Code, int Saves, int Checks, int Hashes)> ChangeAsync(string current)
        {
            _hasher.Clear();
            _losing.Arm();
            var result = await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, current, NewPassword));
            return (result.Errors.ShouldHaveSingleItem().Code, _losing.Disarm(), _hasher.Verified.Count, _hasher.Hashed);
        }

        (await ChangeAsync(Password)).ShouldBe((Mismatch, tries, 1, 1));
        (await StoredAsync(member.Id)).AccessFailedCount.ShouldBe(0);
        (await ChangeAsync("wrong")).ShouldBe((Mismatch, 0, 1, 1));
        (await StoredAsync(member.Id)).AccessFailedCount.ShouldBe(1);

        for (var guess = 1; guess < Limit - 1; guess++)
        {
            (await ChangeAsync($"wrong-{guess}")).Code.ShouldBe(Mismatch);
        }

        (await ChangeAsync(Password)).ShouldBe((Mismatch, tries, 1, 1));
        var stored = await StoredAsync(member.Id);
        (stored.AccessFailedCount, stored.LockoutEnd).ShouldBe((0, null));
        (await MembersAsync(members => members.IsLockedOutAsync(stored))).ShouldBeFalse();
        (await MembersAsync(members => members.CheckPasswordAsync(stored, Password))).ShouldBeTrue();
    }

    private async Task GuessWrongAsync(CmsMember member, int times)
    {
        for (var guess = 0; guess < times; guess++)
        {
            (await MembersAsync(async members => await members.ChangePasswordAsync((await members.FindByIdAsync(member.Id.ToString("D")))!, $"wrong-{guess}", NewPassword)))
                .Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(IdentityErrorDescriber.PasswordMismatch));
        }
    }

    private Task<T> MembersAsync<T>(Func<MemberManager, Task<T>> work) =>
        _fixture.WithAsync(services => work(services.GetRequiredService<MemberManager>()));

    // A change of the member's password on /me/change-password, as the member: its error code, or empty when it was taken.
    private Task<string> ChangeAsync(CmsMember member, string current) => _fixture.WithAsync(async services =>
    {
        using var caller = MemberOperation.Begin(services.GetRequiredService<IOperationContextAccessor>(), member, services.GetRequiredService<TimeProvider>());
        try
        {
            await services.GetRequiredService<MemberAccountService>().ChangePasswordAsync(current, NewPassword, Token);
            return "";
        }
        catch (ValidationException refused)
        {
            return refused.Errors.ShouldHaveSingleItem().Code;
        }
    });

    private Task<CmsMember> StoredAsync(Guid id) =>
        MembersAsync(async members => (await members.FindByIdAsync(id.ToString("D"))).ShouldNotBeNull());

    private async Task<CmsMember> CreateMemberAsync()
    {
        var member = new CmsMember { Email = "mia@example.com", EmailConfirmed = true };
        await MembersAsync(async members =>
        {
            Succeeded(await members.CreateAsync(member, Password));
            return true;
        });
        _hasher.Clear();
        return member;
    }

    // Identity's hasher, which records each check of a password: the hash it was checked against, and the guess.
    private sealed class MemberHasher : IPasswordHasher<CmsMember>
    {
        private readonly PasswordHasher<CmsMember> _inner = new();
        private int _hashed;

        public System.Collections.Concurrent.ConcurrentQueue<(string Hash, string Provided)> Verified { get; } = new();

        public int Hashed => Volatile.Read(ref _hashed);

        public Action<string>? BeforeCheck { get; set; }

        public void Clear()
        {
            Verified.Clear();
            Interlocked.Exchange(ref _hashed, 0);
        }

        public string HashPassword(CmsMember user, string password)
        {
            Interlocked.Increment(ref _hashed);
            return _inner.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(CmsMember user, string hashedPassword, string providedPassword)
        {
            BeforeCheck?.Invoke(providedPassword);
            Verified.Enqueue((hashedPassword, providedPassword));
            return _inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    // Lets the requests go on only once each has read the member, so that all of them read it as it was before any saved.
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

    // While armed, every save of a member loses, as to another request's save that went through just before it, and is
    // counted.
    private sealed class LosingSaves : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int _armed;
        private int _passing;
        private int _saves;

        // The first saves, as many as passing, go through.
        public void Arm(int passing = 0)
        {
            Volatile.Write(ref _passing, passing);
            Volatile.Write(ref _armed, 1);
        }

        public int Disarm()
        {
            Volatile.Write(ref _armed, 0);
            return Interlocked.Exchange(ref _saves, 0);
        }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _armed) == 1)
            {
                foreach (var entry in eventData.Context!.ChangeTracker.Entries<CmsMember>().Where(entry => entry.State == EntityState.Modified))
                {
                    if (Interlocked.Increment(ref _saves) > Volatile.Read(ref _passing))
                    {
                        entry.Property(member => member.ConcurrencyStamp).OriginalValue = "another-request";
                    }
                }
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    // Runs another request once, before the next transaction of the system database begins, so that its saves go through
    // between what the request that begins it read and what it saves. The member's saves each run in a transaction.
    private sealed class BeforeTransaction : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        private Func<Task>? _next;

        public void Once(Func<Task> request) => Volatile.Write(ref _next, request);

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction>> TransactionStartingAsync(
            System.Data.Common.DbConnection connection,
            Microsoft.EntityFrameworkCore.Diagnostics.TransactionStartingEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _next, null) is { } request)
            {
                await request();
            }

            return result;
        }
    }
}
