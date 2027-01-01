using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.Json;
using FluentCMS.Admin.Actions;
using FluentCMS.Admin.Fields;
using FluentCMS.Admin.Lists;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Plugins;

/// <summary>
/// The test helper of an admin half: it reads the contributions the attributes of the half's assembly declare and compares
/// them with the hand-written <c>fluentcms-admin.json</c>, so the half's tests fail when the two disagree. It reflects over
/// the whole assembly, so it is for tests and build steps and not for the app.
/// </summary>
public static class AdminPluginManifestCheck
{
    private const string Reflects = "Reads every type of the assembly; for tests and build steps, not for a trimmed app.";

    // The first segments of the admin's own routes (specification 3.2), which no plugin may be named after.
    private static readonly HashSet<string> ReservedSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "content", "settings", "account", "users", "roles", "api-keys", "members", "sites", "plugins", "jobs", "system", "authentication",
    };

    /// <summary>The manifest the attributes of an assembly declare, its contributions in the order of their classes' names.</summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <returns>The manifest.</returns>
    /// <exception cref="InvalidOperationException">The assembly names no plugin, or its plugin has no name.</exception>
    [RequiresUnreferencedCode(Reflects)]
    public static AdminPluginManifest FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var problems = new List<string>();
        return Describe(assembly, problems) ?? throw new InvalidOperationException(problems[0]);
    }

    /// <summary>
    /// The differences between a manifest file and the attributes of an assembly: a contribution missing from either, one
    /// whose route, field type, permission or other member differs, and a declaration the admin could not use, such as a
    /// page without its <c>@page</c> route.
    /// </summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestJson">The text of the half's <c>fluentcms-admin.json</c>.</param>
    /// <returns>One sentence per difference; none when the two agree.</returns>
    [RequiresUnreferencedCode(Reflects)]
    public static IReadOnlyList<string> Differences(Assembly assembly, string manifestJson) => Differences(assembly, manifestJson, null);

    /// <summary>
    /// The differences of <see cref="Differences(Assembly, string)"/>, and each text of a menu item's <c>labels</c>, or of a
    /// page's <c>titleLabels</c> or <c>groupLabels</c>, that is not the value of its key in the half's resources: the text for
    /// <c>en</c> is held to the neutral <c>.resx</c>, and the text for another culture to that culture's own <c>.resx</c> where
    /// it has the key. A key the neutral <c>.resx</c> does not have is named too.
    /// </summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestJson">The text of the half's <c>fluentcms-admin.json</c>.</param>
    /// <param name="resources">The marker class of the half's resources, which its pages read through <c>IStringLocalizer</c>.</param>
    /// <returns>One sentence per difference; none when the two agree.</returns>
    [RequiresUnreferencedCode(Reflects)]
    public static IReadOnlyList<string> Differences(Assembly assembly, string manifestJson, Type? resources)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var problems = new List<string>();
        var declared = Describe(assembly, problems);
        if (declared is not null)
        {
            try
            {
                var manifest = AdminPluginManifestJson.Read(manifestJson);
                if (WritesVersionZero(manifestJson))
                {
                    problems.Add($"manifestVersion is 0 in the manifest and this contract reads {AdminPluginManifest.CurrentManifestVersion}");
                }

                problems.AddRange(Compare(manifest, declared, ResourceCultures(assembly)));
                if (resources is not null)
                {
                    ResourceTexts(problems, manifest, resources);
                }
            }
            catch (JsonException unreadable)
            {
                problems.Add($"the manifest cannot be read: {unreadable.Message}");
            }
        }

        return problems;
    }

    /// <summary>The differences between a manifest file and the manifest the attributes of its assembly declare.</summary>
    /// <param name="manifest">The manifest of the file.</param>
    /// <param name="declared">The manifest of the assembly, from <see cref="FromAssembly"/>.</param>
    /// <returns>One sentence per difference; none when the two agree.</returns>
    public static IReadOnlyList<string> Compare(AdminPluginManifest manifest, AdminPluginManifest declared) => Compare(manifest, declared, []);

    /// <summary>
    /// The differences between a manifest file and the manifest the attributes of its assembly declare, and each menu item
    /// whose <c>labels</c>, or page whose <c>titleLabels</c> or <c>groupLabels</c>, has no text for a culture the half has
    /// resources in, since the shell shows them before the half loads.
    /// </summary>
    /// <param name="manifest">The manifest of the file.</param>
    /// <param name="declared">The manifest of the assembly, from <see cref="FromAssembly"/>.</param>
    /// <param name="resourceCultures">
    /// The cultures the half has resources in; <see cref="Differences(Assembly, string)"/> takes those of the satellite assemblies beside the
    /// half's assembly.
    /// </param>
    /// <returns>One sentence per difference; none when the two agree.</returns>
    public static IReadOnlyList<string> Compare(AdminPluginManifest manifest, AdminPluginManifest declared, IReadOnlyCollection<string> resourceCultures)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(declared);
        ArgumentNullException.ThrowIfNull(resourceCultures);
        var differences = new List<string>();

        if (manifest.ManifestVersion != AdminPluginManifest.CurrentManifestVersion)
        {
            differences.Add($"manifestVersion is {manifest.ManifestVersion} in the manifest and this contract reads {AdminPluginManifest.CurrentManifestVersion}");
        }

        CompareMember(differences, "name", declared.Name, manifest.Name);
        CompareMember(differences, "version", declared.Version, manifest.Version);
        CompareMember(differences, "adminRange", declared.AdminRange, manifest.AdminRange);
        CompareMember(differences, "assembly", declared.Assembly, manifest.Assembly);
        NullEntries(differences, "pages", manifest.Pages);
        NullEntries(differences, "menuItems", manifest.MenuItems);
        LabelTexts(differences, manifest);
        LabelCultures(differences, manifest, resourceCultures);
        NullEntries(differences, "settingsPages", manifest.SettingsPages);
        NullEntries(differences, "fieldEditors", manifest.FieldEditors);
        NullEntries(differences, "listCells", manifest.ListCells);
        NullEntries(differences, "bulkActions", manifest.BulkActions);
        NullEntries(differences, "fieldActions", manifest.FieldActions);
        NullEntries(differences, "entryPanels", manifest.EntryPanels);
        NullEntries(differences, "widgets", manifest.Widgets);
        NullEntries(differences, "services", manifest.Services);
        CompareItems(differences, Items(declared), Items(manifest));
        return differences;
    }

    /// <summary>
    /// The field types that more than one of an app's admin halves gives an editor, or a list cell, for. The admin does not
    /// refuse them: a site uses the one of the first half by name whose plugin is enabled in it, and the browser's console
    /// names them once with a warning.
    /// </summary>
    /// <param name="halves">The manifests of the app's halves.</param>
    /// <returns>One sentence per field type and kind; none when no two halves give the same.</returns>
    public static IReadOnlyList<string> Conflicts(IEnumerable<AdminPluginManifest> halves)
    {
        ArgumentNullException.ThrowIfNull(halves);
        var all = halves.ToList();
        return
        [
            .. HalfConflicts.Of(all, half => half.FieldEditors).Select(conflict => $"the field type {conflict.FieldType} has an editor in each of {string.Join(", ", conflict.Halves)}"),
            .. HalfConflicts.Of(all, half => half.ListCells).Select(conflict => $"the field type {conflict.FieldType} has a list cell in each of {string.Join(", ", conflict.Halves)}"),
        ];
    }

    /// <summary>Fails when a manifest file and the attributes of an assembly disagree.</summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestJson">The text of the half's <c>fluentcms-admin.json</c>.</param>
    /// <exception cref="InvalidOperationException">The two disagree; the message names each difference on a line of its own.</exception>
    [RequiresUnreferencedCode(Reflects)]
    public static void Verify(Assembly assembly, string manifestJson) => Verify(assembly, manifestJson, null);

    /// <summary>
    /// Fails when a manifest file and the attributes of an assembly disagree, or a text of the manifest is not the value of
    /// its key in the half's resources, as <see cref="Differences(Assembly, string, Type)"/> tells.
    /// </summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestJson">The text of the half's <c>fluentcms-admin.json</c>.</param>
    /// <param name="resources">The marker class of the half's resources.</param>
    /// <exception cref="InvalidOperationException">The two disagree; the message names each difference on a line of its own.</exception>
    [RequiresUnreferencedCode(Reflects)]
    public static void Verify(Assembly assembly, string manifestJson, Type? resources)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var differences = Differences(assembly, manifestJson, resources);
        if (differences.Count > 0)
        {
            throw new InvalidOperationException(
                $"{AdminPluginManifest.FileName} and the attributes of {assembly.GetName().Name} disagree:{Environment.NewLine}{string.Join(Environment.NewLine, differences)}");
        }
    }

    /// <summary>Fails when a manifest file and the attributes of an assembly disagree.</summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestPath">The path of the half's <c>fluentcms-admin.json</c>.</param>
    /// <exception cref="InvalidOperationException">The two disagree; the message names each difference on a line of its own.</exception>
    [RequiresUnreferencedCode(Reflects)]
    public static void VerifyFile(Assembly assembly, string manifestPath) => Verify(assembly, File.ReadAllText(manifestPath));

    /// <summary>
    /// Fails when a manifest file and the attributes of an assembly disagree, or a text of the manifest is not the value of
    /// its key in the half's resources, as <see cref="Differences(Assembly, string, Type)"/> tells.
    /// </summary>
    /// <param name="assembly">The assembly of the half.</param>
    /// <param name="manifestPath">The path of the half's <c>fluentcms-admin.json</c>.</param>
    /// <param name="resources">The marker class of the half's resources.</param>
    /// <exception cref="InvalidOperationException">The two disagree; the message names each difference on a line of its own.</exception>
    [RequiresUnreferencedCode(Reflects)]
    public static void VerifyFile(Assembly assembly, string manifestPath, Type? resources) => Verify(assembly, File.ReadAllText(manifestPath), resources);

    [RequiresUnreferencedCode(Reflects)]
    private static AdminPluginManifest? Describe(Assembly assembly, List<string> problems)
    {
        var assemblyName = assembly.GetName().Name ?? "";
        var pluginType = assembly.GetCustomAttribute<FluentCmsAdminPluginAttribute>()?.PluginType;
        if (pluginType is null)
        {
            problems.Add($"{assemblyName} names no plugin: add [assembly: FluentCmsAdminPlugin(typeof(...))]");
            return null;
        }

        var plugin = pluginType.GetCustomAttribute<FluentCmsAdminPluginAttribute>();
        if (plugin?.Name is null)
        {
            problems.Add($"{pluginType.FullName} has no name: add [FluentCmsAdminPlugin(\"...\")] to the class");
            return null;
        }

        if (ReservedSegments.Contains(plugin.Name))
        {
            problems.Add($"the plugin's name '{plugin.Name}' is a reserved first segment of the admin's routes");
        }

        if (plugin.AdminRange is null)
        {
            problems.Add($"{pluginType.FullName} names no AdminRange, the range of FluentCMS.Admin.Abstractions the half was built for");
        }
        else if (!AdminVersionRange.TryParse(plugin.AdminRange, out _))
        {
            problems.Add($"AdminRange '{plugin.AdminRange}' of {pluginType.FullName} is not a range of versions, such as [1.0.0,2.0.0)");
        }

        var root = "/" + plugin.Name;
        if (!typeof(IAdminPlugin).IsAssignableFrom(pluginType))
        {
            problems.Add($"{pluginType.FullName} does not implement IAdminPlugin");
        }

        var pages = new List<AdminManifestPage>();
        var menuItems = new List<AdminManifestMenuItem>();
        var settingsPages = new List<AdminManifestSettingsPage>();
        var fieldEditors = new List<AdminManifestFieldComponent>();
        var listCells = new List<AdminManifestFieldComponent>();
        var bulkActions = new List<AdminManifestAction>();
        var fieldActions = new List<AdminManifestFieldAction>();
        var entryPanels = new List<AdminManifestEntryPanel>();
        var widgets = new List<AdminManifestWidget>();
        var services = new List<AdminManifestService>();

        foreach (var type in assembly.GetTypes().OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            var name = type.FullName ?? type.Name;
            var typePages = type.GetCustomAttributes<AdminPageAttribute>().ToList();
            var routes = type.GetCustomAttributes<RouteAttribute>().Select(route => route.Template).ToHashSet(StringComparer.Ordinal);
            foreach (var page in typePages)
            {
                if (!routes.Contains(page.Route))
                {
                    problems.Add($"page '{page.Route}' of {name}: the component has no @page of that route, so the router cannot find it");
                }

                if (!page.Route.Equals(root, StringComparison.OrdinalIgnoreCase) && !page.Route.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"page '{page.Route}' of {name}: the route is not {root} or below it");
                }

                if (DottedLastSegment(page.Route))
                {
                    problems.Add($"page '{page.Route}' of {name}: its last segment has a dot, which a host takes for a file, so the page cannot be opened by its address");
                }

                if (page.InstanceOnly && page.Permission is null)
                {
                    problems.Add($"page '{page.Route}' of {name}: InstanceOnly needs a Permission for the user to hold for the instance, and without one the shell shows the page to no one");
                }

                if (page.AllResources && page.Permission is null)
                {
                    problems.Add($"page '{page.Route}' of {name}: AllResources needs a Permission for the user to hold with no limit to resources, and without one it does nothing");
                }

                if (page.InstanceOnly && page.AllResources)
                {
                    problems.Add($"page '{page.Route}' of {name}: InstanceOnly and AllResources together, of which the shell asks InstanceOnly alone; keep the one the page's calls need");
                }

                pages.Add(new AdminManifestPage { Type = name, Route = page.Route, Permission = page.Permission, InstanceOnly = page.InstanceOnly, AllResources = page.AllResources, Title = page.Title, Group = page.Group });
            }

            // The router hands a page its route values and not the route it matched, so the shell gates a page by every route
            // of its class whose parameters those values fit, and asks for what each of them needs (specification 2.6).
            var byRoute = typePages.OrderBy(page => page.Route, StringComparer.Ordinal).ToList();
            for (var first = 0; first < byRoute.Count; first++)
            {
                foreach (var second in byRoute.Skip(first + 1))
                {
                    var one = byRoute[first];
                    if ((one.Permission != second.Permission || one.InstanceOnly != second.InstanceOnly || one.AllResources != second.AllResources) && SameParameters(one.Route, second.Route))
                    {
                        problems.Add($"pages '{one.Route}' and '{second.Route}' of {name}: the router gives both routes the same parameters, so the shell asks for what each needs on either, and a caller who may open only one opens neither; give them one permission, or put them in two classes");
                    }
                }
            }

            // The shell gates a page by its [AdminPage], so a route without one would show in a site where the plugin is
            // disabled.
            foreach (var route in routes.Where(route => !typePages.Exists(page => page.Route == route)).Order(StringComparer.Ordinal))
            {
                problems.Add($"@page '{route}' of {name}: the component declares no [AdminPage] of that route, so the shell cannot gate it");
                if (!route.Equals(root, StringComparison.OrdinalIgnoreCase) && !route.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"@page '{route}' of {name}: the route is not {root} or below it");
                }
            }

            if (type.GetCustomAttribute<AdminMenuItemAttribute>() is { } item)
            {
                var page = item.Route is null
                    ? typePages.Count == 1 ? typePages[0] : null
                    : typePages.Find(candidate => candidate.Route == item.Route);
                if (page is null)
                {
                    problems.Add(item.Route is not null
                        ? $"menu item '{item.Label}' of {name}: the component declares no [AdminPage] of its Route '{item.Route}'"
                        : typePages.Count > 1
                            ? $"menu item '{item.Label}' of {name}: the component has several pages, so the item must name its Route"
                            : $"menu item '{item.Label}' of {name}: the component declares no [AdminPage] for it to link to");
                }
                else
                {
                    menuItems.Add(new AdminManifestMenuItem
                    {
                        Type = name,
                        Label = item.Label,
                        Route = page.Route,
                        Section = item.Section,
                        Icon = item.Icon,
                        Order = item.Order,
                        Permission = page.Permission,
                        InstanceOnly = page.InstanceOnly,
                        AllResources = page.AllResources,
                    });
                }
            }

            if (type.GetCustomAttribute<SettingsPageAttribute>() is { } settings)
            {
                Require<IComponent>(type, $"settings page '{settings.Area}'", problems);
                settingsPages.Add(new AdminManifestSettingsPage { Type = name, Area = settings.Area, AllResources = settings.AllResources });
            }

            foreach (var editor in type.GetCustomAttributes<FieldEditorAttribute>())
            {
                Require<FieldEditorBase>(type, $"field editor '{editor.FieldType}'", problems);
                fieldEditors.Add(new AdminManifestFieldComponent { Type = name, FieldType = editor.FieldType });
            }

            foreach (var cell in type.GetCustomAttributes<ListCellAttribute>())
            {
                Require<ListCellBase>(type, $"list cell '{cell.FieldType}'", problems);
                listCells.Add(new AdminManifestFieldComponent { Type = name, FieldType = cell.FieldType, Populate = cell.Populate });
            }

            if (type.GetCustomAttribute<BulkActionAttribute>() is { } bulkAction)
            {
                Require<BulkActionBase>(type, $"bulk action '{bulkAction.Name}'", problems);
                RequirePermission(bulkAction.AllResources, bulkAction.Permission, $"bulk action '{bulkAction.Name}' of {name}", problems);
                bulkActions.Add(new AdminManifestAction { Type = name, Name = bulkAction.Name, ContentTypes = bulkAction.ContentTypes, Permission = bulkAction.Permission, AllResources = bulkAction.AllResources });
            }

            if (type.GetCustomAttribute<FieldActionAttribute>() is { } fieldAction)
            {
                Require<FieldActionBase>(type, $"field action '{fieldAction.Name}'", problems);
                RequirePermission(fieldAction.AllResources, fieldAction.Permission, $"field action '{fieldAction.Name}' of {name}", problems);
                if (fieldAction.FieldsFrom is { } from && !FieldActionSource.TryParse(from, out _, out _))
                {
                    problems.Add($"field action '{fieldAction.Name}' of {name}: FieldsFrom '{from}' is not a read of the Management API and a member of its answer, such as ai/fields#fields");
                }

                fieldActions.Add(new AdminManifestFieldAction { Type = name, Name = fieldAction.Name, FieldTypes = fieldAction.FieldTypes, Permission = fieldAction.Permission, AllResources = fieldAction.AllResources, FieldsFrom = fieldAction.FieldsFrom });
            }

            if (type.GetCustomAttribute<EntryPanelAttribute>() is { } panel)
            {
                Require<EntryPanelBase>(type, $"entry panel '{panel.Name}'", problems);
                RequirePermission(panel.AllResources, panel.Permission, $"entry panel '{panel.Name}' of {name}", problems);
                entryPanels.Add(new AdminManifestEntryPanel { Type = name, Name = panel.Name, ContentTypes = panel.ContentTypes, Permission = panel.Permission, AllResources = panel.AllResources });
            }

            if (type.GetCustomAttribute<DashboardWidgetAttribute>() is { } widget)
            {
                Require<IComponent>(type, $"widget '{widget.Title}'", problems);
                RequirePermission(widget.AllResources, widget.Permission, $"widget '{widget.Title}' of {name}", problems);
                widgets.Add(new AdminManifestWidget { Type = name, Title = widget.Title, Size = widget.Size, Order = widget.Order, Permission = widget.Permission, AllResources = widget.AllResources, Role = widget.Role });
            }

            foreach (var service in type.GetCustomAttributes<AdminServiceAttribute>())
            {
                var serviceName = service.ServiceType.FullName ?? service.ServiceType.Name;
                if (!service.ServiceType.IsAssignableFrom(type))
                {
                    problems.Add($"service '{serviceName}' of {name}: the class does not implement it");
                }

                services.Add(new AdminManifestService { Type = name, Service = serviceName });
            }
        }

        var manifest = new AdminPluginManifest
        {
            Name = plugin.Name,
            Version = plugin.Version,
            AdminRange = plugin.AdminRange,
            Assembly = assemblyName,
            Pages = pages,
            MenuItems = menuItems,
            SettingsPages = settingsPages,
            FieldEditors = fieldEditors,
            ListCells = listCells,
            BulkActions = bulkActions,
            FieldActions = fieldActions,
            EntryPanels = entryPanels,
            Widgets = widgets,
            Services = services,
        };

        // The shell finds a contribution by its kind and its name, so two classes cannot share one.
        problems.AddRange(Items(manifest)
            .Where(item => item.Kind is not ("menu item" or "widget"))
            .GroupBy(item => (item.Kind, item.Key))
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key.Kind} {Quote(group.Key.Key)} is declared more than once: by {string.Join(" and ", group.Select(item => item.Type))}"));
        return manifest;
    }

    // Whether route values exist that both routes fit: each route's parameters that may not be absent are parameters of
    // the other, as the shell's PageRoutes reads them.
    private static bool SameParameters(string one, string other)
    {
        var first = Parameters(one);
        var second = Parameters(other);
        return first.All(parameter => parameter.Value || second.ContainsKey(parameter.Key))
            && second.All(parameter => parameter.Value || first.ContainsKey(parameter.Key));
    }

    // The admin's host serves the app for a last segment without a dot only (the nonfile constraint), as a static host does.
    private static bool DottedLastSegment(string route) =>
        route.Split('/', StringSplitOptions.RemoveEmptyEntries) is [.., var last] && last is not ['{', .., '}'] && last.Contains('.', StringComparison.Ordinal);

    // The parameters of a route by name, true for one that may be absent: optional, or a catch-all.
    private static Dictionary<string, bool> Parameters(string route)
    {
        var parameters = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in route.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is not ['{', .., '}'])
            {
                continue;
            }

            var parameter = segment[1..^1];
            var catchAll = parameter.StartsWith('*');
            parameter = parameter.TrimStart('*');
            var optional = catchAll || parameter.EndsWith('?');
            parameter = parameter.TrimEnd('?');
            var constraint = parameter.IndexOf(':', StringComparison.Ordinal);
            parameters[constraint < 0 ? parameter : parameter[..constraint]] = optional;
        }

        return parameters;
    }

    // A version of 0 reads as an absent one, so the text is asked.
    private static bool WritesVersionZero(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.TryGetProperty("manifestVersion", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == 0;
    }

    private static void NullEntries<T>(List<string> differences, string list, IReadOnlyList<T> entries)
        where T : class
    {
        if (entries.Any(entry => entry is null))
        {
            differences.Add($"{list} holds a null in the manifest");
        }
    }

    // The sidebar shows a menu item, and the breadcrumbs a page's title and group, before the half is loaded, so their texts
    // are in the manifest and not only in the half's resources.
    private static List<(string Owner, string Member, string Text, string Shows, IReadOnlyDictionary<string, string> Texts, string Key)> Texts(AdminPluginManifest manifest) =>
    [
        .. Present(manifest.MenuItems).Select(item => ($"menu item '{item.Label}' of {item.Type}", "labels", "label", "the sidebar shows", item.Labels, item.Label)),
        .. Present(manifest.Pages).Where(page => page.Title is not null).Select(page => ($"page '{page.Route}' of {page.Type}", "titleLabels", "title", "the breadcrumbs show", page.TitleLabels, page.Title!)),
        .. Present(manifest.Pages).Where(page => page.Group is not null).Select(page => ($"page '{page.Route}' of {page.Type}", "groupLabels", "group", "the breadcrumbs show", page.GroupLabels, page.Group!)),
    ];

    // The shell shows the manifest's text before the half loads and the half's pages its resource after, so the two are one text.
    private static void ResourceTexts(List<string> differences, AdminPluginManifest manifest, Type resources)
    {
        var manager = new ResourceManager(resources);
        foreach (var (owner, _, name, _, texts, key) in Texts(manifest))
        {
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            var neutral = Own(manager, CultureInfo.InvariantCulture, key);
            if (neutral is null)
            {
                differences.Add($"{owner}: the {name} '{key}' is not a key of {resources.Name}");
                continue;
            }

            foreach (var (culture, text) in texts.Where(pair => IsCulture(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var value = Own(manager, CultureInfo.GetCultureInfo(culture), key);
                if (value is null && string.Equals(culture, AdminManifestMenuItem.NeutralCulture, StringComparison.OrdinalIgnoreCase))
                {
                    value = neutral;
                }

                if (value is not null && !string.Equals(text, value, StringComparison.Ordinal))
                {
                    differences.Add($"{owner}: the {name} for '{culture}' is '{text}' in the manifest and '{value}' in {resources.Name}");
                }
            }
        }
    }

    // The value of a key in the resources of the culture itself, without falling back to a parent.
    private static string? Own(ResourceManager manager, CultureInfo culture, string key)
    {
        try
        {
            return manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)?.GetString(key);
        }
        catch (MissingManifestResourceException)
        {
            return null;
        }
    }

    private static void LabelTexts(List<string> differences, AdminPluginManifest manifest)
    {
        foreach (var page in Present(manifest.Pages))
        {
            if (page.Title is null && page.TitleLabels.Count > 0)
            {
                differences.Add($"page '{page.Route}' of {page.Type}: titleLabels without a title, which the breadcrumbs never show");
            }

            if (page.Group is null && page.GroupLabels.Count > 0)
            {
                differences.Add($"page '{page.Route}' of {page.Type}: groupLabels without a group, which the breadcrumbs never show");
            }
        }

        foreach (var (owner, member, name, shows, texts, _) in Texts(manifest))
        {
            if (!texts.TryGetValue(AdminManifestMenuItem.NeutralCulture, out var neutral) || string.IsNullOrWhiteSpace(neutral))
            {
                differences.Add($"{owner}: {member} has no text for '{AdminManifestMenuItem.NeutralCulture}', which {shows} when it has none of the interface culture");
            }

            foreach (var (culture, text) in texts)
            {
                if (!IsCulture(culture))
                {
                    differences.Add($"{owner}: {member} names '{culture}', which is not a culture");
                }
                else if (string.IsNullOrWhiteSpace(text) && culture != AdminManifestMenuItem.NeutralCulture)
                {
                    differences.Add($"{owner}: the {name} for '{culture}' is empty");
                }
            }
        }
    }

    // A text of the culture or of a parent of it other than the neutral culture, which the shell would show in its place.
    private static void LabelCultures(List<string> differences, AdminPluginManifest manifest, IReadOnlyCollection<string> cultures)
    {
        foreach (var (owner, member, _, _, texts, _) in Texts(manifest))
        {
            foreach (var culture in cultures.Where(IsCulture).Order(StringComparer.Ordinal))
            {
                var covered = false;
                for (var current = System.Globalization.CultureInfo.GetCultureInfo(culture); !covered && current.Name.Length > 0; current = current.Parent)
                {
                    covered = current.Name != AdminManifestMenuItem.NeutralCulture
                        && texts.Any(label => string.Equals(label.Key, current.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(label.Value));
                }

                if (!covered)
                {
                    differences.Add($"{owner}: {member} has no text for '{culture}', a culture the half has resources in");
                }
            }
        }
    }

    // The cultures of the satellite assemblies beside the half's assembly, as a build or a test's output holds them.
    private static List<string> ResourceCultures(Assembly assembly)
    {
        var location = assembly.Location;
        var directory = string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
        if (directory is null || !Directory.Exists(directory))
        {
            return [];
        }

        var satellite = $"{assembly.GetName().Name}.resources.dll";
        return [.. Directory.EnumerateDirectories(directory)
            .Where(culture => File.Exists(Path.Combine(culture, satellite)))
            .Select(culture => Path.GetFileName(culture))];
    }

    private static bool IsCulture(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        try
        {
            return System.Globalization.CultureInfo.GetCultureInfo(name, predefinedOnly: true).Name.Length > 0;
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return false;
        }
    }

    private static IEnumerable<T> Present<T>(IReadOnlyList<T> entries)
        where T : class => entries.Where(entry => entry is not null);

    private static void RequirePermission(bool allResources, string? permission, string contribution, List<string> problems)
    {
        if (allResources && permission is null)
        {
            problems.Add($"{contribution}: AllResources needs a Permission for the user to hold with no limit to resources, and without one it does nothing");
        }
    }

    private static void Require<TBase>(Type type, string contribution, List<string> problems)
    {
        if (!typeof(TBase).IsAssignableFrom(type))
        {
            problems.Add($"{contribution} of {type.FullName}: the class does not derive from {typeof(TBase).Name}");
        }
    }

    // Every contribution of a manifest in one shape: its kind, its class, the member that names it, and its other members.
    private static List<Item> Items(AdminPluginManifest manifest) =>
    [
        .. Present(manifest.Pages).Select(page => new Item("page", page.Type, "route", page.Route,
        [
            ("permission", page.Permission), ("instanceOnly", Flag(page.InstanceOnly)), ("allResources", Flag(page.AllResources)), ("title", page.Title), ("group", page.Group),
        ])),
        .. Present(manifest.MenuItems).Select(item => new Item("menu item", item.Type, "label", item.Label,
        [
            ("route", item.Route), ("section", ManifestNames.Of(item.Section)), ("icon", item.Icon), ("order", Text(item.Order)), ("permission", item.Permission),
            ("instanceOnly", Flag(item.InstanceOnly)), ("allResources", Flag(item.AllResources)),
        ])),
        .. Present(manifest.SettingsPages).Select(page => new Item("settings page", page.Type, "area", page.Area, [("allResources", Flag(page.AllResources))])),
        .. Present(manifest.FieldEditors).Select(editor => new Item("field editor", editor.Type, "fieldType", editor.FieldType, [])),
        .. Present(manifest.ListCells).Select(cell => new Item("list cell", cell.Type, "fieldType", cell.FieldType, [("populate", Flag(cell.Populate))])),
        .. Present(manifest.BulkActions).Select(action => new Item("bulk action", action.Type, "name", action.Name,
            [("contentTypes", Text(action.ContentTypes)), ("permission", action.Permission), ("allResources", Flag(action.AllResources))])),
        .. Present(manifest.FieldActions).Select(action => new Item("field action", action.Type, "name", action.Name,
            [("fieldTypes", Text(action.FieldTypes)), ("permission", action.Permission), ("allResources", Flag(action.AllResources)), ("fieldsFrom", action.FieldsFrom)])),
        .. Present(manifest.EntryPanels).Select(panel => new Item("entry panel", panel.Type, "name", panel.Name,
            [("contentTypes", Text(panel.ContentTypes)), ("permission", panel.Permission), ("allResources", Flag(panel.AllResources))])),
        .. Present(manifest.Widgets).Select(widget => new Item("widget", widget.Type, "title", widget.Title,
            [("size", ManifestNames.Of(widget.Size)), ("order", Text(widget.Order)), ("permission", widget.Permission), ("allResources", Flag(widget.AllResources)), ("role", widget.Role)])),
        .. Present(manifest.Services).Select(service => new Item("service", service.Type, "service", service.Service, [])),
    ];

    private static void CompareItems(List<string> differences, List<Item> declared, List<Item> manifest)
    {
        // The same kind, class and name: the other members are compared.
        foreach (var item in declared.ToList())
        {
            if (manifest.Find(candidate => candidate.Kind == item.Kind && candidate.Type == item.Type && candidate.Key == item.Key) is { } match)
            {
                CompareMembers(differences, item, match);
                declared.Remove(item);
                manifest.Remove(match);
            }
        }

        // The same kind and class under another name: the contribution was renamed on one side, such as a page's route.
        foreach (var item in declared.ToList())
        {
            if (manifest.Find(candidate => candidate.Kind == item.Kind && candidate.Type == item.Type) is { } match)
            {
                differences.Add($"{item.Kind} of {item.Type}: {item.KeyName} is {Quote(item.Key)} in the assembly and {Quote(match.Key)} in the manifest");
                CompareMembers(differences, item, match);
                declared.Remove(item);
                manifest.Remove(match);
            }
        }

        differences.AddRange(declared.Select(item => $"{item.Kind} {Quote(item.Key)} of {item.Type}: declared by the assembly and missing from the manifest"));
        differences.AddRange(manifest.Select(item => $"{item.Kind} {Quote(item.Key)} of {item.Type}: in the manifest and not declared by the assembly"));
    }

    private static void CompareMembers(List<string> differences, Item declared, Item manifest)
    {
        foreach (var ((name, value), (_, other)) in declared.Members.Zip(manifest.Members))
        {
            if (!string.Equals(value, other, StringComparison.Ordinal))
            {
                differences.Add($"{declared.Kind} {Quote(declared.Key)} of {declared.Type}: {name} is {Quote(value)} in the assembly and {Quote(other)} in the manifest");
            }
        }
    }

    private static void CompareMember(List<string> differences, string name, string? declared, string? manifest)
    {
        if (!string.Equals(declared, manifest, StringComparison.Ordinal))
        {
            differences.Add($"{name} is {Quote(declared)} in the assembly and {Quote(manifest)} in the manifest");
        }
    }

    private static string Quote(string? value) => value is null ? "not set" : $"'{value}'";

    private static string Text(IReadOnlyList<string> values) => string.Join(", ", values.Order(StringComparer.Ordinal));

    private static string? Flag(bool value) => value ? "true" : null;

    private static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Item(string Kind, string Type, string KeyName, string Key, (string Name, string? Value)[] Members);
}
