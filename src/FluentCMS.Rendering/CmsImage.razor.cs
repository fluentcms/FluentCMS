using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;

namespace FluentCMS.Rendering;

// An <img> of an image of the CMS, with a srcset of the widths the CMS signs. It draws nothing for no image.
public sealed partial class CmsImage
{
    private const int LargestSourceWidth = 1280;

    private string? source;
    private string? sourceSet;
    private string? alt;
    private int? width;
    private int? height;

    [Inject]
    private IOptions<RenderingOptions> Options { get; set; } = default!;

    [Parameter, EditorRequired]
    public ImageAsset? Image { get; set; }

    // The sizes of the srcset, as the page lays the image out.
    [Parameter]
    public string Sizes { get; set; } = "100vw";

    // In place of the asset's alternative text; empty marks the image decorative.
    [Parameter]
    public string? Alt { get; set; }

    // A preset of the site, for its cropped aspect ratio. An image without it is drawn as with no preset.
    [Parameter]
    public string? Preset { get; set; }

    // Written after the component's own, so loading="eager", a class or the dimensions of a preset replace or add to them.
    [Parameter(CaptureUnmatchedValues = true)]
    public IReadOnlyDictionary<string, object>? Attributes { get; set; }

    protected override void OnParametersSet()
    {
        (source, sourceSet, width, height, alt) = (null, null, null, null, null);
        if (Image is not { } image)
        {
            return;
        }

        if (Preset is not null && Resolve(image.Urls.Presets?.GetValueOrDefault(Preset)) is { } preset)
        {
            // The preset may crop, so the asset's dimensions would give the wrong shape.
            source = preset;
        }
        else
        {
            // Sources is null where a JSON "sources": null or a hand-built asset says so.
            var sources = (image.Urls.Sources ?? [])
                .Select(candidate => (Url: Resolve(candidate.Url), candidate.Width))
                .Where(candidate => candidate.Url is not null)
                .ToList();
            source = sources.Where(candidate => candidate.Width <= LargestSourceWidth).OrderByDescending(candidate => candidate.Width).FirstOrDefault().Url
                ?? sources.OrderBy(candidate => candidate.Width).FirstOrDefault().Url
                ?? Resolve(image.Urls.Original);
            if (source is null)
            {
                return;
            }

            if (sources.Count > 0)
            {
                sourceSet = string.Join(", ", sources.Select(candidate => string.Create(CultureInfo.InvariantCulture, $"{candidate.Url} {candidate.Width}w")));
            }

            if (image is { Width: > 0, Height: > 0 })
            {
                (width, height) = (image.Width, image.Height);
            }
        }

        // With no text at all the attribute is left out, so that an audit finds the image instead of reading it as decorative.
        alt = Alt ?? (string.IsNullOrWhiteSpace(image.Alt) ? null : image.Alt);
    }

    private string? Resolve(string? url) => MediaAddress.Resolve(Options.Value.MediaUrl, url);
}
