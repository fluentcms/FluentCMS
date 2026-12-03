using System.Globalization;
using FluentCMS.Admin.Api;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.Shell;

internal enum ShellSectionKind
{
    Collections,
    Singletons,
    Content,
    Media,
    Administration,
    Settings,
}

// A link of the sidebar: to a content type's list, or to a page of the menu.
internal sealed record ShellLink(string Href, SchemaTypeDescription? Type = null, AdminMenuEntry? Entry = null)
{
    public bool Global => string.Equals(Type?.Scope, "global", StringComparison.Ordinal);
}

internal sealed record ShellSection(ShellSectionKind Kind, IReadOnlyList<ShellLink> Links);

// The sections of the sidebar for the site of the context (spec 4.1): the collections and the singletons the user may read,
// in schema order, then the pages of the menu it may use. A section without links is left out.
internal static class ShellNavigation
{
    public static string ContentRoute(string type) => $"content/{Uri.EscapeDataString(type)}";

    // The types of the site's schema the user may read, in schema order.
    public static List<SchemaTypeDescription> ReadableTypes(AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. (context.Schema?.Types ?? []).Where(type => context.MayRead(type.Name))];
    }

    public static IReadOnlyList<ShellSection> Build(AdminContext context, AdminMenu menu)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(menu);

        var types = ReadableTypes(context);
        List<ShellSection> sections =
        [
            new(ShellSectionKind.Collections, [.. types.Where(type => type.Kind == "collection").Select(Link)]),
            new(ShellSectionKind.Singletons, [.. types.Where(type => type.Kind == "singleton").Select(Link)]),
        ];

        var entries = menu.Entries
            .Where(entry => entry.Area is { } area
                ? context.Allows(area)
                : (entry.Plugin is null || context.PluginEnabled(entry.Plugin)) && context.Allows(entry.Permission, entry.Item?.InstanceOnly == true))
            .OrderBy(entry => entry.Order)
            .ThenBy(entry => entry.Item?.LabelFor(CultureInfo.CurrentUICulture), StringComparer.CurrentCulture)
            .ToList();
        foreach (var (section, kind) in new[]
        {
            (AdminMenuSection.Content, ShellSectionKind.Content),
            (AdminMenuSection.Media, ShellSectionKind.Media),
            (AdminMenuSection.Administration, ShellSectionKind.Administration),
            (AdminMenuSection.Settings, ShellSectionKind.Settings),
        })
        {
            sections.Add(new(kind, [.. entries.Where(entry => entry.Section == section).Select(entry => new ShellLink(entry.Route, Entry: entry))]));
        }

        return [.. sections.Where(section => section.Links.Count > 0)];
    }

    public static string Label(ShellLink link, IStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(localizer);
        return link.Type is { } type ? AdminLabels.Type(type, localizer)
            : link.Entry!.Item is { } item ? item.LabelFor(CultureInfo.CurrentUICulture)
            : localizer[link.Entry.LabelKey];
    }

    // Whether the content locale shows no type the user may read while the site has others, where another locale may show some.
    // Without the schema the user reads no type anywhere, and until the access of the locale is read it is not known.
    public static bool NoContentInLocale(AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Status == ShellStatus.Ready && context.Schema is not null && context.AccessCurrent
            && context.ContentLocales.Count > 1 && ReadableTypes(context).Count == 0;
    }

    // The page shown in another content locale: a route change, so that a form with unsaved changes asks first (A-49).
    public static string LocaleHref(NavigationManager navigation, string locale)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        return navigation.GetUriWithQueryParameter("locale", locale);
    }

    // The language in itself, as a speaker of it looks for it.
    public static string LocaleName(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        try
        {
            var culture = CultureInfo.GetCultureInfo(code, predefinedOnly: true);
            var native = culture.NativeName;
            return native.Length == 0 ? code : culture.TextInfo.ToUpper(native[0]) + native[1..];
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    // The collections the user may create an entry in, in schema order.
    public static List<SchemaTypeDescription> CreatableCollections(AdminContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. ReadableTypes(context).Where(type => type.Kind == "collection" && context.ForType(type.Name)?.Create == true)];
    }

    // The schema gives a type no icon, so every collection has one and every singleton another. A half's item may name an
    // icon of the library's set, in its own spelling or in kebab case; one the admin does not know takes its section's.
    public static FlIconDefinition IconOf(ShellSectionKind kind, ShellLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return kind switch
        {
            ShellSectionKind.Collections => FlIcons.FileText,
            ShellSectionKind.Singletons => FlIcons.File,
            ShellSectionKind.Administration => FlIcons.Shield,
            ShellSectionKind.Settings => FlIcons.Settings,
            _ => Named(link.Entry?.Item?.Icon) ?? (kind == ShellSectionKind.Media ? FlIcons.Image : FlIcons.FileText),
        };
    }

    private static FlIconDefinition? Named(string? name) =>
        name?.Replace("-", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "IMAGE" => FlIcons.Image,
            "IMAGES" => FlIcons.Images,
            "SLIDERSHORIZONTAL" => FlIcons.SlidersHorizontal,
            "FILE" => FlIcons.File,
            "FILETEXT" => FlIcons.FileText,
            "FOLDER" => FlIcons.Folder,
            "TAG" => FlIcons.Tag,
            "SEARCH" => FlIcons.Search,
            "SPARKLES" => FlIcons.Sparkles,
            "BOT" => FlIcons.Bot,
            "PLUG" => FlIcons.Plug,
            "GLOBE" => FlIcons.Globe,
            "LAYERS" => FlIcons.Layers,
            "USERS" => FlIcons.Users,
            "KEYROUND" => FlIcons.KeyRound,
            "SEND" => FlIcons.Send,
            _ => null,
        };

    private static ShellLink Link(SchemaTypeDescription type) => new(ContentRoute(type.Name), type);
}
