using System.Net;
using System.Text.Json;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Interop;
using FluentCMS.Admin.Localization;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Admin.Shell;

internal enum ShellStatus
{
    Loading,
    Ready,

    // The user holds a role in no site.
    NoSite,

    // The server did not answer, or answered with an error.
    Failed,
}

// What the shell reads after sign-in (spec 4.1): GET /me, /me/sites and /me/preferences, whose formats apply from then on and
// whose interface culture reloads the app when it started in another (spec 4.17), then for the chosen site /me/access, /schema
// and /plugins. The site chosen last is kept for the tab, so that a reload stays in it. The content locale is the site's
// default until an address names another (spec 4.17), and stays until one names another again; /me/access and /schema are
// read again in it, since the server narrows both by the locale, and a site switch resets it. A read that a later switch
// overtook is dropped.
internal sealed class AdminContext(
    ManagementClient client,
    SiteMetadata metadata,
    ShellSite site,
    FormatService formats,
    IInterfaceLanguage language,
    ISessionStorage storage,
    TimeProvider time,
    ILogger<AdminContext> logger) : IAdminContext, IAdminAccess
{
    internal const string SchemaRead = "schema.read";

    // How long the reads of a new content locale may take before the shell gives up on them and shows that they failed, with
    // a retry, rather than a loading state until the client's own timeout of 100 s per attempt (#3446). They are two reads in
    // a row, /me/access and then /schema with /plugins alongside, each of which may wait once after a 429
    // (RateLimitHandler.MaxWait) before it tries again, with time for the attempts.
    public static readonly TimeSpan LocaleReadLimit = (2 * RateLimitHandler.MaxWait) + TimeSpan.FromSeconds(15);

    private Task? _starting;
    private int _generation;

    // The reads of ReadPluginsAsync, of which only the last one started applies.
    private int _pluginReads;

    // The reads of ReadAccessAsync, and the newest of them that applied: an older one that ends later is dropped.
    private int _accessReads;
    private int _accessReadApplied;

    // The newest read of ReadAccessAsync whose access failed: an older one may have read the access before the change of roles
    // it was for.
    private int _accessReadFailed;

    // The reads of ReadAccessAsync and ReadPluginsAsync that applied. The reads of a site or a new locale began before such a
    // read, and what they read is older: they leave what it applied.
    private int _accessApplied;
    private int _pluginsApplied;
    private Task _localeReads = Task.CompletedTask;
    private Task<IReadOnlyDictionary<string, MyAccessInfo>>? _localeAccess;

    // The content locale AccessInfo was read in, null for the site's default.
    private string? _accessLocale;

    public event Action? Changed;

    public ShellStatus Status { get; private set; } = ShellStatus.Loading;

    // While the reads of a site the user switched to run: the navigation keeps the switcher, which holds focus, in place of
    // its skeleton, since the library's script moves focus to the sidebar when the focused control is removed.
    public bool SwitchingSite { get; private set; }

    public MeResponse? User { get; private set; }

    public IReadOnlyList<MySiteInfo> Sites { get; private set; } = [];

    public MySiteInfo? Site => site.Current;

    public string? ContentLocale => site.Locale ?? Site?.DefaultLocale;

    // The content locale when it is not the site's default; null otherwise.
    public string? NamedLocale => site.Locale;

    // The enabled locales of the site, in its order: those a view may be in, and that the badges of a localized type follow.
    public IReadOnlyList<string> ContentLocales =>
        [.. (Site?.Locales ?? []).Where(locale => locale.Enabled).OrderBy(locale => locale.Position).Select(locale => locale.Code)];

    public IAdminAccess Access => this;

    public MyAccessInfo? AccessInfo { get; private set; }

    // Whether AccessInfo is that of the content locale: not after a change of the locale until its access is read, nor while
    // a site is read, so what the user may do in the locale is not known meanwhile, and a gate holds what it decides.
    public bool AccessCurrent => AccessFor(null);

    // Whether AccessInfo is that of the content locale an address names, as UseLocaleAsync chooses it, or with null of the
    // content locale: an address that names another locale is read with its access only once UseLocaleAsync has read it.
    public bool AccessFor(string? locale) =>
        AccessInfo is not null && string.Equals(_accessLocale, locale is null ? site.ContentLocale : Chosen(locale), StringComparison.Ordinal);

    // Null when the user may not read the schema of the site; SchemaRefused says so.
    public SchemaDescription? Schema { get; private set; }

    public bool SchemaRefused { get; private set; }

    public IReadOnlyList<PluginInfo> Plugins { get; private set; } = [];

    // Whether the site answers a search: an index is registered and the search plugin, when it is the one, is not disabled
    // there (FCMS2211).
    public bool SearchIndex => AccessInfo?.Search == true && !Plugins.Any(plugin => plugin.Name == "search" && !plugin.Enabled);

    // Once per page load; after a failure the next call reads again.
    public Task StartAsync()
    {
        if (_starting is null || (_starting.IsCompleted && Status == ShellStatus.Failed))
        {
            var generation = ++_generation;
            (Status, SwitchingSite) = (ShellStatus.Loading, false);
            Changed?.Invoke();
            _starting = RunAsync(generation, () => StartReadsAsync(generation));
        }

        return _starting;
    }

    // The generation is taken first, so that a later switch, even one back to the site before, overtakes this one.
    public async Task SwitchSiteAsync(Guid id)
    {
        if (Sites.FirstOrDefault(item => item.Id == id) is not { } chosen || chosen.Id == Site?.Id)
        {
            return;
        }

        var generation = ++_generation;
        Enter(chosen, switching: true);
        await RunAsync(generation, async () =>
        {
            await KeepSiteAsync(chosen.Id);
            await SiteReadsAsync(generation);
        });
    }

    // A tab whose storage is full or blocked still switches; only a reload of the tab forgets the choice.
    private async Task KeepSiteAsync(Guid id)
    {
        try
        {
            await storage.SetAsync(TabStorageKeys.Site, id.ToString("D"));
        }
        catch (TabStorageRefusedException exception)
        {
            ShellLog.SiteNotKept(logger, exception);
        }
    }

    // After a change of a site or its locales (spec 4.16), so that the switchers follow. The site shown takes its new name and
    // locales; its access and schema are read again when its default locale changed, or when the content locale is no longer
    // one it has enabled, which then goes back to the default. A site that is gone, as one deleted, is left for the default
    // site, or the first, as a switch does. A read that fails, or that a switch or a change of locale overtook, changes nothing,
    // but when the site shown is the one the caller says is gone: every read of that site would be refused (FCMS2301), so the
    // shell fails, without that site in the switcher, and its Try again starts afresh, which reads the sites and takes the
    // default site in place of the one the tab kept.
    public async Task ReadSitesAsync(Guid? gone = null)
    {
        if (Status != ShellStatus.Ready)
        {
            return;
        }

        if (gone is { } deleted)
        {
            Sites = [.. Sites.Where(item => item.Id != deleted)];
        }

        var generation = _generation;
        IReadOnlyList<MySiteInfo> mine;
        try
        {
            mine = await client.GetMySitesAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            ShellLog.SitesNotRead(logger, exception);
            if (generation == _generation && gone is { } lost && Site?.Id == lost)
            {
                ++_generation;
                Status = ShellStatus.Failed;
                Changed?.Invoke();
            }

            return;
        }

        if (generation != _generation || Site is not { } shown)
        {
            return;
        }

        Sites = mine;
        if (mine.FirstOrDefault(item => item.Id == shown.Id) is not { } same)
        {
            await LeaveAsync(mine);
            return;
        }

        var (locale, enabled) = (site.ContentLocale, ContentLocales);
        site.Current = same;
        if (!enabled.SequenceEqual(ContentLocales, StringComparer.Ordinal))
        {
            _localeAccess = null;
        }

        var chosen = locale is null ? null : Chosen(locale);
        var newDefault = !string.Equals(same.DefaultLocale, shown.DefaultLocale, StringComparison.Ordinal);
        if (chosen != locale || newDefault)
        {
            if (newDefault)
            {
                metadata.ForgetSchema();
            }

            var next = ++_generation;
            site.ContentLocale = chosen;
            Changed?.Invoke();
            await (_localeReads = RunAsync(next, () => SiteReadsAsync(next, LocaleReadLimit)));
            return;
        }

        Changed?.Invoke();
    }

    // After a plugin was enabled or disabled in the site shown (spec 4.15), so that its admin contributions follow without a
    // reload. A read that fails, or that a switch, a change of locale or a later read overtook, changes nothing.
    public async Task ReadPluginsAsync()
    {
        if (Status != ShellStatus.Ready)
        {
            return;
        }

        var (generation, read) = (_generation, ++_pluginReads);
        metadata.ForgetPlugins();
        IReadOnlyList<PluginInfo> installed;
        try
        {
            installed = await metadata.GetPluginsAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            ShellLog.PluginsNotRead(logger, exception);
            return;
        }

        if (generation == _generation && read == _pluginReads)
        {
            Plugins = installed;
            ++_pluginsApplied;
            Changed?.Invoke();
        }
    }

    // After a change of the caller's own roles (spec 4.15), and when the host serves another schema (SchemaFollower), so that the gates and the menu follow what it may now do without a
    // reload: the user's roles, and the access and the schema of the content locale, are read again. The access of each locale
    // and the schema read before are dropped first, as the change made them stale. The newest read whose access is read
    // applies, unless a switch or a change of locale overtook it. A later read that fails leaves the access as it was, and an
    // earlier read that ends after it does not apply what it read, which may be from before the later change, but reads again.
    // A schema that fails then, but for a refusal, keeps the schema as it was less the types the new access does not let the
    // user read, and roles still on their way apply when they come.
    public async Task ReadAccessAsync()
    {
        if (Status != ShellStatus.Ready)
        {
            return;
        }

        var (generation, read, locale) = (_generation, ++_accessReads, site.ContentLocale);
        _localeAccess = null;
        metadata.ForgetSchema();
        var me = ReadMeAsync();
        MyAccessInfo access;
        try
        {
            access = await client.GetMyAccessAsync(site.Site, locale, CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            ShellLog.AccessNotRead(logger, exception);
            if (generation == _generation)
            {
                _accessReadFailed = Math.Max(_accessReadFailed, read);
            }

            return;
        }

        (SchemaDescription? Schema, bool Refused)? schema = null;
        try
        {
            schema = await ReadSchemaAsync(access, CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            ShellLog.AccessNotRead(logger, exception);
        }

        if (generation != _generation || read <= _accessReadApplied)
        {
            return;
        }

        if (read < _accessReadFailed)
        {
            if (_accessReads == _accessReadFailed)
            {
                await ReadAccessAsync();
            }

            return;
        }

        _accessReadApplied = read;
        (AccessInfo, _accessLocale) = (access, locale);
        if (schema is { } fresh)
        {
            (Schema, SchemaRefused) = fresh;
        }
        else if (Schema is { } kept && kept.Types.Any(type => !access.Types.ContainsKey(type.Name)))
        {
            Schema = kept with { Types = [.. kept.Types.Where(type => access.Types.ContainsKey(type.Name))] };
        }

        if (me.IsCompleted)
        {
            User = await me ?? User;
        }

        ++_accessApplied;
        Changed?.Invoke();
        if (!me.IsCompleted && await me is { } user && generation == _generation && read == _accessReadApplied)
        {
            User = user;
            Changed?.Invoke();
        }
    }

    // The user's roles, which a failed read leaves as they were: the access applies without them.
    private async Task<MeResponse?> ReadMeAsync()
    {
        try
        {
            return await client.GetMeAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            ShellLog.AccessNotRead(logger, exception);
            return null;
        }
    }

    private Task LeaveAsync(IReadOnlyList<MySiteInfo> mine)
    {
        if (mine.Count > 0)
        {
            return SwitchSiteAsync((mine.FirstOrDefault(item => item.IsDefault) ?? mine[0]).Id);
        }

        ++_generation;
        (site.Current, site.ContentLocale, _localeAccess) = (null, null, null);
        (AccessInfo, Schema, SchemaRefused, Plugins) = (null, null, false, []);
        Status = ShellStatus.NoSite;
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    // The content locale an address names: one of the site's enabled locales, else the site's default; null keeps the one
    // there is. The access and the schema of the locale before stay until those of the new one are read, so a page awaits
    // this before it reads.
    public Task UseLocaleAsync(string? locale)
    {
        if (Status != ShellStatus.Ready || Site is not { } current)
        {
            return Task.CompletedTask;
        }

        if (locale is null)
        {
            return _localeReads;
        }

        var chosen = Chosen(locale);
        if (string.Equals(chosen, site.ContentLocale, StringComparison.Ordinal))
        {
            return _localeReads;
        }

        var generation = ++_generation;
        site.ContentLocale = chosen;
        return _localeReads = RunAsync(generation, () => SiteReadsAsync(generation, LocaleReadLimit));
    }

    // The content locale an address that names a locale is in: one of the site's enabled locales, null for its default, and
    // the default for a locale the site does not have enabled.
    private string? Chosen(string locale)
    {
        var chosen = ContentLocales.FirstOrDefault(code => string.Equals(code, locale, StringComparison.OrdinalIgnoreCase));
        return string.Equals(chosen, Site?.DefaultLocale, StringComparison.OrdinalIgnoreCase) ? null : chosen;
    }

    // The locales of the site in which the user may read the type: a grant may be limited to locales, and a read of every
    // locale leaves out those it may not read, which would otherwise look untranslated. A locale whose access could not be
    // read counts as readable.
    public async Task<IReadOnlyList<string>> ReadableLocalesAsync(string type)
    {
        var access = await LocaleAccessAsync();
        return [.. ContentLocales.Where(code => !access.TryGetValue(code, out var found) || found.Types.ContainsKey(type))];
    }

    // Whether the user may change the field of the type in the locale. A locale whose access could not be read counts as one
    // it may, since the form reads the access there again when it shows it, and the server judges the save.
    public async Task<bool> MayUpdateInAsync(string type, string field, string locale)
    {
        var access = await LocaleAccessAsync();
        return !access.TryGetValue(locale, out var found)
            || (found.Types.TryGetValue(type, out var typed) && typed.Update && typed.UpdatableFields.Contains(field, StringComparer.Ordinal));
    }

    // The other locales of the site in which the user may read some type, for a locale that shows none.
    public async Task<IReadOnlyList<string>> LocalesWithContentAsync()
    {
        var access = await LocaleAccessAsync();
        return [.. ContentLocales.Where(code => code != ContentLocale && access.TryGetValue(code, out var found) && found.Types.Count > 0)];
    }

    // /me/access in each enabled locale of the site, read once per site when a view first needs it. A read in which a locale
    // failed is not kept, so the next view that needs it reads again rather than leave that locale out until a reload.
    private Task<IReadOnlyDictionary<string, MyAccessInfo>> LocaleAccessAsync()
    {
        if (_localeAccess is { IsCompletedSuccessfully: true } read && read.Result.Count < ContentLocales.Count)
        {
            _localeAccess = null;
        }

        return _localeAccess ??= ReadLocaleAccessAsync(site.Site, ContentLocales);
    }

    private async Task<IReadOnlyDictionary<string, MyAccessInfo>> ReadLocaleAccessAsync(string? siteId, IReadOnlyList<string> codes)
    {
        var reads = await Task.WhenAll(codes.Select(async code =>
        {
            try
            {
                return (Code: code, Access: (MyAccessInfo?)await client.GetMyAccessAsync(siteId, code, CancellationToken.None));
            }
            catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
            {
                return (Code: code, Access: null);
            }
        }));
        return reads.Where(read => read.Access is not null).ToDictionary(read => read.Code, read => read.Access!, StringComparer.Ordinal);
    }

    public bool Allows(string permission) => AccessInfo is { } access && Holds(access, permission);

    public bool AllowsForInstance(string permission) => AccessInfo is { } access && access.InstancePermissions.Contains(permission, StringComparer.Ordinal);

    public bool AllowsForSomeResources(string permission) =>
        AccessInfo is { } access && (Holds(access, permission) || access.LimitedPermissions.Contains(permission, StringComparer.Ordinal));

    // Whether the user may open an area of core's administration pages: it holds the area's permission with no limit to
    // resources, since core's routes refuse a grant limited to them, and for the instance when the area is instance-only.
    // A permission with a star, as the settings menu's, is held with any name in its place.
    public bool Allows(AdministrationArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (AccessInfo is not { } access)
        {
            return false;
        }

        var held = area.InstanceOnly ? access.InstancePermissions : [.. access.Permissions, .. access.InstancePermissions];
        var star = area.Permission.IndexOf('*', StringComparison.Ordinal);
        if (star < 0)
        {
            return held.Contains(area.Permission, StringComparer.Ordinal);
        }

        var (start, end) = (area.Permission[..star], area.Permission[(star + 1)..]);
        return held.Any(name => name.Length > start.Length + end.Length && name.StartsWith(start, StringComparison.Ordinal) && name.EndsWith(end, StringComparison.Ordinal));
    }

    // Whether the user holds the permission of a page of an admin half, for the instance when the page is instance-only, with
    // no limit to resources when the page asks for all of them, and otherwise in the site for some resources at least: which
    // ones the page's own calls answer, as the media library's folders. A page that names none is open to everyone, but an
    // instance-only one, which has nothing to hold for the instance.
    public bool Allows(string? permission, bool instanceOnly, bool allResources = false) =>
        permission is null ? !instanceOnly
            : instanceOnly ? AllowsForInstance(permission)
            : allResources ? Allows(permission)
            : AllowsForSomeResources(permission);

    public TypeAccessInfo? ForType(string type) => AccessInfo is { } access && access.Types.TryGetValue(type, out var found) ? found : null;

    // /schema shows only the types the user may read; the access says so too, and both are asked.
    public bool MayRead(string type) => ForType(type) is not null;

    public bool PluginEnabled(string name) => Plugins.Any(plugin => plugin.Enabled && string.Equals(plugin.Name, name, StringComparison.Ordinal));

    // A role the user holds in the site or in every site, by name in any case, as the server compares role names; a key or a
    // service account holds none.
    public bool HasRole(string role) =>
        User?.Roles.Any(held => string.Equals(held.Name, role, StringComparison.OrdinalIgnoreCase) && (held.SiteId is null || held.SiteId == Site?.Id)) == true;

    private static bool Holds(MyAccessInfo access, string permission) =>
        access.Permissions.Contains(permission, StringComparer.Ordinal) || access.InstancePermissions.Contains(permission, StringComparer.Ordinal);

    private async Task StartReadsAsync(int generation)
    {
        var me = client.GetMeAsync(CancellationToken.None);
        var sites = client.GetMySitesAsync(CancellationToken.None);
        var preferences = ReadPreferencesAsync();
        var user = await me;
        var mine = await sites;
        var chosen = await preferences;
        if (generation != _generation)
        {
            return;
        }

        // A reload in the saved interface culture leaves the shell loading.
        if (chosen is not null)
        {
            formats.Apply(chosen.DateFormat, chosen.NumberFormat, chosen.TimeZone);
            if (await language.FollowAsync(chosen.Culture, atStart: true) || generation != _generation)
            {
                return;
            }
        }

        (User, Sites) = (user, mine);
        if (mine.Count == 0)
        {
            Status = ShellStatus.NoSite;
            return;
        }

        var remembered = await storage.GetAsync(TabStorageKeys.Site);
        if (generation != _generation)
        {
            return;
        }

        Enter(mine.FirstOrDefault(item => string.Equals(item.Id.ToString("D"), remembered, StringComparison.OrdinalIgnoreCase))
            ?? mine.FirstOrDefault(item => item.IsDefault)
            ?? mine[0]);
        await SiteReadsAsync(generation);
    }

    // A key or a service account has no preferences, and a failed read leaves the browser's formats: neither stops the shell.
    private async Task<MyPreferences?> ReadPreferencesAsync()
    {
        try
        {
            return await client.GetMyPreferencesAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or TaskCanceledException)
        {
            return null;
        }
    }

    // From here the client sends the new site in its default locale, and SiteMetadata drops what it read for the one before.
    // Nothing read for the site before is kept, so that Allows answers false until the new site's access is read.
    private void Enter(MySiteInfo chosen, bool switching = false)
    {
        (site.Current, site.ContentLocale, _localeAccess) = (chosen, null, null);
        (AccessInfo, Schema, SchemaRefused, Plugins) = (null, null, false, []);
        (Status, SwitchingSite) = (ShellStatus.Loading, switching);
        Changed?.Invoke();
    }

    // Without a limit, a read ends only with the client's timeout. The metadata reads the limit gives up on are dropped, as
    // they go on until that timeout and a retry would wait for them again.
    private async Task SiteReadsAsync(int generation, TimeSpan? limit = null)
    {
        using var limited = limit is { } after ? new CancellationTokenSource(after, time) : null;
        try
        {
            await SiteReadsAsync(generation, limited?.Token ?? CancellationToken.None);
        }
        catch (OperationCanceledException) when (limited?.IsCancellationRequested == true)
        {
            metadata.ForgetPending();
            throw;
        }
    }

    private async Task SiteReadsAsync(int generation, CancellationToken token)
    {
        var (locale, accessApplied, pluginsApplied) = (site.ContentLocale, _accessApplied, _pluginsApplied);
        var access = await client.GetMyAccessAsync(site.Site, locale, token);
        var plugins = metadata.GetPluginsAsync(token);
        var (schema, refused) = await ReadSchemaAsync(access, token);
        var installed = await plugins;
        if (generation != _generation)
        {
            return;
        }

        if (accessApplied == _accessApplied)
        {
            // The access of the other locales was read under the schema before, and lacks a type added since.
            if (Schema?.Version is { } before && schema?.Version is { } now && before != now)
            {
                _localeAccess = null;
            }

            (AccessInfo, _accessLocale, Schema, SchemaRefused) = (access, locale, schema, refused);
        }

        if (pluginsApplied == _pluginsApplied)
        {
            Plugins = installed;
        }

        (Status, SwitchingSite) = (ShellStatus.Ready, false);
    }

    private async Task<(SchemaDescription? Schema, bool Refused)> ReadSchemaAsync(MyAccessInfo access, CancellationToken token)
    {
        if (!Holds(access, SchemaRead))
        {
            return (null, true);
        }

        try
        {
            return (await metadata.GetSchemaAsync(token), false);
        }
        catch (ApiProblemException problem) when (problem.Problem.Status == (int)HttpStatusCode.Forbidden)
        {
            return (null, true);
        }
    }

    private async Task RunAsync(int generation, Func<Task> reads)
    {
        try
        {
            await reads();
        }
        // No caller cancels, so a cancellation is the client's timeout or the limit of a new locale's reads.
        catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or JsonException or OperationCanceledException)
        {
            ShellLog.StartFailed(logger, exception);
            if (generation == _generation)
            {
                (Status, SwitchingSite) = (ShellStatus.Failed, false);
            }
        }

        if (generation == _generation)
        {
            Changed?.Invoke();
        }
    }
}
