using System.Security.Cryptography;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Media;
using FluentCMS.Settings;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Media;

internal sealed class MediaPermissions : IPermissionProvider
{
    public const string Read = "media.read";
    public const string Upload = "media.upload";
    public const string Update = "media.update";
    public const string Delete = "media.delete";
    public const string ManageFolders = "media.folders.manage";
    public const string ManagePresets = "media.presets.manage";

    public IEnumerable<Permission> GetPermissions() =>
    [
        new Permission(Read, "List and read the assets and folders of a site. A grant limited to folders reaches those and their subfolders.") { DefaultRoles = [BuiltInRole.Editor, BuiltInRole.Author] },
        new Permission(Upload, "Upload assets into the folders of a site.") { DefaultRoles = [BuiltInRole.Editor, BuiltInRole.Author] },
        new Permission(Update, "Change the metadata of assets, replace their files and move them between folders.") { DefaultRoles = [BuiltInRole.Editor] },
        new Permission(Delete, "Delete assets."),
        new Permission(ManageFolders, "Create, rename, move and delete folders."),
        new Permission(ManagePresets, "Create, change and delete the image presets of a site. A grant limited to folders gives none of it."),
    ];
}

// The media of the site of the current operation, which is the library of the default site when the sites share one
// (MediaLibraries). Each call checks its permission with IPermissionChecker in the site of the operation. A grant limited
// to folders reaches them and their subfolders (ADR 0004), and an asset or folder outside what the caller reaches is not
// found; the root is reached only by a grant with no folder limit, and the presets of the site only by such a grant of
// media.presets.manage. Uploads are read to a temporary file, where their type, size, checksum and image size are found,
// and only when every file of a request passes are they written to the storage, then recorded; a file written for a
// request that fails is deleted again. A replace writes its file under a key of its own, so that the old file serves until
// the row names the new one; the old file and the variants are deleted after, when the instance wrote the old file, and only
// the variant rows go when a line of an import named it (ReplacedFiles). New files go to the storage in the slot.
internal sealed class MediaService(
    PluginDbContext<MediaPlugin> database,
    IPermissionChecker permissions,
    IOperationContextAccessor operations,
    MediaLibraries libraries,
    ISettings<MediaSettings> settings,
    MediaStorage storages,
    IEventBus events,
    IOptions<MediaOptions> options,
    IImageProcessor processor,
    MediaSigning signing,
    IContentReferences references,
    MediaCache cache,
    MediaTransforms transforms,
    TimeProvider time,
    ILogger<MediaService> logger) : IMediaService
{
    // The target type of an asset in cms_reference.
    public const string ReferenceTarget = "media";

    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 256;
    public const int AltMaxLength = 1000;
    public const int CaptionMaxLength = 2000;
    public const int MaxTags = 50;
    public const int TagMaxLength = 64;
    internal const string NulProblem = "holds the character U+0000, which no text can hold";

    internal static readonly string FolderNameRule = $"A folder needs a name of at most {MediaModel.FolderNameMaxLength} characters, without slashes or control characters.";
    internal static readonly string TagRule = $"A tag has from 1 to {TagMaxLength} characters, without quotes, backslashes or control characters.";

    public async Task<IReadOnlyList<MediaAsset>> UploadAsync(MediaUpload upload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);

        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Upload, site, library, cancellationToken);
        if (upload.FolderId is { } folderId)
        {
            await FindFolderAsync(library, folderId, reach, tracked: false, cancellationToken);
        }
        else if (!reach.IsAll)
        {
            throw new PermissionDeniedException(MediaPermissions.Upload, site);
        }

        var rules = await settings.GetAsync(site, cancellationToken);
        var files = upload.Files ?? [];
        if (files.Count == 0 || files.Count > rules.MaxFilesPerRequest)
        {
            throw Invalid("files", $"An upload has from 1 to {rules.MaxFilesPerRequest} files.");
        }

        var requestLimit = Math.Min(rules.MaxRequestSize, options.Value.MaxRequestBodySize);
        List<Upload> prepared = [];
        List<string> written = [];
        try
        {
            long total = 0;
            for (var index = 0; index < files.Count; index++)
            {
                var file = await PrepareAsync(files[index], index, rules, requestLimit - total, cancellationToken);
                prepared.Add(file);
                total += file.Size;
            }

            var actor = Operation().AuditPrincipal.Id;
            var now = time.GetUtcNow();
            List<Asset> assets = [];
            foreach (var file in prepared)
            {
                var id = Guid.CreateVersion7();
                var key = $"{library.Value:N}/{id:N}/original{file.Type.Extension}";
                file.Content.Position = 0;
                await storages.Current.WriteAsync(key, file.Content, cancellationToken);
                written.Add(key);
                assets.Add(new Asset
                {
                    Id = id,
                    SiteId = library.Value,
                    FolderId = upload.FolderId,
                    FileName = file.FileName,
                    StorageProvider = storages.Current.Name,
                    StorageKey = key,
                    OwnsFile = true,
                    MimeType = file.Type.MimeType,
                    Size = file.Size,
                    Checksum = file.Checksum,
                    Width = file.Dimensions?.Width,
                    Height = file.Dimensions?.Height,
                    Frames = file.Dimensions?.Frames,
                    CreatedAt = now,
                    CreatedBy = actor,
                    UpdatedAt = now,
                    UpdatedBy = actor,
                });
            }

            database.AddRange(assets);
            await SaveHeldAsync(database, library.Value, upload.FolderId, cancellationToken);
            written.Clear();

            foreach (var asset in assets)
            {
                await events.PublishAsync(new MediaAssetUploadedEvent(asset.Id, asset.FolderId, asset.FileName, asset.MimeType, asset.Size), cancellationToken);
            }

            var locale = Operation().Locale;
            return [.. assets.Select(asset => Info(asset, locale))];
        }
        finally
        {
            foreach (var file in prepared)
            {
                await file.Content.DisposeAsync();
            }

            foreach (var key in written)
            {
                await ForgetAsync(key);
            }
        }
    }

    public async Task<MediaAsset> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        Info(await ReadAsync(id, cancellationToken), Operation().Locale);

    // GET /api/management/v1/media/{id}: the asset with the URLs of the media library and the picker.
    internal async Task<ManagedAsset> GetWithUrlsAsync(Guid id, CancellationToken cancellationToken = default) =>
        (await ManagedAsync([await ReadAsync(id, cancellationToken)], cancellationToken))[0];

    public async Task<PagedResult<MediaAsset>> ListAsync(MediaQuery query, CancellationToken cancellationToken = default)
    {
        var (rows, total) = await PageAsync(query, cancellationToken);
        var locale = Operation().Locale;
        return new PagedResult<MediaAsset>([.. rows.Select(asset => Info(asset, locale))], total, query.Page, query.PageSize, null);
    }

    // GET /api/management/v1/media: the page with the URLs of each asset, signed without a transform or a read of a file.
    internal async Task<PagedResult<ManagedAsset>> ListWithUrlsAsync(MediaQuery query, CancellationToken cancellationToken = default)
    {
        var (rows, total) = await PageAsync(query, cancellationToken);
        return new PagedResult<ManagedAsset>(await ManagedAsync(rows, cancellationToken), total, query.Page, query.PageSize, null);
    }

    private async Task<Asset> ReadAsync(Guid id, CancellationToken cancellationToken)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        return await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
    }

    private async Task<(List<Asset> Rows, long Total)> PageAsync(MediaQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.PageSize < 1 || query.PageSize > MaxPageSize)
        {
            throw Invalid("pageSize", $"The page size is from 1 to {MaxPageSize}.");
        }

        if (query.Page < 1 || (long)(query.Page - 1) * query.PageSize > int.MaxValue)
        {
            throw Invalid("page", "The page number starts at 1.");
        }

        if (query.RootOnly && query.FolderId is not null)
        {
            throw Invalid("folder", "A list is of one folder or of the root, not both.");
        }

        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        var assets = database.Set<Asset>().AsNoTracking().Where(asset => asset.SiteId == library.Value && asset.DeletedAt == null);

        if (query.FolderId is { } folderId)
        {
            var folder = await FindFolderAsync(library, folderId, reach, tracked: false, cancellationToken);
            if (query.IncludeSubfolders)
            {
                var subtree = (await SubtreeAsync(library, folder.Path, cancellationToken)).Where(item => reach.Includes(item)).ToList();
                assets = assets.Where(asset => asset.FolderId != null && subtree.Contains(asset.FolderId.Value));
            }
            else
            {
                assets = assets.Where(asset => asset.FolderId == folderId);
            }
        }
        else if (query.RootOnly)
        {
            assets = reach.IsAll ? assets.Where(asset => asset.FolderId == null) : assets.Where(_ => false);
        }
        else if (!reach.IsAll)
        {
            var reached = reach.Folders.ToList();
            assets = assets.Where(asset => asset.FolderId != null && reached.Contains(asset.FolderId.Value));
        }

        if (query.MimeType is { } mimeType)
        {
            if (mimeType.Length is 0 or > MediaModel.MimeTypeMaxLength || mimeType.Count(character => character == '/') != 1 || HoldsNul(mimeType))
            {
                throw Invalid("type", "A type is a MIME type such as image/png, or a family such as image/*.");
            }

            // Stored types are the lower-case ones of the known table, and a field's accept setting may be in any case.
            mimeType = mimeType.ToLowerInvariant();
            var family = mimeType.EndsWith("/*", StringComparison.Ordinal) ? mimeType[..^1] : null;
            assets = family is not null ? assets.Where(asset => asset.MimeType.StartsWith(family)) : assets.Where(asset => asset.MimeType == mimeType);
        }

        if (query.Tag is { } tag)
        {
            var needle = MediaJson.TagNeedle(ValidTag(tag, "tag"));
            assets = assets.Where(asset => asset.Tags.Contains(needle));
        }

        if (query.Search is { } search)
        {
            if (string.IsNullOrWhiteSpace(search) || search.Length > MaxSearchLength)
            {
                throw Invalid("search", $"A search is a text of 1 to {MaxSearchLength} characters.");
            }

            if (HoldsNul(search))
            {
                throw Invalid("search", $"A search {NulProblem}.");
            }

            // The tags are a JSON array in one column, so a text with a character of its syntax is not looked for there.
            var needle = search.Trim().ToLowerInvariant();
            var inTags = needle.IndexOfAny(['"', '\\', '[', ']', ',']) < 0;
#pragma warning disable CA1304, CA1311, CA1862 // The database lowers the columns, where lower() takes no culture and a comparison none either.
            assets = assets.Where(asset =>
                (asset.Title != null && asset.Title.ToLower().Contains(needle))
                || asset.FileName.ToLower().Contains(needle)
                || (inTags && asset.Tags.ToLower().Contains(needle)));
#pragma warning restore CA1304, CA1311, CA1862
        }

        var total = await assets.LongCountAsync(cancellationToken);
        var rows = await assets.OrderByDescending(asset => asset.CreatedAt).ThenByDescending(asset => asset.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return (rows, total);
    }

    // The assets of a read, each one the caller's media.read reaches, with the URLs of their files: the original and, for an
    // image the processor reads, the thumbnail, signed and relative to the base of the CMS. A public asset's URLs do not
    // expire, as the Delivery API's original does not. A private asset's live about as long as a download URL, from the
    // site's media settings (PrivateExpiry), and serve inline, since the library shows them; the settings are read once, and
    // only for a read that has a private asset. Each URL carries v from the checksum, so a replace gives new ones, and with a
    // library per site the site of the request, which an image the browser asks for names in no header.
    private async Task<List<ManagedAsset>> ManagedAsync(List<Asset> assets, CancellationToken cancellationToken)
    {
        var operation = Operation();
        var site = options.Value.Library == MediaLibrary.PerSite ? $"&{ImageQuery.Site}={operation.Site.Value:D}" : "";
        long? privateExpiry = null;
        List<ManagedAsset> managed = new(assets.Count);
        foreach (var asset in assets)
        {
            long? expires = null;
            if (asset.IsPrivate)
            {
                privateExpiry ??= PrivateExpiry(time.GetUtcNow().ToUnixTimeSeconds(), (await settings.GetAsync(operation.Site, cancellationToken)).DownloadUrlSeconds);
                expires = privateExpiry;
            }

            var version = MediaOriginals.VersionOf(asset.Checksum);
            var original = await MediaOriginals.UrlAsync(signing, asset.Id, asset.FileName, expires, cancellationToken, inline: expires is not null, version);
            var thumbnail = processor.CanDecode(asset.MimeType) ? await MediaTransforms.ThumbnailUrlAsync(signing, asset.Id, asset.FileName, expires, version, cancellationToken) + site : null;
            var urls = new MediaAssetUrls(original + site, thumbnail, expires is { } at ? DateTimeOffset.FromUnixTimeSeconds(at) : null);
            managed.Add(new ManagedAsset(Info(asset, operation.Locale), urls, asset.Version));
        }

        return managed;
    }

    // Now plus the lifetime, rounded down to a multiple of half of it, so that the reads within that half give the same URLs
    // and a browser keeps the files it fetched, while a URL still lives more than half the lifetime and never longer.
    internal static long PrivateExpiry(long now, int lifetime)
    {
        var latest = now + lifetime;
        return latest - (latest % Math.Max(1, lifetime / 2));
    }

    public async Task<MediaAsset> UpdateAsync(Guid id, MediaAssetChanges changes, CancellationToken cancellationToken = default) =>
        (await UpdateAsync(id, changes, null, cancellationToken)).Asset;

    public async Task RequireUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (library, reach) = await UpdateReachAsync(Operation(), cancellationToken);
        await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
    }

    // The routes of an asset's writes may name the version the write was based on, as If-Match.
    internal async Task<VersionedAsset> UpdateAsync(Guid id, MediaAssetChanges changes, int? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var operation = Operation();
        var (library, reach) = await UpdateReachAsync(operation, cancellationToken);
        var asset = await WriteAssetAsync(library, id, reach, expectedVersion, asset =>
        {
            if (changes == new MediaAssetChanges())
            {
                return Task.FromResult(false);
            }

            var tags = ValidChanges(changes);
            if (changes.Title is { } title)
            {
                asset.Title = Clear(title);
            }

            if (changes.Credit is { } credit)
            {
                asset.Credit = Clear(credit);
            }

            if (changes.Alt is { } alt)
            {
                asset.Alt = MediaJson.Set(asset.Alt, operation.Locale, Clear(alt));
            }

            if (changes.Caption is { } caption)
            {
                asset.Caption = MediaJson.Set(asset.Caption, operation.Locale, Clear(caption));
            }

            if (tags is not null)
            {
                asset.Tags = MediaJson.OfTags([.. tags.Distinct(StringComparer.Ordinal)]);
            }

            if (changes.FocalPoint is { } point)
            {
                (asset.FocalX, asset.FocalY) = (point.X, point.Y);
            }

            if (changes.IsPrivate is { } isPrivate)
            {
                asset.IsPrivate = isPrivate;
            }

            asset.UpdatedAt = time.GetUtcNow();
            asset.UpdatedBy = operation.AuditPrincipal.Id;
            return Task.FromResult(true);
        }, cancellationToken);

        if (changes != new MediaAssetChanges())
        {
            await events.PublishAsync(new MediaAssetUpdatedEvent(asset.Id, asset.FolderId, asset.FileName), cancellationToken);
        }

        return Versioned(asset, operation.Locale);
    }

    // The tags as given when every change is valid.
    private static List<string>? ValidChanges(MediaAssetChanges changes)
    {
        List<ValidationError> errors = [];
        Check(errors, "title", changes.Title, MediaModel.TitleMaxLength);
        Check(errors, "alt", changes.Alt, AltMaxLength);
        Check(errors, "caption", changes.Caption, CaptionMaxLength);
        Check(errors, "credit", changes.Credit, MediaModel.CreditMaxLength);
        List<string>? tags = null;
        if (changes.Tags is { } given)
        {
            if (given.Count > MaxTags)
            {
                errors.Add(new ValidationError("tags", MediaErrorCodes.InvalidField, $"An asset has at most {MaxTags} tags."));
            }

            tags = [];
            for (var index = 0; index < given.Count; index++)
            {
                try
                {
                    tags.Add(ValidTag(given[index], $"tags[{index}]"));
                }
                catch (ValidationException exception)
                {
                    errors.AddRange(exception.Errors);
                }
            }
        }

        if (changes.FocalPoint is { } focal && !(focal.X is >= 0 and <= 1 && focal.Y is >= 0 and <= 1))
        {
            errors.Add(new ValidationError("focalPoint", MediaErrorCodes.InvalidField, "A focal point has x and y from 0 to 1."));
        }

        return errors.Count > 0 ? throw new ValidationException(errors) : tags;
    }

    public async Task<MediaAsset> MoveAsync(Guid id, Guid? folderId, CancellationToken cancellationToken = default) =>
        (await MoveAsync(id, folderId, null, cancellationToken)).Asset;

    internal async Task<VersionedAsset> MoveAsync(Guid id, Guid? folderId, int? expectedVersion, CancellationToken cancellationToken)
    {
        var operation = Operation();
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Update, site, library, cancellationToken);
        Guid? previous = null;
        var moved = false;
        var asset = await WriteAssetAsync(library, id, reach, expectedVersion, folderId, async asset =>
        {
            if (folderId is { } target)
            {
                await FindFolderAsync(library, target, reach, tracked: false, cancellationToken);
            }
            else if (!reach.IsAll)
            {
                throw new PermissionDeniedException(MediaPermissions.Update, site);
            }

            previous = asset.FolderId;
            moved = previous != folderId;
            if (!moved)
            {
                return false;
            }

            asset.FolderId = folderId;
            asset.UpdatedAt = time.GetUtcNow();
            asset.UpdatedBy = operation.AuditPrincipal.Id;
            return true;
        }, cancellationToken);

        if (moved)
        {
            await events.PublishAsync(new MediaAssetMovedEvent(asset.Id, asset.FolderId, asset.FileName, previous), cancellationToken);
        }

        return Versioned(asset, operation.Locale);
    }

    // The references go before the asset, so that a delete that fails between the two is tried again rather than leaving
    // references to an asset that is gone; whether an entry refers to it is asked across sites, as an id is unique.
    // A request that read the old row of a replaced asset just before the save may find its file gone and answer 404.
    // A forced delete with an expected version claims the version in one conditional update before the references go, so
    // that a delete refused for its version leaves them. After they go, the asset is marked deleted in one update that no
    // other write can make miss, so that a delete never ends with the references gone and the asset still there.
    public Task DeleteAsync(Guid id, bool force, CancellationToken cancellationToken = default) =>
        DeleteAsync(id, force, null, cancellationToken);

    internal async Task DeleteAsync(Guid id, bool force, int? expectedVersion, CancellationToken cancellationToken)
    {
        var operation = Operation();
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Delete, site, library, cancellationToken);
        var asset = await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
        Expect(asset, expectedVersion);

        if (force)
        {
            if (expectedVersion is { } expected)
            {
                await ClaimAsync(id, expected, cancellationToken);
            }

            await references.RemoveAsync(ReferenceTarget, id, cancellationToken);
            asset = await MarkDeletedAsync(id, null, operation.AuditPrincipal.Id, cancellationToken);
        }
        else if (await references.CountAsync(ReferenceTarget, id, cancellationToken) > 0)
        {
            // No count: it takes in entries the caller may not read.
            throw new PluginException(MediaErrorCodes.AssetInUse, $"Entries refer to the asset {id:D}; take it out of them, or delete it with force=true, which removes it from them.");
        }
        else
        {
            asset = await MarkDeletedAsync(id, expectedVersion, operation.AuditPrincipal.Id, cancellationToken);
        }

        await events.PublishAsync(new MediaAssetDeletedEvent(asset.Id, asset.FolderId, asset.FileName), cancellationToken);
    }

    public async Task<MediaAsset> ReplaceAsync(Guid id, MediaUploadFile file, CancellationToken cancellationToken = default) =>
        (await ReplaceAsync(id, file, null, cancellationToken)).Asset;

    // A stale version is refused before the file is written. The file is written once under a key of its own, and taken by
    // the row as it is when the save succeeds, so the variants and the old file removed are those of that row; a replace
    // that is refused deletes its file again.
    internal async Task<VersionedAsset> ReplaceAsync(Guid id, MediaUploadFile file, int? expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        var operation = Operation();
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Update, site, library, cancellationToken);
        Expect(await FindAssetAsync(library, id, reach, tracked: false, cancellationToken), expectedVersion);
        var rules = await settings.GetAsync(site, cancellationToken);
        var prepared = await PrepareAsync(file, 0, rules, Math.Min(rules.MaxRequestSize, options.Value.MaxRequestBodySize), cancellationToken);
        return Versioned(await StoreAsync(library, id, reach, expectedVersion, prepared, operation, cancellationToken), operation.Locale);
    }

    // A stored SVG sanitised again (fluentcms media sanitize-svg, #3605): the bytes the pass wrote replace the file as a
    // replace does, at the version the command read. The checks of an upload are not run again, so that a site whose
    // settings now refuse SVGs still gets its stored ones sanitised.
    internal async Task<Asset> ResanitizeAsync(Guid id, int expectedVersion, string fileName, byte[] sanitized, CancellationToken cancellationToken)
    {
        var operation = Operation();
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Update, site, library, cancellationToken);
        Expect(await FindAssetAsync(library, id, reach, tracked: false, cancellationToken), expectedVersion);
        var checksum = Convert.ToHexStringLower(SHA256.HashData(sanitized));
        var prepared = new Upload(fileName, MediaTypes.Svg, new MemoryStream(sanitized, writable: false), sanitized.Length, checksum, checksum, null);
        return await StoreAsync(library, id, reach, expectedVersion, prepared, operation, cancellationToken);
    }

    private async Task<Asset> StoreAsync(SiteId library, Guid id, FolderReach reach, int? expectedVersion, Upload prepared, OperationContext operation, CancellationToken cancellationToken)
    {
        string? written = null;
        try
        {
            var key = $"{library.Value:N}/{id:N}/original-{Guid.CreateVersion7():N}{prepared.Type.Extension}";
            prepared.Content.Position = 0;
            await storages.Current.WriteAsync(key, prepared.Content, cancellationToken);
            written = key;

            ReplacedFiles? replaced = null;
            var asset = await WriteAssetAsync(library, id, reach, expectedVersion, async asset =>
            {
                replaced = await ReplacedFiles.TakeAsync(database, asset, asset.OwnsFile, time.GetUtcNow(), cancellationToken);
                asset.FileName = prepared.FileName;
                asset.StorageProvider = storages.Current.Name;
                asset.StorageKey = key;
                asset.OwnsFile = true;
                asset.MimeType = prepared.Type.MimeType;
                asset.Size = prepared.Size;
                asset.Checksum = prepared.Checksum;
                asset.Width = prepared.Dimensions?.Width;
                asset.Height = prepared.Dimensions?.Height;
                asset.Frames = prepared.Dimensions?.Frames;
                asset.Duration = null;
                asset.UpdatedAt = time.GetUtcNow();
                asset.UpdatedBy = operation.AuditPrincipal.Id;
                return true;
            }, cancellationToken);
            written = null;

            await replaced!.DeleteAsync(database, asset, storages, logger);

            // Not cancelled: the row is saved, and a run of sanitize-svg would skip the asset next time without its event.
            await events.PublishAsync(new MediaAssetReplacedEvent(asset.Id, asset.FolderId, asset.FileName, asset.MimeType, asset.Size), CancellationToken.None);
            return asset;
        }
        finally
        {
            await prepared.Content.DisposeAsync();
            if (written is not null)
            {
                await ForgetAsync(written);
            }
        }
    }

    public async Task<IReadOnlyList<ContentReference>> GetUsageAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
        return await references.FindAsync(ReferenceTarget, id, cancellationToken);
    }

    public async Task<MediaDownloadUrl> GetDownloadUrlAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        var asset = await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
        var rules = await settings.GetAsync(site, cancellationToken);
        var expires = time.GetUtcNow().ToUnixTimeSeconds() + rules.DownloadUrlSeconds;
        return new MediaDownloadUrl(await MediaOriginals.UrlAsync(signing, id, asset.FileName, expires, cancellationToken), DateTimeOffset.FromUnixTimeSeconds(expires));
    }

    // A private asset is its folder's, so the reach of media.read decides, as for the management routes; one out of reach
    // is not found, which says no more than an id that is no asset.
    public async Task<MediaDelivery> DeliverAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var operation = Operation();
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        var asset = await database.Set<Asset>().AsNoTracking().FirstOrDefaultAsync(item => item.Id == id && item.SiteId == library.Value && item.DeletedAt == null, cancellationToken)
            ?? throw AssetNotFound(id);
        if (!asset.IsPrivate)
        {
            return new MediaDelivery(Info(asset, operation.Locale), await UrlsAsync(asset, await settings.GetAsync(site, cancellationToken), cancellationToken));
        }

        FolderReach reach;
        try
        {
            reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        }
        catch (PermissionDeniedException)
        {
            throw AssetNotFound(id);
        }

        return reach.Includes(asset.FolderId) ? new MediaDelivery(Info(asset, operation.Locale), null) : throw AssetNotFound(id);
    }

    public async Task<IReadOnlyList<MediaFolder>> ListFoldersAsync(CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        var folders = await database.Set<Folder>().AsNoTracking().Where(folder => folder.SiteId == library.Value).ToListAsync(cancellationToken);
        return [.. folders.Where(folder => reach.Includes(folder.Id)).OrderBy(folder => folder.Name, StringComparer.Ordinal).ThenBy(folder => folder.Id).Select(Info)];
    }

    public async Task<MediaFolder> CreateFolderAsync(string name, Guid? parentId, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.ManageFolders, site, library, cancellationToken);
        var parent = parentId is { } id ? await FindFolderAsync(library, id, reach, tracked: false, cancellationToken) : null;
        if (parent is null && !reach.IsAll)
        {
            throw new PermissionDeniedException(MediaPermissions.ManageFolders, site);
        }

        var valid = ValidName(name);
        if (Depth(parent?.Path ?? "/") + 1 > MediaModel.MaxDepth)
        {
            throw Invalid("parentId", $"Folders nest at most {MediaModel.MaxDepth} deep.");
        }

        var folder = new Folder { Id = Guid.CreateVersion7(), SiteId = library.Value, ParentId = parentId, Name = valid };
        folder.Path = $"{parent?.Path ?? "/"}{folder.Id:D}/";
        database.Add(folder);
        await SaveFolderAsync(folder, added: true, cancellationToken);
        return Info(folder);
    }

    public async Task<MediaFolder> RenameFolderAsync(Guid id, string name, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.ManageFolders, site, library, cancellationToken);
        var folder = await FindFolderAsync(library, id, reach, tracked: true, cancellationToken);
        folder.Name = ValidName(name);
        await SaveFolderAsync(folder, added: false, cancellationToken);
        return Info(folder);
    }

    // The folder takes its subfolders along, each path rewritten under the new parent; assets stay in their folders.
    public async Task<MediaFolder> MoveFolderAsync(Guid id, Guid? parentId, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.ManageFolders, site, library, cancellationToken);
        var folder = await FindFolderAsync(library, id, reach, tracked: true, cancellationToken);
        var parent = parentId is { } target ? await FindFolderAsync(library, target, reach, tracked: false, cancellationToken) : null;
        if (parent is null && !reach.IsAll)
        {
            throw new PermissionDeniedException(MediaPermissions.ManageFolders, site);
        }

        if (parent is not null && parent.Path.StartsWith(folder.Path, StringComparison.Ordinal))
        {
            throw new PluginException(MediaErrorCodes.FolderCycle, $"The folder {id:D} cannot move into itself or one of its subfolders.");
        }

        if (folder.ParentId == parentId)
        {
            return Info(folder);
        }

        var oldPrefix = folder.Path;
        var newPrefix = $"{parent?.Path ?? "/"}{folder.Id:D}/";
        var subtree = await database.Set<Folder>().Where(item => item.SiteId == library.Value && item.Path.StartsWith(oldPrefix)).ToListAsync(cancellationToken);
        if (subtree.Max(item => Depth(item.Path)) - Depth(oldPrefix) + Depth(newPrefix) > MediaModel.MaxDepth)
        {
            throw Invalid("parentId", $"Folders nest at most {MediaModel.MaxDepth} deep.");
        }

        foreach (var item in subtree)
        {
            item.Path = newPrefix + item.Path[oldPrefix.Length..];
        }

        folder.ParentId = parentId;
        await SaveFolderAsync(folder, added: false, cancellationToken);
        return Info(folder);
    }

    public async Task DeleteFolderAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.ManageFolders, site, library, cancellationToken);
        var folder = await FindFolderAsync(library, id, reach, tracked: true, cancellationToken);
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        if (!await HoldFolderAsync(database, library.Value, id, cancellationToken))
        {
            throw FolderNotFound(id);
        }

        if (await database.Set<Folder>().AnyAsync(item => item.SiteId == library.Value && item.ParentId == id, cancellationToken)
            || await database.Set<Asset>().AnyAsync(asset => asset.SiteId == library.Value && asset.FolderId == id && asset.DeletedAt == null, cancellationToken))
        {
            throw new PluginException(MediaErrorCodes.FolderNotEmpty, $"The folder {id:D} holds folders or assets; move or delete them first.");
        }

        database.Remove(folder);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
    }

    public async Task<string> GetImageUrlAsync(MediaAsset asset, MediaImageOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);

        var given = options ?? new MediaImageOptions();
        List<ValidationError> errors = [];
        ImageQuery.Check(errors, given, asQuery: false, allowPreset: true);
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var parameters = ImageQuery.Of(given);
        parameters.Add(new(ImageQuery.Version, MediaOriginals.VersionOf(asset.Checksum)));
        var signature = await signing.SignAsync(ImageQuery.Canonical(asset.Id, parameters), cancellationToken);
        var query = string.Join('&', parameters.Append(new(ImageQuery.Signature, signature)).Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        return $"/media/{asset.Id:D}/{Uri.EscapeDataString(asset.FileName)}?{query}";
    }

    public async Task<MediaImage> OpenImageAsync(Guid id, MediaImageOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        var reach = await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        var asset = await FindAssetAsync(library, id, reach, tracked: false, cancellationToken);
        List<ValidationError> errors = [];
        ImageQuery.Check(errors, options, asQuery: false, allowPreset: false);
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var image = await transforms.OpenAsync(site, asset, options, cancellationToken);
        return new MediaImage(image.Content, image.MimeType);
    }

    public async Task<IReadOnlyList<MediaPreset>> ListPresetsAsync(CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        await ReachAsync(MediaPermissions.Read, site, library, cancellationToken);
        var presets = await database.Set<Preset>().AsNoTracking().Where(preset => preset.SiteId == library.Value).ToListAsync(cancellationToken);
        return [.. presets.OrderBy(preset => preset.Name, StringComparer.Ordinal).Select(preset => new MediaPreset(preset.Name, MediaTransforms.PresetOptions(preset)))];
    }

    // The parameters are checked as a request's would be, against the limits of the site as they are now.
    public async Task<MediaPreset> SetPresetAsync(string name, MediaImageOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        await ManagePresetsAsync(site, library, cancellationToken);
        List<ValidationError> errors = [];
        if (!ImageQuery.IsValidPresetName(name))
        {
            errors.Add(new ValidationError("name", MediaErrorCodes.InvalidField, $"A preset name has from 1 to {ImageQuery.PresetNameMaxLength} lower-case letters, digits and hyphens, and starts with a letter or digit."));
        }

        ImageQuery.Check(errors, options, asQuery: false, allowPreset: false);
        if (options.Format == MediaImageFormat.Avif && !processor.CanEncode("image/avif"))
        {
            errors.Add(new ValidationError("format", MediaErrorCodes.InvalidField, "The image processor does not encode image/avif."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        MediaTransforms.CheckLimits(options, await settings.GetAsync(site, cancellationToken));
        var parameters = MediaTransforms.PresetParams(options);
        var preset = await database.Set<Preset>().FirstOrDefaultAsync(item => item.SiteId == library.Value && item.Name == name, cancellationToken);
        if (preset is null)
        {
            database.Add(new Preset { SiteId = library.Value, Name = name, Params = parameters });
        }
        else
        {
            preset.Params = parameters;
        }

        try
        {
            if (preset is null)
            {
                await SaveHeldAsync(database, library.Value, cancellationToken);
            }
            else
            {
                await database.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException) when (preset is null)
        {
            // Another writer created it first; this write replaces its parameters, as a second PUT would.
            database.ChangeTracker.Clear();
            await database.Set<Preset>().Where(item => item.SiteId == library.Value && item.Name == name)
                .ExecuteUpdateAsync(item => item.SetProperty(row => row.Params, parameters), CancellationToken.None);
        }

        await cache.EvictAsync([MediaCache.Presets(library.Value)], CancellationToken.None);
        return new MediaPreset(name, MediaTransforms.PresetOptions(new Preset { Params = parameters }));
    }

    public async Task DeletePresetAsync(string name, CancellationToken cancellationToken = default)
    {
        var (site, library) = await ScopeAsync(Operation(), cancellationToken);
        await ManagePresetsAsync(site, library, cancellationToken);
        if (await database.Set<Preset>().Where(preset => preset.SiteId == library.Value && preset.Name == name).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            throw new PluginException(MediaErrorCodes.PresetNotFound, $"The site has no media preset '{name}'.");
        }

        await cache.EvictAsync([MediaCache.Presets(library.Value)], CancellationToken.None);
    }

    // Presets are the site's, so a grant limited to folders does not reach them.
    private async Task ManagePresetsAsync(SiteId site, SiteId library, CancellationToken cancellationToken)
    {
        if (!(await ReachAsync(MediaPermissions.ManagePresets, site, library, cancellationToken)).IsAll)
        {
            throw new PermissionDeniedException(MediaPermissions.ManagePresets, site);
        }
    }

    // What an update of an asset's metadata needs before it finds the asset, which RequireUpdateAsync shares with it.
    private async Task<(SiteId Library, FolderReach Reach)> UpdateReachAsync(OperationContext operation, CancellationToken cancellationToken)
    {
        var (site, library) = await ScopeAsync(operation, cancellationToken);
        return (library, await ReachAsync(MediaPermissions.Update, site, library, cancellationToken));
    }

    private Task<FolderReach> ReachAsync(string permission, SiteId site, SiteId library, CancellationToken cancellationToken) =>
        FolderReach.OfAsync(database, permissions, permission, site, library, cancellationToken);

    private Task<List<Guid>> SubtreeAsync(SiteId library, string path, CancellationToken cancellationToken) =>
        FolderReach.SubtreeAsync(database, library, path, cancellationToken);

    private async Task<Asset> FindAssetAsync(SiteId library, Guid id, FolderReach reach, bool tracked, CancellationToken cancellationToken)
    {
        var assets = tracked ? database.Set<Asset>() : database.Set<Asset>().AsNoTracking();
        var asset = await assets.FirstOrDefaultAsync(asset => asset.Id == id && asset.SiteId == library.Value && asset.DeletedAt == null, cancellationToken);
        return asset is not null && reach.Includes(asset.FolderId) ? asset : throw AssetNotFound(id);
    }

    private static PluginException AssetNotFound(Guid id) => new(MediaErrorCodes.AssetNotFound, $"The site has no media asset {id:D}.");

    // A version named by If-Match against the row as it was read; the save compares it again (WriteAssetAsync).
    private static void Expect(Asset asset, int? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != asset.Version)
        {
            throw Conflict(expected, asset.Version);
        }
    }

    // A 412 as an entry's, with the code of a version conflict, worded for an asset.
    private static PluginException Conflict(int expected, int current) =>
        new(MediaErrorCodes.VersionConflict, $"The write was based on version {expected}, but the asset is at version {current}.");

    // Applies a write to the row as stored and saves it at the next version. The version is the row's concurrency token, so
    // the save changes nothing when another write came in after the read. The write is then applied again to the row as it
    // is now, where an expected version that moved on is a conflict; one that keeps losing is refused as a conflict too. The
    // write runs on a fresh row each time, so it never puts back what it read before the other write.
    private Task<Asset> WriteAssetAsync(SiteId library, Guid id, FolderReach reach, int? expectedVersion, Func<Asset, Task<bool>> apply, CancellationToken cancellationToken) =>
        WriteAssetAsync(library, id, reach, expectedVersion, holdFolder: null, apply, cancellationToken);

    // With holdFolder, the save holds that folder, as an upload into it does.
    private async Task<Asset> WriteAssetAsync(SiteId library, Guid id, FolderReach reach, int? expectedVersion, Guid? holdFolder, Func<Asset, Task<bool>> apply, CancellationToken cancellationToken)
    {
        const int Attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            var asset = await FindAssetAsync(library, id, reach, tracked: true, cancellationToken);
            Expect(asset, expectedVersion);
            if (!await apply(asset))
            {
                return asset;
            }

            asset.Version++;
            try
            {
                if (holdFolder is { } folder)
                {
                    await using var transaction = await database.BeginWriteAsync(cancellationToken);
                    if (!await HoldFolderAsync(database, library.Value, folder, cancellationToken))
                    {
                        throw FolderNotFound(folder);
                    }

                    await database.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(CancellationToken.None);
                }
                else
                {
                    await database.SaveChangesAsync(cancellationToken);
                }

                return asset;
            }
            catch (DbUpdateConcurrencyException)
            {
                database.ChangeTracker.Clear();
                if (attempt == Attempts)
                {
                    throw new PluginException(MediaErrorCodes.VersionConflict, $"The asset {id:D} kept changing while it was saved; read it again and retry.");
                }
            }
        }
    }

    // Moves the version on from the one expected in one conditional update, or refuses as a stale save would.
    private async Task ClaimAsync(Guid id, int expected, CancellationToken cancellationToken)
    {
        var claimed = await database.Set<Asset>()
            .Where(row => row.Id == id && row.Version == expected && row.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Version, expected + 1), cancellationToken);
        if (claimed == 0)
        {
            throw await RefusalAsync(id, expected, cancellationToken);
        }
    }

    // Marks the asset deleted at the next version in one update, which only an expected version that moved on, or a delete
    // that came first, makes miss, and answers the row as deleted, for the event to name its folder and file as they were.
    private async Task<Asset> MarkDeletedAsync(Guid id, int? expected, Guid principal, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var rows = database.Set<Asset>().Where(row => row.Id == id && row.DeletedAt == null);
        if (expected is { } version)
        {
            rows = rows.Where(row => row.Version == version);
        }

        var deleted = await rows.ExecuteUpdateAsync(
            set => set.SetProperty(row => row.DeletedAt, now).SetProperty(row => row.UpdatedAt, now).SetProperty(row => row.UpdatedBy, principal).SetProperty(row => row.Version, row => row.Version + 1),
            cancellationToken);
        if (deleted == 0)
        {
            throw expected is { } stale ? await RefusalAsync(id, stale, cancellationToken) : AssetNotFound(id);
        }

        return await database.Set<Asset>().AsNoTracking().SingleAsync(row => row.Id == id, cancellationToken);
    }

    private async Task<PluginException> RefusalAsync(Guid id, int expected, CancellationToken cancellationToken)
    {
        var current = await database.Set<Asset>().AsNoTracking()
            .Where(row => row.Id == id && row.DeletedAt == null)
            .Select(row => (int?)row.Version)
            .FirstOrDefaultAsync(cancellationToken);
        return current is { } version ? Conflict(expected, version) : AssetNotFound(id);
    }

    // The original of a public asset, signed without an expiry, and for an image the processor reads, the presets of the
    // site, the sources of its width ladder and, where unsigned URLs are served, a template; each carries v from the
    // checksum, so a replace gives new URLs. The ladder is that of the site the asset is read through, whose limits the
    // transform route applies; an image whose recorded pixels, every frame counted, pass MaxSourcePixels has no presets,
    // sources or template, which the route would refuse. A caller that resolves many assets reads the preset names and the
    // settings once.
    internal async Task<MediaUrls> UrlsAsync(Asset asset, MediaSettings rules, CancellationToken cancellationToken, IReadOnlyList<string>? presetNames = null)
    {
        var version = MediaOriginals.VersionOf(asset.Checksum);
        var original = await MediaOriginals.UrlAsync(signing, asset.Id, asset.FileName, null, cancellationToken, version: version);
        Dictionary<string, string> presets = new(StringComparer.Ordinal);
        List<MediaSource> sources = [];
        string? template = null;
        if (processor.CanDecode(asset.MimeType))
        {
            var info = Info(asset, "");
            IReadOnlyList<string> names = TooLarge(asset, rules) ? [] : presetNames ?? await PresetNamesAsync(asset.SiteId, cancellationToken);
            foreach (var name in names.Order(StringComparer.Ordinal))
            {
                presets[name] = await GetImageUrlAsync(info, new MediaImageOptions { Preset = name }, cancellationToken);
            }

            foreach (var width in Ladder(asset, rules))
            {
                sources.Add(new MediaSource(await GetImageUrlAsync(info, new MediaImageOptions { Width = width, Format = MediaImageFormat.Auto }, cancellationToken), width));
            }

            if (!options.Value.RequireSignedUrls && !TooLarge(asset, rules))
            {
                template = $"/media/{asset.Id:D}/{Uri.EscapeDataString(asset.FileName)}?{ImageQuery.Width}={{w}}&{ImageQuery.Height}={{h}}&{ImageQuery.Fit}={{fit}}&{ImageQuery.Quality}={{q}}&{ImageQuery.Format}={{f}}&{ImageQuery.Version}={Uri.EscapeDataString(version)}";
            }
        }

        return new MediaUrls(original, presets, template) { Sources = sources };
    }

    // Each responsive width under the image's own, then its own, narrowest first. A width is left out where the transform
    // route would refuse it: over the site's limits, the height that follows included, and there are none when w and f
    // pass the operation limit or the recorded size passes MaxSourcePixels. An image of unknown size has none, since a
    // width over its own would enlarge it.
    internal static List<int> Ladder(Asset asset, MediaSettings rules)
    {
        var ladder = rules.ResponsiveWidths ?? [];
        if (ladder.Count == 0
            || ImageQuery.Operations(new MediaImageOptions { Width = 1, Format = MediaImageFormat.Auto }) > rules.MaxTransformOperations
            || asset is not { Width: { } own and > 0, Height: { } height and > 0 }
            || TooLarge(asset, rules))
        {
            return [];
        }

        return [.. ladder.Where(width => width > 0 && width < own).Append(own).Distinct().Order()
            .Where(width => MediaTransforms.SizeOf(new ImageTransform { Width = width, MimeType = asset.MimeType }, own, height) is var (w, h)
                && w <= rules.MaxTransformWidth && h <= rules.MaxTransformHeight)];
    }

    // Whether the recorded size, times the frames, passes MaxSourcePixels, as the transform route counts it. Frames not yet
    // read count as one. Compared by division, so that no product overflows.
    internal static bool TooLarge(Asset asset, MediaSettings rules) =>
        asset is { Width: { } width and > 0, Height: { } height and > 0 }
        && (long)width * height > rules.MaxSourcePixels / Math.Max(1, asset.Frames ?? 1);

    internal Task<List<string>> PresetNamesAsync(Guid site, CancellationToken cancellationToken) =>
        database.Set<Preset>().AsNoTracking().Where(preset => preset.SiteId == site).Select(preset => preset.Name).ToListAsync(cancellationToken);

    private async Task<Folder> FindFolderAsync(SiteId library, Guid id, FolderReach reach, bool tracked, CancellationToken cancellationToken)
    {
        var folders = tracked ? database.Set<Folder>() : database.Set<Folder>().AsNoTracking();
        var folder = await folders.FirstOrDefaultAsync(folder => folder.Id == id && folder.SiteId == library.Value, cancellationToken);
        return folder is not null && reach.Includes(folder.Id)
            ? folder
            : throw FolderNotFound(id);
    }

    private static PluginException FolderNotFound(Guid id) => new(MediaErrorCodes.FolderNotFound, $"The site has no media folder {id:D}.");

    // Locks the folder's row to the end of the transaction with the lock an update takes, and changes nothing. A save that
    // puts assets in a folder, an import's included, and the folder's deletion both take it, so that the one waits for the
    // other and then finds the folder gone or not empty (#4056). False when the folder is gone.
    private static async Task<bool> HoldFolderAsync(PluginDbContext<MediaPlugin> database, Guid site, Guid folder, CancellationToken cancellationToken) =>
        await database.Set<Folder>()
            .Where(row => row.Id == folder && row.SiteId == site)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, row => row.Name), cancellationToken) > 0;

    // Two writers that both found the name free meet at the unique index, except at the root, whose null parent the index
    // does not compare.
    private async Task SaveFolderAsync(Folder folder, bool added, CancellationToken cancellationToken)
    {
        if (await NameTakenAsync(folder, cancellationToken))
        {
            throw NameTaken(folder.Name);
        }

        try
        {
            if (added)
            {
                await SaveHeldAsync(database, folder.SiteId, cancellationToken);
            }
            else
            {
                await database.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException)
        {
            if (await NameTakenAsync(folder, CancellationToken.None))
            {
                throw NameTaken(folder.Name);
            }

            throw;
        }
    }

    // A save that adds rows of the library's site holds the site to its commit, so that the site's deletion waits for it and
    // its rows go with DeletedSiteMedia, or it finds the site gone and is refused with FCMS2301 (#3586). A row that changes
    // stays in its site and goes with the cleanup as it is, so it is not held.
    internal static Task SaveHeldAsync(PluginDbContext<MediaPlugin> database, Guid site, CancellationToken cancellationToken) =>
        SaveHeldAsync(database, site, folder: null, cancellationToken);

    internal static async Task SaveHeldAsync(PluginDbContext<MediaPlugin> database, Guid site, Guid? folder, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        await database.HoldSiteAsync(new SiteId(site), cancellationToken);
        if (folder is { } id && !await HoldFolderAsync(database, site, id, cancellationToken))
        {
            throw FolderNotFound(id);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
    }

    // A save of rows that stay in their site, holding the folder they are put in.
    internal static async Task SaveInFolderAsync(PluginDbContext<MediaPlugin> database, Guid site, Guid folder, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        if (!await HoldFolderAsync(database, site, folder, cancellationToken))
        {
            throw FolderNotFound(folder);
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
    }

    private Task<bool> NameTakenAsync(Folder folder, CancellationToken cancellationToken) =>
        database.Set<Folder>().AsNoTracking().AnyAsync(item => item.SiteId == folder.SiteId && item.ParentId == folder.ParentId && item.Name == folder.Name && item.Id != folder.Id, cancellationToken);

    private static PluginException NameTaken(string name) => new(MediaErrorCodes.FolderNameTaken, $"The folder already holds a folder named '{name}'.");

    private Task<Upload> PrepareAsync(MediaUploadFile file, int index, MediaSettings rules, long requestLeft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        var name = FileNameOf(file.FileName) ?? throw Invalid($"files[{index}].fileName", $"A file needs a name of at most {MediaModel.FileNameMaxLength} characters, without control characters.");
        return PrepareAsync(name, file.Content, rules, requestLeft, Math.Min(rules.MaxRequestSize, options.Value.MaxRequestBodySize), processor, cancellationToken);
    }

    // The checks of an upload, which a replace and an import (MediaTransfer) run too. Read once to a temporary file, counting
    // and hashing on the way, so that a file over its limit is refused without reading it to the end, and its type and image
    // size are read from the bytes as stored.
    internal static async Task<Upload> PrepareAsync(string name, Stream source, MediaSettings rules, long requestLeft, long requestLimit, IImageProcessor processor, CancellationToken cancellationToken)
    {
        Stream content = TemporaryFile();
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long size = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                size += read;
                if (size > rules.MaxFileSize)
                {
                    throw new PluginException(MediaErrorCodes.TooLarge, $"The file '{name}' is over the limit of {rules.MaxFileSize} bytes a file.");
                }

                if (size > requestLeft)
                {
                    throw new PluginException(MediaErrorCodes.TooLarge, $"The files of the upload are over the limit of {requestLimit} bytes a request.");
                }

                hash.AppendData(buffer, 0, read);
                await content.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            content.Position = 0;
            var header = new byte[MediaTypes.HeaderLength];
            var length = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
            var bytes = header.AsSpan(0, length);
            if (MediaTypes.IsExecutable(bytes) || MediaTypes.HasExecutableName(name))
            {
                throw new PluginException(MediaErrorCodes.Executable, $"The file '{name}' is an executable, which is never stored.");
            }

            var checksum = Convert.ToHexStringLower(hash.GetHashAndReset());
            var type = MediaTypes.Detect(bytes);
            if (type is null && MediaTypes.MayBeSvg(bytes))
            {
                // Parsing costs more than its size, so a file that may be an SVG is held to a limit of its own before it is read.
                if (size > rules.MaxSvgFileSize)
                {
                    throw new PluginException(MediaErrorCodes.TooLarge, $"The file '{name}' is over the limit of {rules.MaxSvgFileSize} bytes an SVG.");
                }

                content.Position = 0;
                if (SvgDocument.Parse(content, rules.MaxSvgFileSize, cancellationToken) is { } svg)
                {
                    if (rules.Svg != SvgHandling.Sanitize)
                    {
                        throw new PluginException(MediaErrorCodes.SvgRefused, $"The file '{name}' is an SVG, which the media settings of the site refuse.");
                    }

                    var sanitized = SvgDocument.Sanitized(svg, cancellationToken);
                    await content.DisposeAsync();
                    content = new MemoryStream(sanitized, writable: false);
                    return new Upload(name, MediaTypes.Svg, content, sanitized.Length, Convert.ToHexStringLower(SHA256.HashData(sanitized)), checksum, null);
                }
            }

            var allowed = rules.AllowedTypes ?? [];
            if (type is null || !allowed.Contains(type.MimeType, StringComparer.Ordinal))
            {
                throw new PluginException(MediaErrorCodes.TypeNotAllowed, $"The file '{name}' is not of a type the site allows: {string.Join(", ", allowed)}{(rules.Svg == SvgHandling.Sanitize ? ", " + MediaTypes.Svg.MimeType : "")}.");
            }

            var dimensions = type.IsImage ? await DimensionsAsync(processor, content, type, cancellationToken) : null;
            return new Upload(name, type, content, size, checksum, checksum, dimensions);
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }

    // The size of an image as it is shown, after its EXIF orientation, as the processor reads it and its transforms make it,
    // with its frames; for a type the processor does not read, or bytes it does not take or throws on, the size the header
    // states and no frames, so that a processor never fails an upload that the checks passed.
    internal static async Task<(int Width, int Height, int? Frames)?> DimensionsAsync(IImageProcessor processor, Stream content, MediaType type, CancellationToken cancellationToken)
    {
        if (processor.CanDecode(type.MimeType))
        {
            content.Position = 0;
            try
            {
                if (await processor.IdentifyAsync(content, cancellationToken) is { Width: > 0, Height: > 0 } header)
                {
                    return (header.Width, header.Height, Math.Max(1, header.FrameCount));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The header below.
            }
        }

        return await ImageSize.ReadAsync(content, type, cancellationToken) is { } stated ? (stated.Width, stated.Height, null) : null;
    }

    private async Task ForgetAsync(string key)
    {
        var storage = storages.Current;
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception exception)
        {
            MediaLog.NotDeleted(logger, storage.Name, key, exception);
        }
    }

    // A media file in the temporary folder, readable by the owner only where the platform sets a mode, since the folder is
    // shared on Unix.
    internal static FileStream TemporaryFile()
    {
        var file = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
        };
        if (!OperatingSystem.IsWindows())
        {
            file.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(Path.Combine(Path.GetTempPath(), $"fluentcms-media-{Guid.NewGuid():N}.tmp"), file);
    }

    // The name without a directory, from either kind of separator, since browsers on Windows may send the whole path.
    internal static string? FileNameOf(string? given)
    {
        var name = given?[(given.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        return string.IsNullOrEmpty(name) || name.Length > MediaModel.FileNameMaxLength || name is "." or ".." || name.Any(char.IsControl) ? null : name;
    }

    // The name trimmed, or null for one the service refuses.
    internal static string? FolderNameOf(string? name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MediaModel.FolderNameMaxLength || trimmed.Any(character => char.IsControl(character) || character is '/' or '\\') ? null : trimmed;
    }

    // The tag trimmed, or null for one the service refuses.
    internal static string? TagOf(string? tag)
    {
        var trimmed = tag?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > TagMaxLength || trimmed.Any(character => char.IsControl(character) || character is '"' or '\\') ? null : trimmed;
    }

    private static string ValidName(string? name) => FolderNameOf(name) ?? throw Invalid("name", FolderNameRule);

    private static string ValidTag(string? tag, string path) => TagOf(tag) ?? throw Invalid(path, TagRule);

    private static void Check(List<ValidationError> errors, string path, string? value, int maxLength)
    {
        if (value is not null && value.Trim().Length > maxLength)
        {
            errors.Add(new ValidationError(path, MediaErrorCodes.InvalidField, $"The {path} has at most {maxLength} characters."));
        }
        else if (HoldsNul(value))
        {
            errors.Add(new ValidationError(path, MediaErrorCodes.InvalidField, $"The {path} {NulProblem}."));
        }
    }

    // PostgreSQL holds no U+0000 in a text, so it is refused on every database (#4356).
    internal static bool HoldsNul(string? value) => value?.Contains('\0', StringComparison.Ordinal) == true;

    private static string? Clear(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    internal static int Depth(string path) => path.Count(character => character == '/') - 1;

    public static ValidationException Invalid(string path, string message) => new([new ValidationError(path, MediaErrorCodes.InvalidField, message)]);

    // The site of the request, whose roles and settings decide what the caller may do, and the site whose library it acts on.
    private async ValueTask<(SiteId Site, SiteId Library)> ScopeAsync(OperationContext operation, CancellationToken cancellationToken) =>
        (operation.Site, await libraries.OfAsync(operation.Site, cancellationToken));

    private OperationContext Operation() =>
        operations.Current ?? throw new InvalidOperationException("The media of a site is managed inside an operation, which names the site.");

    internal static MediaAsset Info(Asset asset, string locale) => new()
    {
        Id = asset.Id,
        SiteId = asset.SiteId,
        FolderId = asset.FolderId,
        FileName = asset.FileName,
        MimeType = asset.MimeType,
        Size = asset.Size,
        Checksum = asset.Checksum,
        Width = asset.Width,
        Height = asset.Height,
        Title = asset.Title,
        Locale = locale,
        Alt = MediaJson.Map(asset.Alt).GetValueOrDefault(locale),
        Caption = MediaJson.Map(asset.Caption).GetValueOrDefault(locale),
        Credit = asset.Credit,
        Tags = MediaJson.Tags(asset.Tags),
        FocalPoint = asset is { FocalX: { } x, FocalY: { } y } ? new MediaFocalPoint(x, y) : null,
        IsPrivate = asset.IsPrivate,
        CreatedAt = asset.CreatedAt,
        CreatedBy = asset.CreatedBy,
        UpdatedAt = asset.UpdatedAt,
        UpdatedBy = asset.UpdatedBy,
    };

    private static VersionedAsset Versioned(Asset asset, string locale) => new(Info(asset, locale), asset.Version);

    private static MediaFolder Info(Folder folder) => new(folder.Id, folder.SiteId, folder.ParentId, folder.Name);

    // A file that passed the checks of an upload. Received is the SHA-256 of the bytes as they came, which differs from
    // Checksum, that of the bytes to store, only for an SVG that sanitising changed.
    internal sealed record Upload(string FileName, MediaType Type, Stream Content, long Size, string Checksum, string Received, (int Width, int Height, int? Frames)? Dimensions) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Content.DisposeAsync();
    }
}

// The folders a permission reaches: all of them and the root, or a set of folders.
internal sealed class FolderReach(IReadOnlySet<Guid>? folders)
{
    public static readonly FolderReach All = new(null);

    public bool IsAll => folders is null;

    public IReadOnlySet<Guid> Folders => folders ?? throw new InvalidOperationException("Every folder is reached.");

    public bool Includes(Guid? folder) => folders is null || (folder is { } id && folders.Contains(id));

    // Every folder and the root when a grant has no folder limit, otherwise the folders the grants name and their subfolders.
    // No grant at all is a refusal.
    public static async Task<FolderReach> OfAsync(PluginDbContext<MediaPlugin> database, IPermissionChecker permissions, string permission, SiteId site, SiteId library, CancellationToken cancellationToken)
    {
        var resources = await permissions.ResourcesAsync(permission, site, cancellationToken);
        if (resources is null)
        {
            return All;
        }

        if (resources.Count == 0)
        {
            throw new PermissionDeniedException(permission, site);
        }

        var named = resources.Select(resource => Guid.TryParse(resource, out var id) ? id : (Guid?)null).OfType<Guid>().ToList();
        var paths = await database.Set<Folder>().AsNoTracking()
            .Where(folder => folder.SiteId == library.Value && named.Contains(folder.Id))
            .Select(folder => folder.Path)
            .ToListAsync(cancellationToken);

        HashSet<Guid> folders = [];
        foreach (var path in paths)
        {
            folders.UnionWith(await SubtreeAsync(database, library, path, cancellationToken));
        }

        return new FolderReach(folders);
    }

    public static Task<List<Guid>> SubtreeAsync(PluginDbContext<MediaPlugin> database, SiteId library, string path, CancellationToken cancellationToken) =>
        database.Set<Folder>().AsNoTracking().Where(folder => folder.SiteId == library.Value && folder.Path.StartsWith(path)).Select(folder => folder.Id).ToListAsync(cancellationToken);
}
