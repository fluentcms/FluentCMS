using System.Diagnostics;
using FluentCMS.Core.Storage;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Storage;

// The runtime holds one lock of the process while it tells every subscriber of a new diagnostic listener, and takes the
// same lock to end a subscription. A recorder that waits for it with its own lock taken, which a new listener needs, stops
// every thread that makes a listener from then on (#3992).
public sealed class AppliedMigrationsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARecorderThatEndsWhileAListenerIsAnnouncedHoldsNoLockOfItsOwn()
    {
        var recorder = AppliedMigrations.Record(null!);
        var ending = new Thread(recorder.Dispose) { IsBackground = true };
        using var announcement = new HeldAnnouncement();
        using var held = DiagnosticListener.AllListeners.Subscribe(announcement);

        var announcing = Task.Run(() => new DiagnosticListener(HeldAnnouncement.Name).Dispose(), Token);
        try
        {
            await announcement.Entered.WaitAsync(Patience, Token);
            ending.Start();
            SpinWait.SpinUntil(() => ending.ThreadState.HasFlag(System.Threading.ThreadState.WaitSleepJoin), Patience).ShouldBeTrue();

            (await Task.Run(() => recorder.Ids, Token).WaitAsync(Patience, Token)).ShouldBeEmpty();
        }
        finally
        {
            announcement.Release();
        }

        await announcing.WaitAsync(Patience, Token);
        ending.Join(Patience).ShouldBeTrue();
    }

    private sealed class HeldAnnouncement : IObserver<DiagnosticListener>, IDisposable
    {
        public const string Name = "FluentCMS.Core.Tests.HeldAnnouncement";

        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();

        public Task Entered => _entered.Task;

        public void Release() => _released.Set();

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == Name)
            {
                _entered.SetResult();
                _released.Wait();
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose() => _released.Dispose();
    }
}
