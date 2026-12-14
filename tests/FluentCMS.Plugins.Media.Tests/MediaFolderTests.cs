using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Media.Tests.MediaHost;

namespace FluentCMS.Plugins.Media.Tests;

public sealed class MediaFolderTests(MediaHost media) : IClassFixture<MediaHost>
{
    [Fact]
    public async Task FoldersNestAndMoveWithTheirSubfoldersAndAssets()
    {
        using var client = await media.AdminAsync();
        var archive = await FolderAsync(client, Unique("archive"));
        var photos = await FolderAsync(client, Unique("photos"));
        var summer = await FolderAsync(client, "summer", photos);
        var beach = await FolderAsync(client, "beach", summer);
        var asset = Id((await UploadedAsync(client, beach, ("sand.jpg", Files.Jpeg(1, 1)))).Single()!);

        var moved = await PostAsync(client, $"{Root}/folders/{summer:D}/move", new { parentId = archive });
        var renamed = await JsonAsync(await client.PatchAsJsonAsync(new Uri($"{Root}/folders/{summer:D}", UriKind.Relative), new { name = "summer 2026" }, Token));

        moved["parentId"]!.GetValue<string>().ShouldBe(archive.ToString("D"));
        renamed["name"]!.GetValue<string>().ShouldBe("summer 2026");
        (await GetAsync(client, $"{Root}?folder={archive:D}&subfolders=true"))["items"]!.AsArray().Select(item => Id(item!)).ShouldBe([asset]);
        (await GetAsync(client, $"{Root}?folder={photos:D}&subfolders=true"))["items"]!.AsArray().ShouldBeEmpty();
        (await GetAsync(client, $"{Root}/{asset:D}"))["folderId"]!.GetValue<string>().ShouldBe(beach.ToString("D"));

        await using var scope = media.Services.CreateAsyncScope();
        var folders = await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Folder>().AsNoTracking().ToDictionaryAsync(folder => folder.Id, Token);
        folders[beach].Path.ShouldBe($"/{archive:D}/{summer:D}/{beach:D}/");
        folders[summer].Path.ShouldBe($"/{archive:D}/{summer:D}/");
    }

    [Fact]
    public async Task AFolderCannotMoveIntoItselfTakeATakenNameOrBeDeletedWhileItHoldsAnything()
    {
        using var client = await media.AdminAsync();
        var photosName = Unique("photos");
        var otherName = Unique("other");
        var photos = await FolderAsync(client, photosName);
        var summer = await FolderAsync(client, "summer", photos);
        await FolderAsync(client, otherName);

        using var cycle = await client.PostAsJsonAsync(new Uri($"{Root}/folders/{photos:D}/move", UriKind.Relative), new { parentId = summer }, Token);
        using var self = await client.PostAsJsonAsync(new Uri($"{Root}/folders/{photos:D}/move", UriKind.Relative), new { parentId = photos }, Token);
        using var taken = await client.PostAsJsonAsync(new Uri($"{Root}/folders", UriKind.Relative), new { name = photosName }, Token);
        using var renamedOnto = await client.PatchAsJsonAsync(new Uri($"{Root}/folders/{photos:D}", UriKind.Relative), new { name = otherName }, Token);
        using var notEmpty = await client.DeleteAsync(new Uri($"{Root}/folders/{photos:D}", UriKind.Relative), Token);
        using var invalid = await client.PostAsJsonAsync(new Uri($"{Root}/folders", UriKind.Relative), new { name = "a/b" }, Token);

        cycle.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(cycle)).ShouldBe(MediaErrorCodes.FolderCycle);
        (await CodeAsync(self)).ShouldBe(MediaErrorCodes.FolderCycle);
        (await CodeAsync(taken)).ShouldBe(MediaErrorCodes.FolderNameTaken);
        (await CodeAsync(renamedOnto)).ShouldBe(MediaErrorCodes.FolderNameTaken);
        (await CodeAsync(notEmpty)).ShouldBe(MediaErrorCodes.FolderNotEmpty);
        (await CodeAsync(invalid)).ShouldBe(MediaErrorCodes.InvalidField);

        var asset = Id((await UploadedAsync(client, summer, ("a.png", Files.Png(1, 1)))).Single()!);
        using var holdsAsset = await client.DeleteAsync(new Uri($"{Root}/folders/{summer:D}", UriKind.Relative), Token);
        (await CodeAsync(holdsAsset)).ShouldBe(MediaErrorCodes.FolderNotEmpty);
        (await PostAsync(client, $"{Root}/{asset:D}/move", new { folderId = (Guid?)null }))["folderId"].ShouldBeNull();
        using var emptied = await client.DeleteAsync(new Uri($"{Root}/folders/{summer:D}", UriKind.Relative), Token);
        emptied.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // An upload holds its folder through the commit of its assets, and a deletion of the folder takes the same hold: the
    // folder deleted while the files are read, the upload is refused and leaves no asset in a missing folder (#4056).
    [Fact]
    public async Task AnUploadIntoAFolderDeletedWhileItsFilesAreReadIsRefused()
    {
        await using var host = new MediaHost();
        var pause = new UploadPause();
        host.Host.WithServices(services => services.AddSingleton(pause)).Configure(cms => cms.Providers.Use<IImageProcessor, PausingProcessor>());
        using var admin = await host.AdminAsync();
        var folder = await FolderAsync(admin, Unique("doomed"));
        pause.Identifying = async () =>
        {
            pause.Identifying = null;
            using var deleted = await admin.DeleteAsync(new Uri($"{Root}/folders/{folder:D}", UriKind.Relative), Token);
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        };

        using var upload = await UploadAsync(admin, folder, ("a.png", Files.Png(1, 1)));

        (await CodeAsync(upload)).ShouldBe(MediaErrorCodes.FolderNotFound);
        (await OrphansAsync(host)).ShouldBe(0);
    }

    [Fact]
    public async Task AnUploadAndTheDeletionOfItsFolderLeaveNoAssetInAMissingFolder()
    {
        using var admin = await media.AdminAsync();
        for (var round = 0; round < 10; round++)
        {
            var folder = await FolderAsync(admin, Unique("raced"));
            var upload = UploadAsync(admin, folder, ("a.png", Files.Png(1, 1)));
            var deletion = admin.DeleteAsync(new Uri($"{Root}/folders/{folder:D}", UriKind.Relative), Token);
            using var uploaded = await upload;
            using var deleted = await deletion;

            (uploaded.IsSuccessStatusCode ^ deleted.IsSuccessStatusCode).ShouldBeTrue();
        }

        (await OrphansAsync(media)).ShouldBe(0);
    }

    private static async Task<int> OrphansAsync(MediaHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>();
        return await database.Set<Asset>().CountAsync(asset => asset.FolderId != null && !database.Set<Folder>().Any(folder => folder.Id == asset.FolderId), Token);
    }

    [Fact]
    public async Task AGrantLimitedToAFolderListsAndUploadsOnlyThereAndInItsSubfolders()
    {
        using var admin = await media.AdminAsync();
        var team = await FolderAsync(admin, Unique("team"));
        var drafts = await FolderAsync(admin, "drafts", team);
        var other = await FolderAsync(admin, Unique("other"));
        var inTeam = Id((await UploadedAsync(admin, team, ("a.png", Files.Png(1, 1)))).Single()!);
        var inOther = Id((await UploadedAsync(admin, other, ("b.png", Files.Png(1, 1)))).Single()!);
        await UploadedAsync(admin, null, ("c.png", Files.Png(1, 1)));
        using var editor = await media.ClientWithAsync(admin, new { permission = "media.*", constraints = new { resources = new[] { team.ToString("D") } } });

        var listed = (await GetAsync(editor, Root))["items"]!.AsArray().Select(item => Id(item!)).ToList();
        var folders = (await GetAsync(editor, $"{Root}/folders"))["items"]!.AsArray().Select(item => Id(item!)).ToList();
        var uploaded = await UploadedAsync(editor, drafts, ("d.png", Files.Png(1, 1)));
        using var elsewhere = await UploadAsync(editor, other, ("e.png", Files.Png(1, 1)));
        using var atRoot = await UploadAsync(editor, null, ("f.png", Files.Png(1, 1)));
        using var readOther = await editor.GetAsync(new Uri($"{Root}/{inOther:D}", UriKind.Relative), Token);
        using var moveOut = await editor.PostAsJsonAsync(new Uri($"{Root}/{inTeam:D}/move", UriKind.Relative), new { folderId = other }, Token);
        using var rootList = await editor.GetAsync(new Uri($"{Root}?folder=root", UriKind.Relative), Token);

        listed.ShouldBe([inTeam]);
        folders.ShouldBe([drafts, team], ignoreOrder: true);
        uploaded.Single()!["folderId"]!.GetValue<string>().ShouldBe(drafts.ToString("D"));
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(elsewhere)).ShouldBe(MediaErrorCodes.FolderNotFound);
        atRoot.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        readOther.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        moveOut.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await JsonAsync(rootList))["items"]!.AsArray().ShouldBeEmpty();
        (await GetAsync(editor, $"{Root}?folder={team:D}&subfolders=true"))["total"]!.GetValue<long>().ShouldBe(2);
    }

    [Fact]
    public async Task ACallerWithoutAMediaPermissionIsRefused()
    {
        using var admin = await media.AdminAsync();
        var asset = Id((await UploadedAsync(admin, null, ("a.png", Files.Png(1, 1)))).Single()!);
        using var reader = await media.ClientWithAsync(admin, new { permission = "media.read" });
        using var nobody = await media.ClientWithAsync(admin, new { permission = "schema.read" });

        using var list = await nobody.GetAsync(new Uri(Root, UriKind.Relative), Token);
        using var folders = await nobody.GetAsync(new Uri($"{Root}/folders", UriKind.Relative), Token);
        using var upload = await UploadAsync(reader, null, ("b.png", Files.Png(1, 1)));
        using var delete = await reader.DeleteAsync(new Uri($"{Root}/{asset:D}", UriKind.Relative), Token);
        using var folder = await reader.PostAsJsonAsync(new Uri($"{Root}/folders", UriKind.Relative), new { name = "x" }, Token);
        using var anonymous = await media.Host.CreateClient().GetAsync(new Uri(Root, UriKind.Relative), Token);

        list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        folders.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        upload.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        delete.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        folder.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await GetAsync(reader, $"{Root}/{asset:D}"))["fileName"]!.GetValue<string>().ShouldBe("a.png");
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, Token);
        return await JsonAsync(response);
    }
}

internal sealed class UploadPause
{
    public Func<Task>? Identifying { get; set; }
}

// The processor of the plugin, which runs the pause's Identifying first.
internal sealed class PausingProcessor(UploadPause pause) : IImageProcessor
{
    private readonly SkiaImageProcessor _inner = new();

    public bool CanDecode(string mimeType) => _inner.CanDecode(mimeType);

    public bool CanEncode(string mimeType) => _inner.CanEncode(mimeType);

    public async Task<ImageHeader?> IdentifyAsync(Stream image, CancellationToken cancellationToken = default)
    {
        if (pause.Identifying is { } identifying)
        {
            await identifying();
        }

        return await _inner.IdentifyAsync(image, cancellationToken);
    }

    public Task ProcessAsync(Stream image, ImageTransform transform, Stream output, CancellationToken cancellationToken = default) => _inner.ProcessAsync(image, transform, output, cancellationToken);
}
