using System.ComponentModel.DataAnnotations;
using FluentCMS.Settings;

namespace FluentCMS.Plugins.Media;

// The rules of uploads, the limits of image transforms and the lifetime of download URLs in a site, in the settings area
// "media" (settings.media.manage). An SVG is governed by Svg alone, since it can carry script; the allow-list holds the
// other types the plugin reads from bytes. A transform over a limit is refused before the image is read; MaxSourcePixels
// counts every frame of an animation.
[Settings(Area)]
public sealed class MediaSettings : IValidatableObject
{
    internal const string Area = "media";

    private const int MaxResponsiveWidths = 10;

    // The bound of maxTransformWidth. A width over the site's own limit is skipped, not refused, so that a site whose limit
    // is under the default ladder still saves its settings.
    private const int MaxResponsiveWidth = 16384;

    [Range(1, long.MaxValue)]
    public long MaxFileSize { get; set; } = 50L * 1024 * 1024;

    [Range(1, long.MaxValue)]
    public long MaxRequestSize { get; set; } = 200L * 1024 * 1024;

    [Range(1, 100)]
    public int MaxFilesPerRequest { get; set; } = 20;

    public List<string> AllowedTypes { get; set; } = [.. MediaTypes.Allowable.Select(type => type.MimeType)];

    public SvgHandling Svg { get; set; } = SvgHandling.Refuse;

    // The largest SVG, which is parsed whole before it is sanitised; MaxFileSize still holds when it is the smaller.
    [Range(1, long.MaxValue)]
    public long MaxSvgFileSize { get; set; } = 1024 * 1024;

    [Range(1, 16384)]
    public int MaxTransformWidth { get; set; } = 4096;

    [Range(1, 16384)]
    public int MaxTransformHeight { get; set; } = 4096;

    [Range(1, 6)]
    public int MaxTransformOperations { get; set; } = 6;

    [Range(1, long.MaxValue)]
    public long MaxSourcePixels { get; set; } = 50_000_000;

    [Range(10, 86400)]
    public int DownloadUrlSeconds { get; set; } = 300;

    // The widths that urls.sources signs for each image, which bound the variants a srcset asks for; empty signs none.
    public List<int> ResponsiveWidths { get; set; } = [320, 640, 960, 1280, 1920];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var type in AllowedTypes ?? [])
        {
            if (type == MediaTypes.Svg.MimeType)
            {
                yield return new ValidationResult($"An SVG is allowed by {nameof(Svg)}, not by the list.", [nameof(AllowedTypes)]);
            }
            else if (MediaTypes.Allowable.All(known => known.MimeType != type))
            {
                yield return new ValidationResult($"'{type}' is not a type the plugin reads from bytes: {string.Join(", ", MediaTypes.Allowable.Select(known => known.MimeType))}.", [nameof(AllowedTypes)]);
            }
        }

        var widths = ResponsiveWidths ?? [];
        if (widths.Count > MaxResponsiveWidths)
        {
            yield return new ValidationResult($"There are at most {MaxResponsiveWidths} responsive widths.", [nameof(ResponsiveWidths)]);
        }

        if (widths.Any(width => width is < 1 or > MaxResponsiveWidth))
        {
            yield return new ValidationResult($"A responsive width is from 1 to {MaxResponsiveWidth}.", [nameof(ResponsiveWidths)]);
        }

        if (widths.Distinct().Count() != widths.Count)
        {
            yield return new ValidationResult("A responsive width is given once.", [nameof(ResponsiveWidths)]);
        }
    }
}

public enum SvgHandling
{
    // Every SVG is refused.
    Refuse,

    // Scripts, event handlers, foreignObject and javascript: URLs are taken out, and the rest is stored.
    Sanitize,
}
