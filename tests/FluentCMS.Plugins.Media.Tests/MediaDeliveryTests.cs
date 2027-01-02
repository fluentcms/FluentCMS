using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Media;
using FluentCMS.Sites;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Media.Tests.MediaHost;
using static FluentCMS.Plugins.Media.Tests.Transforms;

namespace FluentCMS.Plugins.Media.Tests;

public sealed class MediaDeliveryTests(MediaHost media) : IClassFixture<MediaHost>
{
    private const string Delivery = "/api/delivery/v1/media";

    [Fact]
    public async Task TheDeliveryRouteReturnsTheMetadataInTheRequestLocaleWithSignedUrlsAndTheCacheHeadersOfContent()
    {
        await media.AddLocaleAsync("fr");
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var bytes = Bands(40, 20);
        var asset = await UploadAsync(admin, bytes, "bands.png");
        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset.Id:D}?locale=en", UriKind.Relative), new { title = "Bands", alt = "Four bands" }, Token)).Dispose();
        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset.Id:D}?locale=fr", UriKind.Relative), new { alt = "Quatre bandes" }, Token)).Dispose();
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/thumb", UriKind.Relative), new { width = 10 }, Token)).Dispose();

        using var response = await anonymous.GetAsync(new Uri($"{Delivery}/{asset.Id:D}?locale=fr", UriKind.Relative), Token);
        var body = await JsonAsync(response);
        var urls = body["urls"]!;
        using var original = await FetchAsync(anonymous, urls["original"]!.GetValue<string>());
        using var thumb = await FetchAsync(anonymous, urls["presets"]!["thumb"]!.GetValue<string>());
        using var again = new HttpRequestMessage(HttpMethod.Get, new Uri($"{Delivery}/{asset.Id:D}?locale=fr", UriKind.Relative));
        again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var notModified = await anonymous.SendAsync(again, Token);

        (body["locale"]!.GetValue<string>(), body["alt"]!.GetValue<string>(), body["title"]!.GetValue<string>()).ShouldBe(("fr", "Quatre bandes", "Bands"));
        (body["width"]!.GetValue<int>(), body["mimeType"]!.GetValue<string>()).ShouldBe((40, "image/png"));
        body.AsObject().Select(pair => pair.Key).ShouldNotContain("createdBy");
        body.AsObject().Select(pair => pair.Key).ShouldNotContain("siteId");
        urls["original"]!.GetValue<string>().ShouldStartWith($"/media/{asset.Id:D}/original/bands.png?v={asset.Checksum[..16]}&sig=");
        urls["template"].ShouldBeNull();
        response.Headers.ETag.ShouldNotBeNull();
        response.Headers.CacheControl!.ToString().ShouldBe("public, max-age=60, stale-while-revalidate=300");
        response.Headers.Vary.ShouldContain("X-Cms-Locale");
        (await original.Content.ReadAsByteArrayAsync(Token)).ShouldBe(bytes);
        Decode((await ImageAsync(thumb)).Bytes).Width.ShouldBe(10);
        notModified.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    // The ladder is each responsive width under the image's own, then its own, narrowest first, each signed with w and
    // f=auto; a width whose height would pass the site's limit is left out, and an empty ladder signs none.
    [Fact]
    public async Task TheDeliveryRouteSignsAWidthLadderUnderTheImagesOwnWidthWithinTheLimits()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var wide = await UploadAsync(admin, Bands(40, 20), "wide.png");
        var tall = await UploadAsync(admin, Bands(20, 40), "tall.png");
        var small = await UploadAsync(admin, Bands(8, 4), "small.png");

        JsonNode wideUrls, tallUrls, emptyLadder;
        await using (await media.ConfigureAsync(settings =>
        {
            settings.ResponsiveWidths = [30, 10, 60, 20];
            settings.MaxTransformHeight = 30;
        }))
        {
            wideUrls = (await GetAsync(anonymous, $"{Delivery}/{wide.Id:D}"))["urls"]!;
            tallUrls = (await GetAsync(anonymous, $"{Delivery}/{tall.Id:D}"))["urls"]!;
        }

        var smallDefault = (await GetAsync(anonymous, $"{Delivery}/{small.Id:D}"))["urls"]!;
        await using (await media.ConfigureAsync(settings => settings.ResponsiveWidths = []))
        {
            var again = await UploadAsync(admin, Bands(40, 20), "empty.png");
            emptyLadder = (await GetAsync(anonymous, $"{Delivery}/{again.Id:D}"))["urls"]!;
        }

        var sources = wideUrls["sources"]!.AsArray();
        sources.Select(source => source!["width"]!.GetValue<int>()).ShouldBe([10, 20, 30, 40]);
        foreach (var source in sources)
        {
            var url = source!["url"]!.GetValue<string>();
            url.ShouldStartWith($"/media/{wide.Id:D}/wide.png?");
            url.ShouldContain($"w={source["width"]!.GetValue<int>()}&");
            url.ShouldContain("f=auto");
            url.ShouldContain("&sig=");
        }

        using var twenty = await FetchAsync(anonymous, sources[1]!["url"]!.GetValue<string>());
        Decode((await ImageAsync(twenty)).Bytes).Width.ShouldBe(20);
        tallUrls["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>()).ShouldBe([10]);
        smallDefault["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>()).ShouldBe([8]);
        emptyLadder["sources"]!.AsArray().ShouldBeEmpty();
    }

    // A width the route would refuse is skipped: over maxTransformWidth, which a site may lower under the ladder and still
    // save its settings. There are no sources where w and f pass maxTransformOperations, where the recorded size passes
    // maxSourcePixels, or where the size is not recorded.
    [Fact]
    public async Task TheLadderLeavesOutWhatTheTransformRouteWouldRefuse()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var narrow = await UploadAsync(admin, Bands(40, 20), "narrow.png");
        var operations = await UploadAsync(admin, Bands(40, 20), "operations.png");
        var pixels = await UploadAsync(admin, Bands(40, 20), "pixels.png");
        var unknown = await UploadAsync(admin, Bands(40, 20), "unknown.png");
        await using (var scope = media.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().Where(asset => asset.Id == unknown.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(asset => asset.Width, (int?)null).SetProperty(asset => asset.Height, (int?)null), Token);
        }

        async Task<IEnumerable<int>> WidthsAsync(Guid id) =>
            (await GetAsync(anonymous, $"{Delivery}/{id:D}"))["urls"]!["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>());

        await using (await media.ConfigureAsync(settings =>
        {
            settings.ResponsiveWidths = [10, 20, 30];
            settings.MaxTransformWidth = 25;
        }))
        {
            (await WidthsAsync(narrow.Id)).ShouldBe([10, 20]);
        }

        await using (await media.ConfigureAsync(settings => settings.MaxTransformOperations = 1))
        {
            (await WidthsAsync(operations.Id)).ShouldBeEmpty();
        }

        await using (await media.ConfigureAsync(settings => settings.MaxSourcePixels = 40 * 20 - 1))
        {
            (await WidthsAsync(pixels.Id)).ShouldBeEmpty();
        }

        (await WidthsAsync(unknown.Id)).ShouldBeEmpty();
    }

    // The ladder is a list of widths from 1 to 16384, each given once, ten at most; maxTransformWidth does not bound it.
    [Fact]
    public async Task TheResponsiveWidthsAreAtMostTenEachOnceAndPositive()
    {
        new MediaSettings().ResponsiveWidths.ShouldBe([320, 640, 960, 1280, 1920]);
        foreach (var refused in (List<int>[])[[0], [-1], [16385], [320, 320], [.. Enumerable.Range(1, 11)]])
        {
            var error = (await Should.ThrowAsync<ValidationException>(async () =>
            {
                await using var _ = await media.ConfigureAsync(settings => settings.ResponsiveWidths = refused);
            })).Errors.ShouldHaveSingleItem();
            (error.Path, error.Code).ShouldBe(("responsiveWidths", SettingsErrorCodes.InvalidValue));
        }

        await (await media.ConfigureAsync(settings => settings.MaxTransformWidth = 1000)).DisposeAsync();
        await (await media.ConfigureAsync(settings => settings.ResponsiveWidths = [16384, 1, .. Enumerable.Range(2, 8)])).DisposeAsync();
    }

    // An upload records the frames of an animation. The route counts every frame against maxSourcePixels, so an animation
    // over it has no sources and no presets, as the route refuses them; a static image of the same size has both.
    [Fact]
    public async Task AnAnimationWhoseFramesPassTheSourceLimitHasNoSourcesOrPresets()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var preset = Unique("frames");
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/{preset}", UriKind.Relative), new { width = 10 }, Token)).Dispose();
        var animation = await UploadAsync(admin, AnimatedGif(20, 10, 4), "animation.gif");
        var still = await UploadAsync(admin, AnimatedGif(20, 10, 1), "still.gif");
        await using (var scope = media.Services.CreateAsyncScope())
        {
            var frames = await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().AsNoTracking()
                .Where(asset => asset.Id == animation.Id || asset.Id == still.Id).OrderBy(asset => asset.FileName).Select(asset => asset.Frames).ToListAsync(Token);
            frames.ShouldBe([4, 1]);
        }

        JsonNode animated, plain;
        HttpStatusCode refused;
        await using (await media.ConfigureAsync(settings =>
        {
            settings.ResponsiveWidths = [10];
            settings.MaxSourcePixels = (20 * 10 * 4) - 1;
        }))
        {
            animated = (await GetAsync(anonymous, $"{Delivery}/{animation.Id:D}"))["urls"]!;
            plain = (await GetAsync(anonymous, $"{Delivery}/{still.Id:D}"))["urls"]!;
            using var transform = await FetchAsync(anonymous, await UrlAsync(media, animation, new MediaImageOptions { Width = 10, Format = MediaImageFormat.Auto }));
            refused = transform.StatusCode;
        }

        refused.ShouldNotBe(HttpStatusCode.OK);
        animated["sources"]!.AsArray().ShouldBeEmpty();
        animated["presets"]!.AsObject().ShouldBeEmpty();
        plain["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>()).ShouldBe([10, 20]);
        plain["presets"]!.AsObject().ContainsKey(preset).ShouldBeTrue();
    }

    // A change to the media settings evicts the copies whose sources and presets it may change, through the outbox: of the
    // library of the site for the site's settings, and of every library for the instance's, which the sites inherit. A
    // change to another area evicts nothing.
    [Fact]
    public async Task AChangeToTheMediaSettingsEvictsTheCopiesOfTheLibrary()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var asset = await UploadAsync(admin, Bands(40, 20), "settings.png");

        async Task<IEnumerable<int>> WidthsAsync() =>
            (await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}"))["urls"]!["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>());

        (await WidthsAsync()).ShouldBe([40]);
        await using (await media.ConfigureAsync(settings => settings.ResponsiveWidths = [10, 20]))
        {
            await media.DrainOutboxAsync();
            (await WidthsAsync()).ShouldBe([10, 20, 40]);
        }

        await media.DrainOutboxAsync();
        (await WidthsAsync()).ShouldBe([40]);

        // The copy keeps a width the row no longer has until an eviction reaches it.
        await using (var scope = media.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().Where(row => row.Id == asset.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Width, 30).SetProperty(row => row.Height, 15), Token);
        }

        await EvictAsync("seo");
        (await WidthsAsync()).ShouldBe([40]);
        await EvictAsync(MediaSettings.Area);
        (await WidthsAsync()).ShouldBe([30]);
    }

    // Another instance that shares the output cache reads the settings from before the change until its own cache of them
    // ends, and can keep a copy made with them after the eviction, so a job evicts the same copies once more after that.
    [Fact]
    public async Task ACopyMadeWithTheOldSettingsAfterTheEvictionIsEvictedOnceMore()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var asset = await UploadAsync(admin, Bands(40, 20), "late.png");

        async Task<IEnumerable<int>> WidthsAsync() =>
            (await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}"))["urls"]!["sources"]!.AsArray().Select(source => source!["width"]!.GetValue<int>());

        await using var changed = await media.ConfigureAsync(settings => settings.ResponsiveWidths = [10]);
        await media.DrainOutboxAsync();
        (await WidthsAsync()).ShouldBe([10, 40]);

        // The copy just kept stands for the other instance's: the row changes under it.
        await using (var scope = media.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().Where(row => row.Id == asset.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Width, 30).SetProperty(row => row.Height, 15), Token);
        }

        await media.RunJobsAsync();
        (await WidthsAsync()).ShouldBe([10, 40]);

        media.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await media.RunJobsAsync();
        (await WidthsAsync()).ShouldBe([10, 30]);
    }

    // After a minute, and where the settings another instance may have read before the change last longer there, also once
    // they have expired and half a minute more, however long that is.
    [Theory]
    [InlineData(null, 60)]
    [InlineData("00:00:00", 60)]
    [InlineData("00:00:31", 60, 61)]
    [InlineData("00:10:00", 60, 630)]
    [InlineData("30.00:00:00", 60, 2_592_030)]
    public async Task TheCopiesAreEvictedAgainAfterAMinuteAndAfterTheCacheDurationOfTheHost(string? cacheDuration, params int[] seconds)
    {
        await using var media = new MediaHost();
        media.Host.Configure(cms => cms.Settings.CacheDuration = cacheDuration is null ? cms.Settings.CacheDuration : TimeSpan.Parse(cacheDuration, CultureInfo.InvariantCulture));
        await using var scope = media.Services.CreateAsyncScope();
        var message = new SettingsChangedEvent(MediaSettings.Area) { Source = new EventSource(media.Host.Time.GetUtcNow(), DefaultSite.Id, Guid.Empty, "", PrincipalKind.System, Origin.Job, "", null) };

        await ActivatorUtilities.CreateInstance<MediaSettingsEviction>(scope.ServiceProvider).HandleAsync(message, new EventDelivery(Guid.CreateVersion7(), 1), Token);

        var jobs = await scope.ServiceProvider.GetRequiredService<CmsDbContext>().Set<Job>().AsNoTracking().Where(job => job.Type == MediaSettingsEvictionJob.Type).ToListAsync(Token);
        jobs.Select(job => (int)Math.Round((job.RunAt - media.Host.Time.GetUtcNow()).TotalSeconds)).Order().ShouldBe(seconds);
    }

    // Another instance can keep a copy made with the settings from before a change until its own read of them expires, here
    // after two days. Each of two changes within that time has its eviction once it is over: the second does not put off the
    // first one's, and nothing is left to run after its own.
    [Fact]
    public async Task EachChangeWithinALongCacheDurationIsFollowedByItsOwnEvictionOnceTheDurationIsOver()
    {
        var day = TimeSpan.FromDays(1);
        await using var media = new MediaHost();
        media.Host.Configure(cms => cms.Settings.CacheDuration = 2 * day);
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var asset = await UploadAsync(admin, Bands(40, 20), "long.png");

        async Task<int> WidthAsync() =>
            (await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}"))["urls"]!["sources"]!.AsArray().Max(source => source!["width"]!.GetValue<int>());

        // The copy kept before the row changes under it stands for the one that the other instance makes.
        async Task KeepStaleCopyAsync(int width)
        {
            await WidthAsync();
            await using var scope = media.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PluginDbContext<MediaPlugin>>().Set<Asset>().Where(row => row.Id == asset.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Width, width).SetProperty(row => row.Height, width / 2), Token);
        }

        async Task<int> RunEvictionsAfterAsync(TimeSpan time)
        {
            media.Host.Time.Advance(time);
            await media.RunJobsAsync();
            return await WidthAsync();
        }

        await using var first = await media.ConfigureAsync(settings => settings.ResponsiveWidths = [10]);
        await media.DrainOutboxAsync();
        await RunEvictionsAfterAsync(day);
        await using var second = await media.ConfigureAsync(settings => settings.ResponsiveWidths = [20]);
        await media.DrainOutboxAsync();
        await RunEvictionsAfterAsync(TimeSpan.FromMinutes(1));

        await KeepStaleCopyAsync(30);
        (await RunEvictionsAfterAsync(day - TimeSpan.FromMinutes(1))).ShouldBe(40);
        (await RunEvictionsAfterAsync(MediaSettingsEvictionJob.Margin)).ShouldBe(30);

        await KeepStaleCopyAsync(24);
        (await RunEvictionsAfterAsync(day - MediaSettingsEvictionJob.Margin)).ShouldBe(30);
        (await RunEvictionsAfterAsync(MediaSettingsEvictionJob.Margin)).ShouldBe(24);

        await using var scope = media.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<CmsDbContext>().Set<Job>().CountAsync(job => job.Type == MediaSettingsEvictionJob.Type && job.CompletedAt == null, Token)).ShouldBe(0);
    }

    // The handler as the outbox runs it, for a change of the instance's settings in the area given.
    private async Task EvictAsync(string area)
    {
        await using var scope = media.Services.CreateAsyncScope();
        var operation = new OperationContext(Principal.System, Origin.Job, new SiteId(DefaultSite.Id), "", null, Guid.NewGuid().ToString("N"), media.Host.Time.GetUtcNow());
        var message = new SettingsChangedEvent(area) { Source = EventSource.From(operation) with { SiteId = Guid.Empty } };
        await ActivatorUtilities.CreateInstance<MediaSettingsEviction>(scope.ServiceProvider).HandleAsync(message, new EventDelivery(Guid.CreateVersion7(), 1), Token);
    }

    [Fact]
    public async Task AnUpdateOfTheAssetEvictsTheCachedResponseAndAPresetChangeEvictsItAtOnce()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var asset = await UploadAsync(admin, Bands(8, 8), "bands.png");

        var first = await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}");
        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset.Id:D}", UriKind.Relative), new { title = "Changed" }, Token)).Dispose();
        var cached = await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}");
        await media.DrainOutboxAsync();
        var evicted = await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}");
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/hero", UriKind.Relative), new { width = 4 }, Token)).Dispose();
        var withPreset = await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}");

        first["title"].ShouldBeNull();
        cached["title"].ShouldBeNull();
        evicted["title"]!.GetValue<string>().ShouldBe("Changed");
        evicted["urls"]!["presets"]!.AsObject().ContainsKey("hero").ShouldBeFalse();
        withPreset["urls"]!["presets"]!["hero"]!.GetValue<string>().ShouldContain("preset=hero");
    }

    // Only a managing principal holds a permission other than reading content (4.8), so an anonymous caller or a Delivery
    // key never reads a private asset, whatever its role grants.
    [Fact]
    public async Task WithTheOutputCacheOffNothingIsEvicted()
    {
        await using var media = new MediaHost();
        media.Host.WithServices(services => services.PostConfigure<DeliveryCacheControl>(options => options.OutputCache = false));
        using var admin = await media.AdminAsync();
        var before = await EvictionsAsync(media, admin);
        var asset = await UploadAsync(admin, Bands(8, 8), "bands.png");

        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset.Id:D}", UriKind.Relative), new { title = "Changed" }, Token)).Dispose();
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/hero", UriKind.Relative), new { width = 4 }, Token)).Dispose();

        (await EvictionsAsync(media, admin)).Except(before).ShouldBeEmpty();
    }

    // With the output cache off a CDN still holds what the header tagged, so each eviction is still raised, with those tags.
    [Fact]
    public async Task TheTagHeaderCarriesTheTagsThatTheEvictionsName()
    {
        await using var media = new MediaHost();
        media.Host.WithServices(services => services.PostConfigure<DeliveryCacheControl>(options =>
        {
            options.OutputCache = false;
            options.CacheTagHeader = "Cache-Tag";
        }));
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var before = await EvictionsAsync(media, admin);
        var asset = await UploadAsync(admin, Bands(8, 8), "bands.png");

        using var response = await anonymous.GetAsync(new Uri($"{Delivery}/{asset.Id:D}", UriKind.Relative), Token);
        var sent = response.Headers.GetValues("Cache-Tag").ShouldHaveSingleItem().Split(',');
        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset.Id:D}", UriKind.Relative), new { title = "Changed" }, Token)).Dispose();
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/hero", UriKind.Relative), new { width = 4 }, Token)).Dispose();
        var evicted = (await EvictionsAsync(media, admin)).Except(before).Select(row => row.Tags).ToList();

        sent.ShouldBe([$"site:{DefaultSite.Id:D}", $"media:{asset.Id:D}", $"media-presets:{DefaultSite.Id:D}"], ignoreOrder: true);

        // A preset's twice: before its answer and from the outbox.
        evicted.ShouldBe([$"media:{asset.Id:D}", $"media-presets:{DefaultSite.Id:D}", $"media-presets:{DefaultSite.Id:D}"], ignoreOrder: true);
    }

    [Fact]
    public async Task APrivateAssetIsHiddenFromACallerWhoCannotReadItsFolderAndHasNoUrls()
    {
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var team = await FolderAsync(admin, "team");
        var other = await FolderAsync(admin, "other");
        var asset = Id((await UploadedAsync(admin, team, ("plan.pdf", Files.Pdf()))).Single()!);
        (await admin.PatchAsJsonAsync(new Uri($"{Root}/{asset:D}", UriKind.Relative), new { isPrivate = true }, Token)).Dispose();
        object teamGrant = new { permission = "media.read", constraints = new { resources = new[] { team.ToString("D") } } };
        using var member = await media.ClientWithAsync(admin, teamGrant);
        using var outsider = await media.ClientWithAsync(admin, new { permission = "media.read", constraints = new { resources = new[] { other.ToString("D") } } });
        using var deliveryKey = await DeliveryClientWithAsync(media, admin, teamGrant);

        using var hidden = await anonymous.GetAsync(new Uri($"{Delivery}/{asset:D}", UriKind.Relative), Token);
        using var refused = await outsider.GetAsync(new Uri($"{Delivery}/{asset:D}", UriKind.Relative), Token);
        using var byKey = await deliveryKey.GetAsync(new Uri($"{Delivery}/{asset:D}", UriKind.Relative), Token);
        using var shown = await member.GetAsync(new Uri($"{Delivery}/{asset:D}", UriKind.Relative), Token);
        var body = await JsonAsync(shown);

        hidden.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(hidden)).ShouldBe(MediaErrorCodes.AssetNotFound);
        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        byKey.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        body["isPrivate"]!.GetValue<bool>().ShouldBeTrue();
        body["urls"].ShouldBeNull();
        shown.Headers.CacheControl!.Private.ShouldBeTrue();
    }

    [Fact]
    public async Task WhereUnsignedUrlsAreServedAnImageHasATemplate()
    {
        await using var media = new MediaHost();
        media.Host.WithServices(services => services.PostConfigure<MediaOptions>(options => options.RequireSignedUrls = false));
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var image = await UploadAsync(admin, Bands(8, 8), "bands.png");
        var pdf = Id((await UploadedAsync(admin, null, ("plan.pdf", Files.Pdf()))).Single()!);

        var template = (await GetAsync(anonymous, $"{Delivery}/{image.Id:D}"))["urls"]!["template"]!.GetValue<string>();
        using var filled = await FetchAsync(anonymous, template.Replace("{w}", "4", StringComparison.Ordinal).Replace("&h={h}&fit={fit}&q={q}&f={f}", "", StringComparison.Ordinal));

        template.ShouldBe($"/media/{image.Id:D}/bands.png?w={{w}}&h={{h}}&fit={{fit}}&q={{q}}&f={{f}}&v={image.Checksum[..16]}");
        Decode((await ImageAsync(filled)).Bytes).Width.ShouldBe(4);
        (await GetAsync(anonymous, $"{Delivery}/{pdf:D}"))["urls"]!["template"].ShouldBeNull();

        // The route refuses an image over maxSourcePixels, so it has none.
        var large = await UploadAsync(admin, Bands(16, 8), "large.png");
        await using var limits = await media.ConfigureAsync(settings => settings.MaxSourcePixels = (16 * 8) - 1);
        (await GetAsync(anonymous, $"{Delivery}/{large.Id:D}"))["urls"]!["template"].ShouldBeNull();
    }

    [Fact]
    public async Task AReplaceChangesEveryDeliveryUrlOfTheAssetSoNoCacheServesTheOldFile()
    {
        await using var media = new MediaHost();
        media.Host.WithServices(services => services.PostConfigure<MediaOptions>(options => options.RequireSignedUrls = false));
        using var admin = await media.AdminAsync();
        using var anonymous = media.Host.CreateClient();
        var asset = await UploadAsync(admin, Bands(8, 8), "bands.png");
        (await admin.PutAsJsonAsync(new Uri($"{Root}/presets/thumb", UriKind.Relative), new { width = 4 }, Token)).Dispose();
        var before = (await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}"))["urls"]!;

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Bands(16, 8));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", "bands.png");
        using var replace = await admin.PostAsync(new Uri($"{Root}/{asset.Id:D}/replace", UriKind.Relative), form, Token);
        var version = (await JsonAsync(replace))["checksum"]!.GetValue<string>()[..16];
        await media.DrainOutboxAsync();
        var after = (await GetAsync(anonymous, $"{Delivery}/{asset.Id:D}"))["urls"]!;
        using var original = await FetchAsync(anonymous, after["original"]!.GetValue<string>());
        using var thumb = await FetchAsync(anonymous, after["presets"]!["thumb"]!.GetValue<string>());

        foreach (var url in new[] { after["original"]!, after["presets"]!["thumb"]!, after["template"]! }.Select(url => url.GetValue<string>()))
        {
            url.ShouldContain($"v={version}");
        }

        after["original"]!.GetValue<string>().ShouldNotBe(before["original"]!.GetValue<string>());
        after["presets"]!["thumb"]!.GetValue<string>().ShouldNotBe(before["presets"]!["thumb"]!.GetValue<string>());
        after["template"]!.GetValue<string>().ShouldNotBe(before["template"]!.GetValue<string>());
        original.StatusCode.ShouldBe(HttpStatusCode.OK);
        Decode((await ImageAsync(thumb)).Bytes).Width.ShouldBe(4);
    }

    // The evictions recorded once the outbox is drained. The start evicts the site first, since it gives the built-in roles
    // the plugin's default grants (4.8), so a test counts the rows its own writes add.
    private static async Task<List<(string Id, string Tags)>> EvictionsAsync(MediaHost media, HttpClient admin)
    {
        await media.DrainOutboxAsync();
        return [.. (await GetAsync(admin, "/api/management/v1/activity?action=cache.invalidated"))["items"]!.AsArray()
            .Select(row => (row!["id"]!.GetValue<string>(), row["details"]!["tags"]!.GetValue<string>()))];
    }

    private static async Task<HttpClient> DeliveryClientWithAsync(MediaHost media, HttpClient admin, params object[] grants)
    {
        var name = "role-" + Guid.NewGuid().ToString("N");
        using var role = await admin.PostAsJsonAsync(new Uri("/api/management/v1/roles", UriKind.Relative), new { name, grants }, Token);
        role.StatusCode.ShouldBe(HttpStatusCode.Created, await role.Content.ReadAsStringAsync(Token));
        return media.Host.AsKey(await media.Host.CreateApiKeyAsync(ApiKeyClass.Delivery, name, cancellationToken: Token));
    }
}
