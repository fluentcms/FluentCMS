using System.Reflection;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// A save of an admin user that the database ends as the victim of a deadlock, as SQL Server may when two saves meet on the
// user's rows (#3609). SQLite reports none, so the manager is given a provider that takes the test's victim for one.
public sealed class UserSaveDeadlockTests : IDisposable
{
    private readonly DeadlockOnce _deadlock = new();
    private readonly IdentityFixture _fixture;

    public UserSaveDeadlockTests() =>
        _fixture = new IdentityFixture(cms => cms.Services.ConfigureDbContext<SystemDbContext>(options => options.AddInterceptors(_deadlock)));

    public void Dispose() => _fixture.Dispose();

    // Outside a transaction it loses as to another save: the change is answered as a concurrency failure, and the user is
    // read again as it is stored.
    [Fact]
    public async Task ASaveADeadlockEndsOutsideATransactionIsAConcurrencyFailure()
    {
        var created = await _fixture.CreateUserAsync("ada");
        var later = _fixture.Clock.GetUtcNow().AddDays(1);

        var (result, lockoutEnd) = await ManagerAsync(async (users, _) =>
        {
            var ada = (await users.FindByIdAsync(created.Id.ToString("D")))!;
            _deadlock.Arm();
            var changed = await users.SetLockoutEndDateAsync(ada, later);
            return (changed, ada.LockoutEnd);
        });

        _deadlock.Thrown.ShouldBe(1);
        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(nameof(Microsoft.AspNetCore.Identity.IdentityErrorDescriber.ConcurrencyFailure));
        lockoutEnd.ShouldBeNull();
        (await _fixture.FindAsync(created.Id)).LockoutEnd.ShouldBeNull();
    }

    // Inside a transaction of identity's changes the transaction is gone with the victim, so the deadlock is thrown.
    [Fact]
    public async Task ASaveADeadlockEndsInsideATransactionIsThrown()
    {
        var created = await _fixture.CreateUserAsync("ada");
        var later = _fixture.Clock.GetUtcNow().AddDays(1);

        await ManagerAsync(async (users, services) =>
        {
            var ada = (await users.FindByIdAsync(created.Id.ToString("D")))!;
            _deadlock.Arm();
            await Should.ThrowAsync<DeadlockOnce.Victim>(() => services.GetRequiredService<IdentityChanges>()
                .RunAsync(() => users.SetLockoutEndDateAsync(ada, later), Token));
            return true;
        });

        _deadlock.Thrown.ShouldBe(1);
        (await _fixture.FindAsync(created.Id)).LockoutEnd.ShouldBeNull();
    }

    private Task<T> ManagerAsync<T>(Func<CmsUserManager, IServiceProvider, Task<T>> work) => _fixture.WithAsync(async services =>
    {
        using var users = ActivatorUtilities.CreateInstance<CmsUserManager>(services, new DeadlockingServices(services));
        return await work(users, services);
    });

    // The services of the request, with the provider that also takes a Victim for a deadlock.
    private sealed class DeadlockingServices(IServiceProvider inner) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IDataProvider) ? DeadlockingProvider.Around(inner.GetRequiredService<IDataProvider>()) : inner.GetService(serviceType);
    }

#pragma warning disable CA1852 // DispatchProxy derives from it.
    private class DeadlockingProvider : DispatchProxy
#pragma warning restore CA1852
    {
        private IDataProvider _inner = null!;

        public static IDataProvider Around(IDataProvider inner)
        {
            var proxy = Create<IDataProvider, DeadlockingProvider>();
            ((DeadlockingProvider)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IDataProvider.IsDeadlock) && args![0] is DeadlockOnce.Victim
                ? true
                : targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
    }

    // Once armed, ends the next save of a user that changes it, before any command is sent.
    private sealed class DeadlockOnce : SaveChangesInterceptor
    {
        private int _armed;
        private int _thrown;

        public int Thrown => Volatile.Read(ref _thrown);

        public void Arm() => Volatile.Write(ref _armed, 1);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<CmsUser>().Any(entry => entry.State == EntityState.Modified) && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Interlocked.Increment(ref _thrown);
                throw new Victim();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public sealed class Victim() : InvalidOperationException("The database chose the save as the victim of a deadlock.");
    }
}
