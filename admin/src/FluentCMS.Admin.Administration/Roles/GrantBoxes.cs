namespace FluentCMS.Admin.Administration.Roles;

// What the box of one permission or pattern shows (A14): no grant; given by a pattern of the role without a grant of its own;
// one grant of exactly that name, with or without limits; or more than one, which the server allows when their limits differ.
internal enum BoxState
{
    Empty,
    Given,
    Granted,
    Several,
}

internal sealed record GrantBox(string Permission, BoxState State, IReadOnlyList<GrantDraft> Grants, IReadOnlyList<string> GivenBy)
{
    public GrantDraft? Single => State == BoxState.Granted ? Grants[0] : null;

    public bool Limited => Single is { } grant && grant.Identity != grant.Permission;

    public bool Refused => Grants.Any(grant => grant.Refused);
}

// The kinds of permission the editor shows in tabs (A13); a grant no tab has a box for is under "All grants" only.
internal enum GrantTab
{
    Content,
    Core,
    Plugins,
    Settings,
    All,
}

// The grid and the check lists of a role as a view over its draft (A12 to A16): a box reads the grants of exactly its name, and
// a tick adds or takes away one grant of that name; nothing else of the draft changes. A grant's identity is its permission and
// its limits, so a cell with two grants, a cell covered by a pattern that also has its own grant, a pattern outside the grid
// and a name the catalogue does not list are each kept as they were read. A limited grant taken away by a clear is kept in
// cleared, and a tick of its box puts it back with its limits, until the draft is replaced by a save.
internal sealed class GrantBoxes(List<GrantDraft> grants, GrantCatalogue catalogue, Dictionary<string, GrantDraft>? cleared = null)
{
    // The columns of the grid, in the order the mockups draw them.
    public static readonly IReadOnlyList<string> Operations = ["read", "create", "update", "delete", "publish", "unpublish", "restore", "purge"];

    private const string Wildcard = "*";

    public List<GrantDraft> Grants => grants;

    // The content types of the catalogue, in its order: the rows of the grid.
    public IReadOnlyList<string> Types { get; } =
    [
        .. catalogue.Entries.Where(entry => entry.Source == GrantCatalogue.Content)
            .Select(entry => entry.Name.Split('.'))
            .Where(segments => segments is ["content", _, _])
            .Select(segments => segments[1])
            .Distinct(StringComparer.Ordinal),
    ];

    // The operations the grid has a column for: those the catalogue offers for a type, and those a grant of the grid names.
    public IReadOnlyList<string> Columns =>
    [
        .. Operations.Where(operation => Types.Any(type => Offers(type, operation))
            || grants.Any(grant => InGrid(grant.Permission) && grant.Permission.Split('.')[2] == operation)),
    ];

    // Whether a cell of a type has a box: the catalogue lists its permission, or the role grants it.
    public bool Offers(string type, string operation) =>
        catalogue.Entry(Cell(type, operation)) is not null || grants.Any(grant => grant.Permission == Cell(type, operation));

    // A cell of the grid: a type or every type (null), by an operation or every action (null).
    public static string Cell(string? type, string? operation) => $"content.{type ?? Wildcard}.{operation ?? Wildcard}";

    public GrantBox Box(string permission)
    {
        List<GrantDraft> own = [.. grants.Where(grant => grant.Permission == permission)];
        if (own.Count > 1)
        {
            return new(permission, BoxState.Several, own, []);
        }

        if (own.Count == 1)
        {
            return new(permission, BoxState.Granted, own, []);
        }

        List<string> givenBy = [.. grants.Select(grant => grant.Permission).Where(name => Covers(name, permission)).Distinct(StringComparer.Ordinal)];
        return new(permission, givenBy.Count > 0 ? BoxState.Given : BoxState.Empty, [], givenBy);
    }

    // A tick adds a grant of exactly the name beside any pattern that gives it: the limited one cleared before, or one without
    // limits; clearing the box takes away the one grant of the name. A box of several grants has no tick: its grants are changed
    // one by one.
    public GrantDraft? Tick(string permission, bool on)
    {
        var box = Box(permission);
        if (on && box.State is BoxState.Empty or BoxState.Given)
        {
            GrantDraft? kept = null;
            var added = cleared?.Remove(permission, out kept) == true ? kept! : new GrantDraft(permission, null);
            grants.Add(added);
            return added;
        }

        if (!on && box.Single is { } single)
        {
            grants.Remove(single);
            if (cleared is not null && box.Limited)
            {
                cleared[permission] = single;
            }
            else
            {
                cleared?.Remove(permission);
            }

            return single;
        }

        return null;
    }

    // Whether a pattern names what a permission or a narrower pattern names, segment by segment as the server matches: * alone
    // is every permission, and a * in place of a segment stands for any one segment, a * included.
    public static bool Covers(string pattern, string permission)
    {
        if (pattern == permission || !pattern.Contains(Wildcard, StringComparison.Ordinal))
        {
            return false;
        }

        if (pattern == Wildcard)
        {
            return true;
        }

        var wanted = pattern.Split('.');
        var named = permission.Split('.');
        return wanted.Length == named.Length && wanted.Zip(named).All(pair => pair.First == Wildcard || pair.First == pair.Second);
    }

    // A cell of the grid: content.{type}.{operation} of a type of the catalogue or every type, and of one of the eight operations
    // or every action.
    public bool InGrid(string permission) =>
        permission.Split('.') is ["content", var type, var operation]
        && (type == Wildcard || Types.Contains(type, StringComparer.Ordinal))
        && (operation == Wildcard || Operations.Contains(operation, StringComparer.Ordinal));

    // The tab whose box a grant has: the grid's, or the check list of its source; All for a grant no tab has a box for.
    public GrantTab TabOf(string permission)
    {
        if (InGrid(permission))
        {
            return GrantTab.Content;
        }

        return catalogue.Entry(permission)?.Source switch
        {
            null => GrantTab.All,
            GrantCatalogue.Content => GrantTab.All,
            GrantCatalogue.Plugin => GrantTab.Plugins,
            GrantCatalogue.Settings => GrantTab.Settings,
            _ => GrantTab.Core,
        };
    }

    public int CountIn(GrantTab tab) => tab == GrantTab.All ? grants.Count : grants.Count(grant => TabOf(grant.Permission) == tab);

    // The patterns no box is drawn for, such as *, media.* or *.manage, named above the tabs (A16).
    public IReadOnlyList<string> Wider =>
        [.. grants.Select(grant => grant.Permission).Where(name => name.Contains(Wildcard, StringComparison.Ordinal) && !InGrid(name)).Distinct(StringComparer.Ordinal)];

    // The entries of the check list of a tab, in the catalogue's order; the core tab also lists a source the admin does not know.
    public IReadOnlyList<PermissionRecord> Listed(GrantTab tab) =>
    [
        .. catalogue.Entries.Where(entry => tab switch
        {
            GrantTab.Core => entry.Source is not (GrantCatalogue.Content or GrantCatalogue.Plugin or GrantCatalogue.Settings),
            GrantTab.Plugins => entry.Source == GrantCatalogue.Plugin,
            GrantTab.Settings => entry.Source == GrantCatalogue.Settings,
            _ => false,
        }),
    ];

    // Whether a grant of the name has limits, so that a box it gives says so.
    public bool HasLimits(string permission) => grants.Any(grant => grant.Permission == permission && grant.Identity != grant.Permission);

    // The grants whose limits narrow them, in the order read (A18).
    public IReadOnlyList<GrantDraft> Limited => [.. grants.Where(grant => grant.Identity != grant.Permission)];

    // The tab that holds the first grant the server refused, so that the editor opens on it (A20); null when none is refused.
    public GrantTab? RefusedTab => grants.FirstOrDefault(grant => grant.Refused) is { } refused ? TabOf(refused.Permission) : null;
}
