namespace FluentCMS.Rendering;

// The references of rich text once read, by RichTextLoader or by the app: the path of each linked entry and the image of
// each media node.
public sealed class ResolvedReferences
{
    private readonly IReadOnlyDictionary<(string Type, Guid Id), string> paths;
    private readonly IReadOnlyDictionary<Guid, ImageAsset> images;

    // For a loader of the app's own and for tests of its components. A path is local to the site, as a route gives it. What
    // could not be read is left out. Both are copied.
    public ResolvedReferences(IReadOnlyDictionary<(string Type, Guid Id), string>? paths = null, IReadOnlyDictionary<Guid, ImageAsset>? images = null)
    {
        Dictionary<(string Type, Guid Id), string> checkedPaths = [];
        foreach (var ((type, id), path) in paths ?? checkedPaths)
        {
            if (string.IsNullOrWhiteSpace(type))
            {
                throw new ArgumentException($"The type of the entry {id} is empty.", nameof(paths));
            }

            if (!ContentRoute.IsLocalPath(path))
            {
                throw new ArgumentException($"The path of '{type}' {id} is '{path}'; a path starts with a single '/'.", nameof(paths));
            }

            checkedPaths[(type, id)] = path;
        }

        Dictionary<Guid, ImageAsset> checkedImages = [];
        foreach (var (id, image) in images ?? checkedImages)
        {
            checkedImages[id] = image ?? throw new ArgumentException($"The image of the asset {id} is null; leave it out.", nameof(images));
        }

        this.paths = checkedPaths;
        this.images = checkedImages;
    }

    // The path its route gives a linked entry. Null for a type with no route, and for an entry that is not published in the
    // locale, whose route fields are empty or that could not be read.
    public string? PathOf(string type, Guid id) => type is null ? null : paths.GetValueOrDefault((type, id));

    // Null for an asset that is not a public image or that could not be read.
    public ImageAsset? ImageOf(Guid id) => images.GetValueOrDefault(id);
}
