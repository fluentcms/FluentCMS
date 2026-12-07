using Bunit;
using FluentCMS.Admin.Interop;
using Microsoft.JSInterop;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.Tests;

// The tab's sessionStorage tells a storage the browser refuses from one that has no room left for a write (#3674).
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

        await Should.ThrowAsync<TabStorageFullException>(storage.SetAsync("full", "x").AsTask());
        await Should.ThrowAsync<TabStorageRefusedException>(storage.SetAsync("refused", "x").AsTask());
    }
}
