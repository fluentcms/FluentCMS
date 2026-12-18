namespace FluentCMS.Rendering;

// What RichTextLoader read for the references of rich text: the path of each linked entry and the image of each media node.
public sealed class ResolvedReferences
{
    private readonly IReadOnlyDictionary<(string Type, Guid Id), string> paths;
    private readonly IReadOnlyDictionary<Guid, ImageAsset> images;

    internal ResolvedReferences(IReadOnlyDictionary<(string Type, Guid Id), string> paths, IReadOnlyDictionary<Guid, ImageAsset> images)
    {
        this.paths = paths;
        this.images = images;
    }

    // The path its route gives a linked entry. Null for a type with no route, and for an entry that is not published in the
    // locale, whose route fields are empty or that could not be read.
    public string? PathOf(string type, Guid id) => type is null ? null : paths.GetValueOrDefault((type, id));

    // Null for an asset that is not a public image or that could not be read.
    public ImageAsset? ImageOf(Guid id) => images.GetValueOrDefault(id);
}
