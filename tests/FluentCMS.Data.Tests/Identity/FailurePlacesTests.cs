using FluentCMS.Core.Identity;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// The caller's user read again after an update of the lockout's count, when a failed save left it detached and another
// instance of the same user is tracked: the caller's is tracked in its place, so that a later save of it goes through
// (#4036).
public sealed class FailurePlacesTests : IDisposable
{
    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task ADetachedUserIsTrackedWithWhatIsStoredInPlaceOfAnotherInstance()
    {
        var id = (await _fixture.CreateUserAsync("ann")).Id;
        using var scope = _fixture.Database.Database.NewScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var caller = await context.Set<CmsUser>().AsNoTracking().SingleAsync(row => row.Id == id, Token);
        var tracked = await context.Set<CmsUser>().SingleAsync(row => row.Id == id, Token);
        var end = Start.AddHours(1);
        var stamp = Guid.NewGuid().ToString();
        await context.Set<CmsUser>().Where(row => row.Id == id).ExecuteUpdateAsync(
            setters => setters
                .SetProperty(row => row.AccessFailedCount, 3)
                .SetProperty(row => row.LockoutEnd, end)
                .SetProperty(row => row.ConcurrencyStamp, stamp),
            Token);

        tracked.PhoneNumber = "555-0100";
        using var logs = new EventLogs();

        (await FailurePlaces.RefreshAsync(context, caller, logs.CreateLogger("test"), Token)).ShouldBeTrue();

        logs.Count("UnsavedCopyDropped").ShouldBe(1);

        (caller.AccessFailedCount, caller.LockoutEnd, caller.ConcurrencyStamp).ShouldBe((3, (DateTimeOffset?)end, stamp));
        context.Entry(caller).State.ShouldBe(EntityState.Unchanged);
        context.Entry(tracked).State.ShouldBe(EntityState.Detached);

        caller.PhoneNumber = "555-0199";
        Succeeded(await scope.ServiceProvider.GetRequiredService<CmsUserManager>().UpdateAsync(caller));
        var stored = await _fixture.FindAsync(id);
        (stored.PhoneNumber, stored.AccessFailedCount).ShouldBe(("555-0199", 3));
    }

    [Fact]
    public async Task ADetachedUserWhoseRowIsGoneIsNotRefreshed()
    {
        var id = (await _fixture.CreateUserAsync("ann")).Id;
        using var scope = _fixture.Database.Database.NewScope();
        var context = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
        var caller = await context.Set<CmsUser>().AsNoTracking().SingleAsync(row => row.Id == id, Token);
        _ = await context.Set<CmsUser>().SingleAsync(row => row.Id == id, Token);
        await context.Set<CmsUser>().Where(row => row.Id == id).ExecuteDeleteAsync(Token);

        (await FailurePlaces.RefreshAsync(context, caller, NullLogger.Instance, Token)).ShouldBeFalse();
    }
}
