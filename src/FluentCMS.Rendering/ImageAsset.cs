using FluentCMS.Client;

namespace FluentCMS.Rendering;

// An image of the media library as CmsImage draws it, with the URLs as the CMS answers them, relative to its base.
public sealed class ImageAsset
{
    public required MediaUrls Urls { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }

    public string? Alt { get; init; }

    // Null for no asset, for a reference that was not populated, for a private asset, which has no URLs, and for a file that
    // is not an image.
    public static ImageAsset? From(MediaReference? media) =>
        media is not { Urls: { } urls } || media.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == false
            ? null
            : new ImageAsset { Urls = urls, Width = media.Width, Height = media.Height, Alt = media.Alt };
}
