using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

public sealed class AdminTestContextTests : AdminTestContext
{
    // The end of a later navigation is heard by every listener, as if nothing had waited before.
    [Fact]
    public async Task AWaitThatTimedOutLeavesTheNextNavigationAlone()
    {
        Start();
        var navigation = Services.GetRequiredService<NavigationManager>();
        await Should.ThrowAsync<TimeoutException>(() => EndUnseenAsync(() => { }, TimeSpan.Zero));

        var (held, heard) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource());
        using var question = navigation.RegisterLocationChangingHandler(async _ => await held.Task.ConfigureAwait(false));
        navigation.LocationChanged += (_, _) => heard.SetResult();
        navigation.NavigateTo("content");
        held.SetResult();

        await heard.Task.WaitAsync(ComponentTestSetup.WaitTimeout, Xunit.TestContext.Current.CancellationToken);
    }
}
