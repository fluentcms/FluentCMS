using System.Text.Json.Nodes;
using FluentCMS.Admin.Api;
using FluentCMS.Core.Authorization;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.ApiTests;

// The trash of an entry as the form reaches it (A-15): a delete moves it there, a lookup by id finds it with its deletedAt,
// and a restore brings it back; the trash is closed to a caller who may neither restore nor purge.
public sealed class TrashTests
{
    private static CancellationToken Token => AdminHost.Token;

    [Fact]
    public async Task ADeletedEntryIsFoundInTheTrashAndARestoreBringsItBack()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        var created = await client.Client.CreateEntryAsync("article", new JsonObject { ["title"] = "Moved to the trash" }, client.Client.StartAction("en"), Token);
        var id = created.Entry!.Id;

        await client.Client.DeleteEntryAsync("article", id, null, "en", Token);
        var gone = await Should.ThrowAsync<ApiProblemException>(() => client.Client.GetEntryAsync("article", id, "en", Token));
        var found = await client.Client.FindInTrashAsync("article", id, null, "en", Token);
        var restored = await client.Client.RestoreEntryAsync("article", id, null, "en", Token);

        gone.Problem.Status.ShouldBe(404);
        found.ShouldNotBeNull().Id.ShouldBe(id);
        found.DeletedAt.ShouldNotBeNull();
        found.Fields["title"]!.GetValue<string>().ShouldBe("Moved to the trash");
        restored.Id.ShouldBe(id);
        (await client.Client.GetEntryAsync("article", id, "en", Token)).Entry!.Id.ShouldBe(id);
        (await client.Client.FindInTrashAsync("article", id, null, "en", Token)).ShouldBeNull();
    }

    [Fact]
    public async Task AnAuthorMovesItsOwnEntryToTheTrashButMayNotLookInIt()
    {
        await using var admin = new AdminHost();
        using var author = await admin.SignInAsync(BuiltInRoles.AuthorName);
        var created = await author.Client.CreateEntryAsync("article", new JsonObject { ["title"] = "My own" }, author.Client.StartAction("en"), Token);

        await author.Client.DeleteEntryAsync("article", created.Entry!.Id, null, "en", Token);
        var refused = await Should.ThrowAsync<ApiProblemException>(() => author.Client.FindInTrashAsync("article", created.Entry.Id, null, "en", Token));

        refused.Problem.Status.ShouldBe(403);
    }
}
