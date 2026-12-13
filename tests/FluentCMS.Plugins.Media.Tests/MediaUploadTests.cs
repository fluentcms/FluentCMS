using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Media;
using FluentCMS.Settings;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Media.Tests.MediaHost;

namespace FluentCMS.Plugins.Media.Tests;

public sealed class MediaUploadTests(MediaHost media) : IClassFixture<MediaHost>
{
    [Fact]
    public async Task AJpegAPngAndAPdfBecomeThreeAssetsWhoseBytesTheLocalStorageHolds()
    {
        using var client = await media.AdminAsync();
        var jpeg = Files.Jpeg(640, 480);
        var png = Files.Png(32, 16);
        var pdf = Files.Pdf();
        var files = StoredFiles();

        var items = await UploadedAsync(client, null, ("photo.jpg", jpeg), ("C:\\Users\\me\\icon.png", png), ("report.pdf", pdf));

        items.Count.ShouldBe(3);
        Describe(items[0]!).ShouldBe(("photo.jpg", "image/jpeg", jpeg.LongLength, Sha256(jpeg), 640, 480));
        Describe(items[1]!).ShouldBe(("icon.png", "image/png", png.LongLength, Sha256(png), 32, 16));
        Describe(items[2]!).ShouldBe(("report.pdf", "application/pdf", pdf.LongLength, Sha256(pdf), (int?)null, (int?)null));

        await using var scope = media.Services.CreateAsyncScope();
        var ids = items.Select(item => Id(item!)).ToList();
        var assets = await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().AsNoTracking().Where(asset => ids.Contains(asset.Id)).ToListAsync(Token);
        var storage = scope.ServiceProvider.GetRequiredService<IFileStorage>().ShouldBeOfType<LocalFileStorage>();
        List<string> stored = [];
        foreach (var asset in assets)
        {
            asset.StorageProvider.ShouldBe("local");
            await using var stream = (await storage.OpenReadAsync(asset.StorageKey, Token)).ShouldNotBeNull();
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, Token);
            stored.Add(Sha256(copy.ToArray()));
        }

        stored.ShouldBe([Sha256(jpeg), Sha256(png), Sha256(pdf)], ignoreOrder: true);
        assets.ShouldAllBe(asset => asset.StorageKey.StartsWith(asset.SiteId.ToString("N") + "/", StringComparison.Ordinal));
        StoredFiles().Except(files).Count().ShouldBe(3);
    }

    [Fact]
    public async Task TheSizeOfGifAndWebPImagesIsReadFromTheirHeaders()
    {
        using var client = await media.AdminAsync();

        var items = await UploadedAsync(client, null, ("a.gif", Files.Gif(7, 9)), ("b.webp", Files.WebPExtended(300, 200)));

        (items[0]!["width"]!.GetValue<int>(), items[0]!["height"]!.GetValue<int>()).ShouldBe((7, 9));
        (items[1]!["mimeType"]!.GetValue<string>(), items[1]!["width"]!.GetValue<int>(), items[1]!["height"]!.GetValue<int>()).ShouldBe(("image/webp", 300, 200));
    }

    [Fact]
    public async Task BytesOfNoAllowedTypeAreRefusedWhateverTheNameAndNothingIsStored()
    {
        using var client = await media.AdminAsync();
        var total = (await GetAsync(client, Root))["total"]!.GetValue<long>();
        var files = StoredFiles();

        using var executable = await UploadAsync(client, null, ("holiday.jpg", Files.WindowsExecutable()));
        using var shebang = await UploadAsync(client, null, ("run.png", Encoding.ASCII.GetBytes("#!/bin/sh\nrm -rf /\n")));
        using var named = await UploadAsync(client, null, ("setup.exe", Files.Png(1, 1)));
        using var text = await UploadAsync(client, null, ("notes.jpg", Encoding.UTF8.GetBytes("just some text")));
        using var mixed = await UploadAsync(client, null, ("good.png", Files.Png(1, 1)), ("bad.jpg", Files.WindowsExecutable()));

        executable.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await CodeAsync(executable)).ShouldBe(MediaErrorCodes.Executable);
        (await CodeAsync(shebang)).ShouldBe(MediaErrorCodes.Executable);
        (await CodeAsync(named)).ShouldBe(MediaErrorCodes.Executable);
        text.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await CodeAsync(text)).ShouldBe(MediaErrorCodes.TypeNotAllowed);
        (await CodeAsync(mixed)).ShouldBe(MediaErrorCodes.Executable);
        (await GetAsync(client, Root))["total"]!.GetValue<long>().ShouldBe(total);
        StoredFiles().ShouldBe(files, ignoreOrder: true);
    }

    [Fact]
    public async Task AFileOverTheLimitAndATypeOffTheSitesListAreRefused()
    {
        using var client = await media.AdminAsync();
        await using var limits = await media.ConfigureAsync(settings =>
        {
            settings.MaxFileSize = 100;
            settings.AllowedTypes = ["image/png"];
        });

        using var large = await UploadAsync(client, null, ("big.png", [.. Files.Png(1, 1), .. new byte[200]]));
        using var refused = await UploadAsync(client, null, ("doc.pdf", Files.Pdf()));
        using var allowed = await UploadAsync(client, null, ("small.png", Files.Png(1, 1)));

        large.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(large)).ShouldBe(MediaErrorCodes.TooLarge);
        (await CodeAsync(refused)).ShouldBe(MediaErrorCodes.TypeNotAllowed);
        allowed.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task TheFilesOfARequestTogetherAreHeldToTheRequestLimit()
    {
        using var client = await media.AdminAsync();
        var png = Files.Png(1, 1);
        await using var limit = await media.ConfigureAsync(settings => settings.MaxRequestSize = png.Length * 2);

        using var refused = await UploadAsync(client, null, ("a.png", png), ("b.png", png), ("c.png", png));
        using var accepted = await UploadAsync(client, null, ("a.png", png), ("b.png", png));

        (await CodeAsync(refused)).ShouldBe(MediaErrorCodes.TooLarge);
        accepted.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task AnSvgWithAScriptIsRefusedByDefaultAndSanitisedWhenTheSettingsSaySo()
    {
        using var client = await media.AdminAsync();
        var svg = Files.Svg("""<script>alert(1)</script><rect width="5" height="5" onclick="alert(2)"/><a xlink:href="javascript:alert(3)"><circle r="1"/></a><foreignObject><div xmlns="http://www.w3.org/1999/xhtml">x</div></foreignObject>""");
        var svgs = StoredFiles("*.svg");

        using var refused = await UploadAsync(client, null, ("logo.svg", svg));
        await using var sanitised = await media.ConfigureAsync(settings => settings.Svg = SvgHandling.Sanitize);
        var stored = (await UploadedAsync(client, null, ("logo.svg", svg))).Single()!;

        refused.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await CodeAsync(refused)).ShouldBe(MediaErrorCodes.SvgRefused);
        stored["mimeType"]!.GetValue<string>().ShouldBe("image/svg+xml");
        var file = StoredFiles("*.svg").Except(svgs).ShouldHaveSingleItem();
        var text = await File.ReadAllTextAsync(file, Token);
        text.ShouldContain("<rect");
        text.ShouldContain("<circle");
        text.ShouldNotContain("script", Case.Insensitive);
        text.ShouldNotContain("onclick");
        text.ShouldNotContain("foreignObject");
        stored["size"]!.GetValue<long>().ShouldBe(new FileInfo(file).Length);
        stored["checksum"]!.GetValue<string>().ShouldBe(Sha256(await File.ReadAllBytesAsync(file, Token)));
    }

    // A file that may be an SVG is held to the SVG limit before it is parsed, whether the site sanitises SVGs or refuses them.
    [Fact]
    public async Task AnSvgOverTheSvgLimitIsRefusedAsTooLargeAndOneAtItIsStored()
    {
        using var client = await media.AdminAsync();
        var svg = Files.Svg("""<rect width="5" height="5"/>""");
        await using var limit = await media.ConfigureAsync(settings =>
        {
            settings.Svg = SvgHandling.Sanitize;
            settings.MaxSvgFileSize = svg.Length;
        });

        using var over = await UploadAsync(client, null, ("logo.svg", [.. svg, (byte)' ']));
        using var at = await UploadAsync(client, null, ("logo.svg", svg));

        over.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        var problem = JsonNode.Parse(await over.Content.ReadAsStringAsync(Token))!;
        problem["code"]!.GetValue<string>().ShouldBe(MediaErrorCodes.TooLarge);
        problem["detail"]!.GetValue<string>().ShouldBe($"The file 'logo.svg' is over the limit of {svg.Length} bytes an SVG.");
        at.StatusCode.ShouldBe(HttpStatusCode.Created);

        await using var refuse = await media.ConfigureAsync(settings => settings.Svg = SvgHandling.Refuse);
        using var refused = await UploadAsync(client, null, ("logo.svg", [.. svg, (byte)' ']));
        (await CodeAsync(refused)).ShouldBe(MediaErrorCodes.TooLarge);
    }

    // A request aborted while a file is read, or at the save once every file is written, saves no row and leaves no file.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledUploadLeavesNoFileAndNoRow(bool atSave)
    {
        using var cancel = new CancellationTokenSource();
        await using var host = new MediaHost();
        var written = 0;
        var save = new CancellingSave(cancel, () => written = Directory.GetFiles(host.StorageRoot, "*", SearchOption.AllDirectories).Length);
        host.Host.Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<MediaPlugin>>(options => options.AddInterceptors(save)));
        var admin = host.Host.As(await host.Host.CreateUserAsync(BuiltInRoles.SuperAdminName, cancellationToken: Token));
        await using var sanitised = await host.ConfigureAsync(settings => settings.Svg = SvgHandling.Sanitize);
        var svg = Files.Svg("""<rect width="5" height="5"/>""");
        save.Armed = atSave;

        await Should.ThrowAsync<OperationCanceledException>(admin.RunAsync<IMediaService, IReadOnlyList<MediaAsset>>(service => service.UploadAsync(
            new MediaUpload(null, [new MediaUploadFile("photo.png", new MemoryStream(Files.Png(2, 2))), new MediaUploadFile("logo.svg", atSave ? new MemoryStream(svg) : new CancellingStream(svg, cancel))]),
            cancel.Token)));

        cancel.IsCancellationRequested.ShouldBeTrue();
        if (atSave)
        {
            // Both files were stored before the save was cancelled, so finding none below shows they were removed.
            written.ShouldBe(2);
        }

        Directory.GetFiles(host.StorageRoot, "*", SearchOption.AllDirectories).ShouldBeEmpty();
        await using var scope = host.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().CountAsync(Token)).ShouldBe(0);
    }

    // The SVG limit is 1 MB unless a site sets another, from 1 byte up.
    [Fact]
    public async Task TheSvgLimitIsOneMegabyteByDefaultAndFromOneByteUp()
    {
        var site = await MediaLibraryTesting.CreateSiteAsync(media);

        (await SiteSettingsAsync(site)).MaxSvgFileSize.ShouldBe(1024 * 1024);
        new MediaSettings().MaxSvgFileSize.ShouldBe(1024 * 1024);
        foreach (var refused in (long[])[0, -1, long.MinValue])
        {
            var error = (await Should.ThrowAsync<ValidationException>(() => SetSiteSettingsAsync(site, settings => settings.MaxSvgFileSize = refused))).Errors.ShouldHaveSingleItem();
            (error.Path, error.Code).ShouldBe(("maxSvgFileSize", SettingsErrorCodes.InvalidValue));
        }

        foreach (var taken in (long[])[1, long.MaxValue])
        {
            await SetSiteSettingsAsync(site, settings => settings.MaxSvgFileSize = taken);
            (await SiteSettingsAsync(site)).MaxSvgFileSize.ShouldBe(taken);
        }
    }

    // A document stored before the setting was added has no maxSvgFileSize, so the site's SVGs are held to 1 MB.
    [Fact]
    public async Task AStoredSettingsDocumentWithoutTheSvgLimitHoldsSvgsToOneMegabyte()
    {
        var site = await MediaLibraryTesting.CreateSiteAsync(media);
        using var client = await MediaLibraryTesting.InSiteAsync(media, site);
        await SetSiteSettingsAsync(site, settings =>
        {
            settings.Svg = SvgHandling.Sanitize;
            settings.MaxSvgFileSize = 5;
        });
        await using (var scope = media.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<SystemDbContext>();
            var row = await database.Set<SettingRow>().SingleAsync(row => row.Key == "media" && row.SiteId == site, Token);
            var document = JsonNode.Parse(row.Json)!.AsObject();
            document.Remove("maxSvgFileSize").ShouldBeTrue();
            row.Json = document.ToJsonString();
            await database.SaveChangesAsync(Token);
        }

        var empty = Files.Svg("""<rect width="5" height="5"/>""");
        var svg = Files.Svg("""<rect width="5" height="5"/>""" + new string(' ', (1024 * 1024) - empty.Length));

        var read = await SiteSettingsAsync(site);
        using var over = await UploadAsync(client, null, ("logo.svg", [.. svg, (byte)' ']));
        using var at = await UploadAsync(client, null, ("logo.svg", svg));

        (read.Svg, read.MaxSvgFileSize).ShouldBe((SvgHandling.Sanitize, 1024L * 1024));
        over.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(over)).ShouldBe(MediaErrorCodes.TooLarge);
        at.StatusCode.ShouldBe(HttpStatusCode.Created, await at.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AnUploadNeedsFilesAndAFolderOfTheSite()
    {
        using var client = await media.AdminAsync();

        using var none = await client.PostAsync(new Uri(Root, UriKind.Relative), new MultipartFormDataContent { { new StringContent("x"), "title" } }, Token);
        using var missing = await UploadAsync(client, Guid.CreateVersion7(), ("a.png", Files.Png(1, 1)));

        none.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(missing)).ShouldBe(MediaErrorCodes.FolderNotFound);
    }

    private static (string, string, long, string, int?, int?) Describe(System.Text.Json.Nodes.JsonNode item) => (
        item["fileName"]!.GetValue<string>(),
        item["mimeType"]!.GetValue<string>(),
        item["size"]!.GetValue<long>(),
        item["checksum"]!.GetValue<string>(),
        item["width"]?.GetValue<int>(),
        item["height"]?.GetValue<int>());

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private List<string> StoredFiles(string pattern = "*") => [.. Directory.EnumerateFiles(media.StorageRoot, pattern, SearchOption.AllDirectories)];

    private async Task<MediaSettings> SiteSettingsAsync(Guid site)
    {
        await using var scope = media.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISettings<MediaSettings>>().GetAsync(new SiteId(site), Token);
    }

    private async Task SetSiteSettingsAsync(Guid site, Action<MediaSettings> change)
    {
        await using var scope = media.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using (SystemOperation.Begin(services.GetRequiredService<IOperationContextAccessor>(), services.GetRequiredService<TimeProvider>(), Origin.Seed, new SiteId(site)))
        {
            var settings = services.GetRequiredService<ISettings<MediaSettings>>();
            var current = await settings.GetAsync(new SiteId(site), Token);
            change(current);
            await settings.SetAsync(new SiteId(site), current, Token);
        }
    }

    // Cancels the token at the read of the file, as an aborted request does.
    private sealed class CancellingStream(byte[] bytes, CancellationTokenSource source) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            source.Cancel();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            source.Cancel();
            return base.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            source.Cancel();
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            source.Cancel();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    // When armed, the save of new assets runs the action, then cancels the token it was given, as an aborted request does.
    private sealed class CancellingSave(CancellationTokenSource source, Action before) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context!.ChangeTracker.Entries<Asset>().Any(entry => entry.State == EntityState.Added))
            {
                Armed = false;
                before();
                source.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
