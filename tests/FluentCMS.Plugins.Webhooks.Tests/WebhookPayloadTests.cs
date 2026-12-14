using System.Text.Json.Nodes;
using FluentCMS.Events;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.Webhooks.Tests;

// The data of cache.invalidated keeps its tags as they were evicted and adds the content types they name (#4104).
public sealed class WebhookPayloadTests(WebhookFixture hosts) : IClassFixture<WebhookFixture>
{
    [Fact]
    public async Task ASiteTagNamesEveryTypeATypeTagItsTypeAndAnEntryTagNone()
    {
        var host = await hosts.HostAsync();
        var schema = host.Services.GetRequiredService<SchemaModel>();
        var site = Guid.CreateVersion7();
        var entry = Guid.CreateVersion7();
        string[] every = [.. schema.ContentTypes.Select(type => type.Name).Order(StringComparer.Ordinal)];

        var bySite = DataOf([$"site:{site:D}"], schema);
        var byType = DataOf([$"entry:{entry:D}", $"type:{site:D}:page", "type:global:article", $"type:{site:D}:page"], schema);
        var byEntry = DataOf([$"entry:{entry:D}"], schema);

        every.ShouldContain("article");
        every.ShouldContain("page");
        bySite.Tags.ShouldBe([$"site:{site:D}"]);
        bySite.Types.ShouldBe(every);
        byType.Tags.ShouldBe([$"entry:{entry:D}", $"type:{site:D}:page", "type:global:article", $"type:{site:D}:page"]);
        byType.Types.ShouldBe(["article", "page"]);
        byEntry.Types.ShouldBeEmpty();
    }

    // A removal of references names its entries' types apart from the tags, which hold only the entries' (#4112).
    [Fact]
    public async Task TheTypesAnEventNamesApartJoinThoseOfItsTags()
    {
        var host = await hosts.HostAsync();
        var schema = host.Services.GetRequiredService<SchemaModel>();
        var site = Guid.CreateVersion7();
        var entry = Guid.CreateVersion7();

        var apart = DataOf([$"entry:{entry:D}"], schema, ["page"]);
        var both = DataOf([$"entry:{entry:D}", $"type:{site:D}:page"], schema, ["page", "article"]);

        apart.Tags.ShouldBe([$"entry:{entry:D}"]);
        apart.Types.ShouldBe(["page"]);
        both.Tags.ShouldBe([$"entry:{entry:D}", $"type:{site:D}:page"]);
        both.Types.ShouldBe(["article", "page"]);
    }

    private static (string[] Tags, string[] Types) DataOf(string[] tags, SchemaModel schema, string[]? types = null)
    {
        var data = JsonNode.Parse(WebhookPayload.Of(new CacheInvalidatedEvent(tags) { Types = types ?? [] }, WebhookEvents.CacheInvalidated, schema))!["data"]!;
        return ([.. data["tags"]!.AsArray().Select(tag => tag!.GetValue<string>())], [.. data["types"]!.AsArray().Select(type => type!.GetValue<string>())]);
    }
}
