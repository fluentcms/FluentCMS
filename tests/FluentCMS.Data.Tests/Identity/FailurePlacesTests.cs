using FluentCMS.Core.Identity;
using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Identity.IdentityFixture;

namespace FluentCMS.Data.Tests.Identity;

// The caller's user read again after an update of the lockout's count, when a failed save left it detached and another
// instance of the same user is tracked (#4036).
public sealed class FailurePlacesTests : IDisposable
{
    private readonly IdentityFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task ADetachedUserTakesWhatIsStoredWhenAnotherInstanceIsTracked()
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

        (await FailurePlaces.RefreshAsync(context, caller, Token)).ShouldBeTrue();

        (caller.AccessFailedCount, caller.LockoutEnd, caller.ConcurrencyStamp).ShouldBe((3, (DateTimeOffset?)end, stamp));
        (tracked.AccessFailedCount, tracked.LockoutEnd, tracked.ConcurrencyStamp).ShouldBe((3, (DateTimeOffset?)end, stamp));
        context.Entry(tracked).State.ShouldBe(EntityState.Unchanged);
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

        (await FailurePlaces.RefreshAsync(context, caller, Token)).ShouldBeFalse();
    }
}
