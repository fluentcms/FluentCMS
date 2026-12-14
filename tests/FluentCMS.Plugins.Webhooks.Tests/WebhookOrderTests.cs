using FluentCMS.Core.Events;
using FluentCMS.Core.Plugins;
using FluentCMS.Plugins.Tests;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Webhooks.Tests;

// A content delivery goes out once core has evicted the output cache for the same event, so a receiver that reads the
// Delivery API on it gets the change (#4104). Never opens a database.
public sealed class WebhookOrderTests
{
    [Theory]
    [InlineData("webhooks.content.published", "cache.content.published")]
    [InlineData("webhooks.content.unpublished", "cache.content.unpublished")]
    [InlineData("webhooks.content.trashed", "cache.content.trashed")]
    [InlineData("webhooks.content.restored", "cache.content.restored")]
    public void AContentDeliveryWaitsForTheEvictionOfItsEvent(string handler, string eviction)
    {
        using var services = PluginMigrationSetChecks.Host(PluginMigrationSets.Sqlite, cms => cms.AddPlugin<WebhooksPlugin>());

        services.GetRequiredService<OutboxRegistry>().WaitsFor(handler).ShouldBe([eviction]);
    }

    [Theory]
    [InlineData("webhooks.content.draft_saved")]
    [InlineData("webhooks.cache.invalidated")]
    [InlineData("webhooks.cleanup.site.deleted")]
    public void AHandlerWithNoOrderOrNoEvictionWaitsForNothing(string handler)
    {
        using var services = PluginMigrationSetChecks.Host(PluginMigrationSets.Sqlite, cms => cms.AddPlugin<WebhooksPlugin>());

        services.GetRequiredService<OutboxRegistry>().WaitsFor(handler).ShouldBeEmpty();
    }
}
