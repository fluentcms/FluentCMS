using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Migrations;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Plugins;
using FluentCMS.Plugins.Media;
using FluentCMS.Sites;
using FluentCMS.Transfer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Media;

// The media export's pages on the provider of the run (#4058): the next page starts after the last row of the one before
// by the database's own comparison of ids and folder paths, which must agree with the order it sorts them in, so that a
// page boundary neither skips nor repeats a row.
public sealed class MediaExportPageTests : IDisposable
{
    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly DirectoryInfo _media = Directory.CreateTempSubdirectory("fluentcms-data-media-");
    private readonly IHost _host;

    public MediaExportPageTests()
    {
        _host = _database.CreateHost(
            ArticleSchemas.Titled,
            "Production",
            GeneratedMigrations.CompileFirst(ArticleSchemas.Titled),
            new Dictionary<string, string?> { ["FluentCms:Media:Local:Root"] = _media.FullName },
            configure: cms => cms.AddPlugin<MediaPlugin>());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _host.Dispose();
        _database.Dispose();
        _media.Delete(recursive: true);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task EveryFolderAndAssetIsWrittenOnceAcrossPageBoundaries(int pageSize, bool withFiles)
    {
        await _host.Services.GetRequiredService<MigrationRunner>().MigrateAsync(Token);
        var (folders, assets) = await AddLibraryAsync();
        var export = new CollectedExport(withFiles ? new Dictionary<string, string> { [MediaTransfer.FilesOption] = "true" } : []);

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            var transfer = ActivatorUtilities.CreateInstance<MediaTransfer>(scope.ServiceProvider);
            transfer.PageSize = pageSize;
            await transfer.ExportAsync(export, Token);
        }

        var folderLines = Lines(export.Entries["folders.jsonl"]);
        var written = folderLines.Select(line => Guid.Parse(line["id"]!.GetValue<string>())).ToList();
        written.ShouldBe(folders.Select(folder => folder.Id), ignoreOrder: true);
        foreach (var line in folderLines.Where(line => line["parentId"] is not null))
        {
            written.IndexOf(Guid.Parse(line["parentId"]!.GetValue<string>())).ShouldBeLessThan(written.IndexOf(Guid.Parse(line["id"]!.GetValue<string>())));
        }

        var assetLines = Lines(export.Entries["assets.jsonl"]).Select(line => Guid.Parse(line["id"]!.GetValue<string>())).ToList();
        assetLines.ShouldBe(assets, ignoreOrder: true);
        assetLines.ShouldBe(await InDatabaseOrderAsync(), "the lines follow the database's order of ids");
    }

    private async Task<(List<Folder> Folders, List<Guid> Assets)> AddLibraryAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var media = scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>();
        List<Folder> folders = [];
        Folder Add(Folder? parent, string name)
        {
            var folder = new Folder { Id = Guid.NewGuid(), SiteId = DefaultSite.Id, ParentId = parent?.Id, Name = name };
            folder.Path = $"{parent?.Path ?? "/"}{folder.Id:D}/";
            folders.Add(folder);
            return folder;
        }

        var top = Add(null, "top");
        var middle = Add(top, "middle");
        Add(middle, "bottom");
        Add(middle, "beside");
        Add(top, "next");
        var other = Add(null, "other");
        Add(other, "under");
        media.AddRange(folders);

        var now = DateTimeOffset.UtcNow;
        List<Guid> assets = [];
        for (var index = 0; index < 7; index++)
        {
            var id = Guid.NewGuid();
            assets.Add(id);
            media.Add(new Asset { Id = id, SiteId = DefaultSite.Id, FolderId = folders[index].Id, FileName = $"{index}.png", StorageProvider = LocalFileStorage.ProviderName, StorageKey = $"{DefaultSite.Id:N}/{id:N}/original.png", MimeType = "image/png", Size = 3, Checksum = new string('a', 64), CreatedAt = now, UpdatedAt = now });
        }

        await media.SaveChangesAsync(Token);
        return (folders, assets);
    }

    private async Task<List<Guid>> InDatabaseOrderAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().AsNoTracking()
            .Where(asset => asset.SiteId == DefaultSite.Id).OrderBy(asset => asset.Id).Select(asset => asset.Id).ToListAsync(Token);
    }

    private static List<JsonNode> Lines(byte[] bytes) =>
        [.. Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)];

    private sealed class CollectedExport(IReadOnlyDictionary<string, string> options) : ITransferExport
    {
        public SiteId Site => new(DefaultSite.Id);

        public IReadOnlyDictionary<string, string> Options => options;

        public Dictionary<string, byte[]> Entries { get; } = [];

        public async Task WriteAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
        {
            using var stream = new MemoryStream();
            await write(stream, cancellationToken);
            Entries.Add(path, stream.ToArray());
        }
    }
}
