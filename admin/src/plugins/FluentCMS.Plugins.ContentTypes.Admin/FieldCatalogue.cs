using System.Diagnostics.CodeAnalysis;
using FluentCMS.Components;
using FluentCMS.Plugins.ContentTypes.Admin.Api;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// What a field type offers in the builder. The host lists the types with their settings and what a value of each is
// (schema/field-types). The rest is known here for the types of FluentCMS alone; a type of a plugin gets what the host says of it.
public sealed record FieldTypeInfo(string Name)
{
    public FlIconDefinition? Icon { get; init; }

    // Up to three characters, where no icon says what the type is.
    public string? Mark { get; init; }

    public bool BuiltIn { get; init; } = true;

    public bool Unique { get; init; }

    public bool Indexed { get; init; }

    public bool Searchable { get; init; }

    // What a length counts, as the key of its text: Characters, Blocks, Items or Entries.
    public string? Length { get; init; }

    public bool Pattern { get; init; }

    public bool Range { get; init; }

    public bool Placeholder { get; init; }

    public bool Default { get; init; }

    // A length counts the items of a field that holds several.
    public bool LengthOfSeveral { get; init; }

    public bool Tall { get; init; }

    // Boolean, integer or decimal where a value is one, string for a type of a plugin that says so, or null where it is not known.
    public string? ValueKind { get; init; }

    public bool SupportsMultiple { get; init; }

    public bool AcceptsAnySetting { get; init; }

    public IReadOnlyList<FieldTypeSetting> Settings { get; init; } = [];

    public string Shown => Mark ?? (Name.Length > 1 ? char.ToUpperInvariant(Name[0]) + Name[1..2] : Name);
}

[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The members name the types of field a host offers.")]
public sealed class FieldCatalogue
{
    public const string Text = "text";
    public const string LongText = "longText";
    public const string RichText = "richText";
    public const string Slug = "slug";
    public const string Email = "email";
    public const string Url = "url";
    public const string Integer = "integer";
    public const string Decimal = "decimal";
    public const string Boolean = "boolean";
    public const string Date = "date";
    public const string DateTime = "dateTime";
    public const string Select = "select";
    public const string Relation = "relation";
    public const string Media = "media";
    public const string Component = "component";
    public const string Blocks = "blocks";
    public const string Json = "json";

    private const string Characters = "Characters";

    private static readonly FieldTypeInfo[] Known =
    [
        new(Text) { Mark = "Aa", Unique = true, Indexed = true, Searchable = true, Length = Characters, Pattern = true, Default = true, Placeholder = true },
        new(LongText) { Mark = "¶", Searchable = true, Length = Characters, Pattern = true, Default = true, Placeholder = true, Tall = true },
        new(RichText) { Icon = FlIcons.Bold, Searchable = true, Length = Characters, Tall = true },
        new(Slug) { Icon = FlIcons.Link, Unique = true, Indexed = true, Length = Characters, Pattern = true, Default = true },
        new(Email) { Icon = FlIcons.Mail, Unique = true, Indexed = true, Length = Characters, Pattern = true, Default = true, Placeholder = true },
        new(Url) { Icon = FlIcons.ExternalLink, Unique = true, Indexed = true, Length = Characters, Pattern = true, Default = true, Placeholder = true },
        new(Integer) { Mark = "12", Unique = true, Indexed = true, Range = true, Default = true, Placeholder = true, ValueKind = Integer },
        new(Decimal) { Mark = "1.5", Unique = true, Indexed = true, Range = true, Default = true, Placeholder = true, ValueKind = Decimal },
        new(Boolean) { Icon = FlIcons.CircleCheck, Indexed = true, Default = true, ValueKind = Boolean },
        new(Date) { Icon = FlIcons.Calendar, Unique = true, Indexed = true, Default = true },
        new(DateTime) { Icon = FlIcons.Clock, Unique = true, Indexed = true, Default = true },
        new(Select) { Icon = FlIcons.List, Unique = true, Indexed = true, Searchable = true, Default = true },
        new(Relation) { Icon = FlIcons.ArrowRight, Length = "Entries", LengthOfSeveral = true },
        new(Media) { Icon = FlIcons.Image },
        new(Component) { Icon = FlIcons.Box, Length = "Items", LengthOfSeveral = true, Tall = true },
        new(Blocks) { Icon = FlIcons.Layers, Length = "Blocks", Tall = true },
        new(Json) { Mark = "{ }", Tall = true },
    ];

    private static readonly (string Group, string[] Types)[] KnownGroups =
    [
        ("Text", [Text, LongText, RichText, Slug, Email, Url]),
        ("Values", [Integer, Decimal, Boolean, Date, DateTime, Select]),
        ("Other", [Relation, Media, Component, Blocks]),
        ("Programs", [Json]),
    ];

    private readonly IReadOnlyList<FieldTypeInfo> offered;

    public FieldCatalogue(IReadOnlyList<FieldTypeItem>? items)
    {
        IsRefused = items is null;
        offered = [.. (items ?? []).Select(Offered)];
    }

    // The caller may not read which types the host has.
    public bool IsRefused { get; }

    // The groups of the palette, each with the types this host has, and last those a plugin added.
    public IReadOnlyList<(string Group, IReadOnlyList<FieldTypeInfo> Types)> Groups =>
    [
        .. KnownGroups
            .Select(group => (group.Group, Types: (IReadOnlyList<FieldTypeInfo>)[.. group.Types.Select(name => offered.FirstOrDefault(type => type.Name == name)).OfType<FieldTypeInfo>()]))
            .Append(("Plugin", [.. offered.Where(type => !type.BuiltIn)]))
            .Where(group => group.Types.Count > 0),
    ];

    // Also of a type the host does not have any more, whose fields still show.
    public FieldTypeInfo Of(string type) => offered.FirstOrDefault(known => known.Name == type) ?? Info(type);

    private static FieldTypeInfo Offered(FieldTypeItem item)
    {
        var info = Info(item.Name) with
        {
            SupportsMultiple = item.SupportsMultiple,
            AcceptsAnySetting = item.AcceptsAnySetting,
            Settings = item.Settings,
        };

        // An index of a type made here holds the values of a column only.
        return info.BuiltIn ? info : info with
        {
            Unique = item.SupportsUnique == true,
            Indexed = item.SupportsIndexed == true && item.Storage == "column",
            Length = item.SupportsLength == true ? Characters : null,
            ValueKind = item.ValueKind,
        };
    }

    private static FieldTypeInfo Info(string name) => Known.FirstOrDefault(type => type.Name == name) ?? new FieldTypeInfo(name) { BuiltIn = false };
}
