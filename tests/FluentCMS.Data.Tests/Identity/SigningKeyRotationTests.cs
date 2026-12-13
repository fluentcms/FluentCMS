using FluentCMS.Core.Identity.Oidc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// Rotations of a key that run at once on the database of the run, as the job on two instances, or the job and a command:
// the unique index of a use's sequence lets one successor in, and the others find it (#3313).
public sealed class SigningKeyRotationTests : IDisposable
{
    private readonly SaveGate _gate = new();
    private readonly IdentityFixture _fixture;

    public SigningKeyRotationTests() =>
        _fixture = new IdentityFixture(cms => cms.Services.ConfigureDbContext<Core.Storage.SystemDbContext>(options => options.AddInterceptors(_gate)));

    public void Dispose() => _fixture.Dispose();

    // Each rotation has read the keys before any of them saves, so each means to insert the same sequence.
    [Fact]
    public async Task OfRotationsThatReadTheKeysAtOnceOneMakesTheSuccessorAndTheOthersFindIt()
    {
        var store = _fixture.Database.Database.Services.GetRequiredService<SigningKeyStore>();
        await store.ReadAsync([SigningKey.Signing], Token);
        var overlap = TimeSpan.FromDays(14);
        _gate.Arm(4);

        var rotations = await Task.WhenAll(Enumerable.Range(0, _gate.Count)
                .Select(_ => Task.Run(() => store.RotateAsync(SigningKey.Signing, TimeSpan.FromDays(1), overlap, Token), Token)))
            .WaitAsync(TimeSpan.FromMinutes(1), Token);

        _gate.Arrived.ShouldBe(_gate.Count);
        rotations.Count(rotation => rotation.Made).ShouldBe(1);
        rotations.Select(rotation => rotation.Key.Id).Distinct().ShouldHaveSingleItem();
        var keys = _fixture.Read(context => context.Set<SigningKey>().AsNoTracking().Where(key => key.Use == SigningKey.Signing).OrderBy(key => key.Sequence).ToList());
        keys.Select(key => key.Sequence).ShouldBe([1, 2]);
        keys[1].Id.ShouldBe(rotations.Single(rotation => rotation.Made).Key.Id);
        keys[0].RetiredAt.ShouldBe(keys[1].ActiveFrom + overlap);
    }

    // Holds each save that adds a key until as many have come as it was armed for.
    private sealed class SaveGate : SaveChangesInterceptor
    {
        private TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;
        private int _arrived;

        public int Count => Volatile.Read(ref _count);

        public int Arrived => Volatile.Read(ref _arrived);

        public void Arm(int count)
        {
            _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _arrived, 0);
            Volatile.Write(ref _count, count);
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Count > 0 && eventData.Context!.ChangeTracker.Entries<SigningKey>().Any(entry => entry.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref _arrived) == Count)
                {
                    _open.TrySetResult();
                }

                await _open.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }

            return result;
        }
    }
}
