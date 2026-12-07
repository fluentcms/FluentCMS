using Bunit;
using FluentCMS.Admin.Interop;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

// The tab's sessionStorage names a storage that has no room left for a write apart from one the browser refuses (#3674).
public sealed class SessionStorageTests : BunitContext
{
    [Fact]
    public async Task AWriteThatExceedsTheQuotaIsAFullStorageAndARefusalIsARefusal()
    {
        JSInterop.SetupVoid("sessionStorage.setItem", call => (string?)call.Arguments[0] == "full")
            .SetException(new JSException("Failed to execute 'setItem' on 'Storage': Setting the value of 'full' exceeded the quota."));
        JSInterop.SetupVoid("sessionStorage.setItem", call => (string?)call.Arguments[0] == "refused")
            .SetException(new JSException("The operation is insecure."));
        var storage = new SessionStorageInterop(JSInterop.JSRuntime);

        // A handler of a refusal takes a full storage too.
        (await Should.ThrowAsync<TabStorageFullException>(storage.SetAsync("full", "x").AsTask())).ShouldBeAssignableTo<TabStorageRefusedException>();
        await Should.ThrowAsync<TabStorageRefusedException>(storage.SetAsync("refused", "x").AsTask());
    }
}
