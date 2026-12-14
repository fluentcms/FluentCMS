using System.Data.Common;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Core.Sites;
using FluentCMS.Sites;
using FluentCMS.Transfer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Media.Tests.MediaHost;

namespace FluentCMS.Plugins.Media.Tests;

// The export reads the library in pages, projected to the columns of its lines, and writes each page as it reads it, so
// that what it holds at once is a page, however large the library (#4058).
public sealed class MediaExportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheExportReadsFoldersAndAssetsInPagesAndWritesEveryOneOnce(bool withFiles)
    {
        var reads = new LibraryReads();
        await using var host = new MediaHost();
        host.Host.Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<MediaPlugin>>(options => options.AddInterceptors(reads)));
        using var admin = await host.AdminAsync();
        var top = await FolderAsync(admin, "top");
        var middle = await FolderAsync(admin, "middle", top);
        var bottom = await FolderAsync(admin, "bottom", middle);
        var side = await FolderAsync(admin, "side");
        List<Guid> assets = [];
        for (var index = 0; index < 5; index++)
        {
            assets.Add(Id((await UploadedAsync(admin, index % 2 == 0 ? bottom : null, ($"{index}.png", Files.Png(index + 1, 1)))).Single()!));
        }

        var export = new CollectedExport(withFiles ? new Dictionary<string, string> { [MediaTransfer.FilesOption] = "true" } : []);
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var transfer = ActivatorUtilities.CreateInstance<MediaTransfer>(scope.ServiceProvider);
            transfer.PageSize = 2;
            reads.Watching = true;
            await transfer.ExportAsync(export, Token);
            reads.Watching = false;
        }

        var folders = Lines(export.Entries["folders.jsonl"]).Select(line => Id(line)).ToList();
        folders.ShouldBe([top, middle, bottom, side], ignoreOrder: true);
        folders.IndexOf(top).ShouldBeLessThan(folders.IndexOf(middle));
        folders.IndexOf(middle).ShouldBeLessThan(folders.IndexOf(bottom));
        var lines = Lines(export.Entries["assets.jsonl"]);
        lines.Select(line => Id(line)).ShouldBe(assets, ignoreOrder: true);
        lines.Select(line => line["file"]?.GetValue<string>()).ShouldAllBe(file => withFiles ? file != null && export.Entries.ContainsKey(file) : file == null);
        export.Entries.Keys.Count(key => key.StartsWith("files/", StringComparison.Ordinal)).ShouldBe(withFiles ? assets.Count : 0);

        // Four folders in pages of two, and five assets in pages of two, read once for the files and once for the lines.
        reads.Folders.ShouldBe(3);
        reads.Assets.ShouldBe(withFiles ? 6 : 3);
        reads.Whole.ShouldBe(0);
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

    // The queries of the library's folders and assets while Watching, and those that read an asset's columns that no line
    // needs, as a read of the whole row does.
    private sealed class LibraryReads : DbCommandInterceptor
    {
        public bool Watching { get; set; }

        public int Folders { get; private set; }

        public int Assets { get; private set; }

        public int Whole { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var text = command.CommandText;
            if (Watching && text.Contains(MediaModel.FolderTable, StringComparison.Ordinal))
            {
                Folders++;
            }
            else if (Watching && text.Contains(MediaModel.AssetTable, StringComparison.Ordinal))
            {
                Assets++;
                Whole += text.Contains("owns_file", StringComparison.Ordinal) ? 1 : 0;
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
