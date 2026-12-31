using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Plugins.ContentTypes.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// What every screen of the half reads first: the types, retired ones too, the field types this host offers, and for a caller
// who may ask for one the deletions that have not ended.
public sealed record TypesData(TypeList List, FieldCatalogue Catalogue, TypeNames Names, IReadOnlyList<Deletion> Deletions)
{
    public IEnumerable<TypeSummary> InUse => List.Items.Where(type => !type.Retired);

    public bool IsFull => List.Limits.Types.Used >= List.Limits.Types.Max;

    public Deletion? DeletionOf(string? typeId) => Deletions.FirstOrDefault(deletion => deletion.FieldId is null && deletion.TypeId == typeId);

    public static async Task<TypesData> ReadAsync(IManagementApi api, IAdminSchema schema, bool mayDelete, CancellationToken cancellationToken)
    {
        var list = api.GetTypesAsync(retired: true, cancellationToken);
        var types = ReadFieldTypesAsync(api, cancellationToken);
        var deletions = mayDelete ? ReadDeletionsAsync(api, cancellationToken) : Task.FromResult<IReadOnlyList<Deletion>>([]);
        await Task.WhenAll(list, types, deletions);
        SchemaDescription? served = null;
        try
        {
            served = await schema.GetSchemaAsync(cancellationToken);
        }
        catch (Exception exception) when (TypesProblems.IsFailure(exception))
        {
            // Without the schema a type of the host's code shows its name as words.
        }

        var items = await list;
        return new TypesData(items, new FieldCatalogue(await types), new TypeNames(items.Items, served, schema), await deletions);
    }

    // They need schema.read, which a caller may lack beside types.read: null then, and only the builder misses them.
    private static async Task<IReadOnlyList<FieldTypeItem>?> ReadFieldTypesAsync(IManagementApi api, CancellationToken cancellationToken)
    {
        try
        {
            return await api.GetFieldTypesAsync(cancellationToken);
        }
        catch (ApiProblemException exception) when (exception.Problem.Status == 403)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<Deletion>> ReadDeletionsAsync(IManagementApi api, CancellationToken cancellationToken)
    {
        try
        {
            return [.. (await api.GetDeletionsAsync(cancellationToken)).Items.Where(deletion => deletion.State != Deletion.Done)];
        }
        catch (Exception exception) when (TypesProblems.IsFailure(exception) && !cancellationToken.IsCancellationRequested)
        {
            // The types say themselves that they are being deleted, and the jobs say why one stopped.
            return [];
        }
    }
}

// What the caller may do, with which each action shows or not; the server decides.
public sealed record TypeRights(bool Manage, bool Delete, bool Import)
{
    public static TypeRights Of(IAdminAccess access) => new(
        access.AllowsForInstance(TypesPermissions.Manage),
        access.AllowsForInstance(TypesPermissions.Delete),
        access.AllowsForInstance(TypesPermissions.Import));
}

// Whether the values of a component or a block stand in entries, which fixes what the values are stored by. The types that
// hold it say so, over the components and blocks between them.
internal static class HeldEntries
{
    private const int Depth = 3;

    public static async Task<(bool Any, TypeUse? Holder)> FindAsync(IManagementApi api, TypeDetail type, TypesData data, CancellationToken cancellationToken)
    {
        if (TypeKinds.HoldsEntries(type.Kind))
        {
            return (type.Entries?.Total > 0, null);
        }

        List<IReadOnlyList<TypeUse>> level = [type.UsedBy];
        for (var depth = 0; depth < Depth && level.Count > 0; depth++)
        {
            var uses = level.SelectMany(use => use).ToList();
            if (uses.FirstOrDefault(use => TypeKinds.HoldsEntries(use.Kind) && data.Names.Find(use.Kind, use.Type)?.Entries > 0) is { } holder)
            {
                return (true, holder);
            }

            level = [];
            foreach (var part in uses.Where(use => !TypeKinds.HoldsEntries(use.Kind)).DistinctBy(use => (use.Kind, use.Type)))
            {
                level.Add((await api.GetTypeAsync(part.Type, part.Kind, cancellationToken)).UsedBy);
            }
        }

        return (false, null);
    }
}
