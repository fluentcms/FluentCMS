using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Events;
using FluentCMS.Core.Localization;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Events;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Sites;

// A site the caller holds a grant in, as GET /me/sites answers it.
internal sealed record MySiteInfo(Guid Id, string Name, string Slug, string DefaultLocale, bool IsDefault, IReadOnlyList<MySiteLocale> Locales);

// What a caller with any grant in a site reads of its locales; the fallbacks stay with sites.manage.
internal sealed record MySiteLocale(string Code, int Position, bool Enabled);

internal sealed record SiteLocaleInfo(string Code, int Position, IReadOnlyList<string>? Fallbacks, bool Enabled);

// A null member leaves the value as it is.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SiteChange
{
    public string? Name { get; init; }

    public string? DefaultLocale { get; init; }
}

// A null member leaves the value as it is, except that SetsFallbacks with null Fallbacks goes back to the implicit chain.
internal sealed record SiteLocaleChange
{
    public int? Position { get; init; }

    public bool? Enabled { get; init; }

    public bool SetsFallbacks { get; init; }

    public IReadOnlyList<string>? Fallbacks { get; init; }
}

// What creating and deleting a site does to the rows around it, and the site and locale changes of the Management API.
// Those check sites.manage for the site; creating, deleting and EnsureLocaleAsync are the host's and the seeder's, and
// SiteAdministration is the create and delete that a plugin calls, with their check and their events. Each write drops what
// SiteCache keeps, and a change to a site or its locales raises SiteUpdatedEvent after the commit.
internal sealed partial class SiteManager(
    CmsDbContext context,
    TimeProvider time,
    SettingsCache settings,
    SiteCache sites,
    IActivityLog activity,
    ManagementAuthority authority,
    IEventBus bus,
    IOperationContextAccessor accessor,
    IDataProvider provider,
    EventBuffer events)
{
    private const int SlugLength = 64;
    private const int NameLength = 128;

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    // The site, its default locale and its Public role go in one save, so a site never exists without its Public role.
    public async Task<Site> CreateAsync(string name, string slug, string defaultLocale, CancellationToken cancellationToken = default)
    {
        List<ValidationError> errors = [];
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameLength)
        {
            errors.Add(new("name", SiteErrorCodes.InvalidSite, $"A site has a name of 1 to {NameLength} characters."));
        }
        else if (NulText.In(name))
        {
            errors.Add(new("name", SiteErrorCodes.InvalidSite, $"The name {NulText.Problem}."));
        }

        if (slug.Length > SlugLength || !SlugPattern().IsMatch(slug))
        {
            errors.Add(new("slug", SiteErrorCodes.InvalidSite, $"A slug is lower case letters and digits joined by hyphens, up to {SlugLength} characters."));
        }
        else if (await context.Set<Site>().AnyAsync(site => site.Slug == slug, cancellationToken))
        {
            errors.Add(SlugTaken(slug));
        }

        if (!LocaleTag.TryNormalize(defaultLocale, out var locale))
        {
            errors.Add(new("defaultLocale", LocaleErrorCodes.InvalidLocale, $"'{defaultLocale}' is not a well-formed BCP 47 language tag."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var site = new Site
        {
            Id = Guid.CreateVersion7(),
            Name = name.Trim(),
            Slug = slug,
            DefaultLocale = locale,
            IsDefault = false,
            CreatedAt = time.GetUtcNow(),
        };

        object[] rows = [site, new SiteLocale { SiteId = site.Id, Code = locale, Position = 0, Enabled = true }, RoleSeed.PublicOf(Guid.CreateVersion7(), site.Id)];
        context.AddRange(rows);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (provider.IsUniqueViolation(exception))
        {
            // Another create took the slug after the check; the other rows are keyed on the new site's id.
            foreach (var row in rows)
            {
                context.Entry(row).State = EntityState.Detached;
            }

            throw new ValidationException([SlugTaken(slug)]);
        }

        sites.Invalidate();
        return site;
    }

    private static ValidationError SlugTaken(string slug) => new("slug", SiteErrorCodes.InvalidSite, $"A site with the slug '{slug}' exists.");

    // Adds a locale to a site's allow-list if it has none by that code, after the others. A locale that exists is left as it is, enabled or not.
    public async Task EnsureLocaleAsync(Guid siteId, string code, CancellationToken cancellationToken = default)
    {
        if (!LocaleTag.TryNormalize(code, out var locale))
        {
            throw new ValidationException([new ValidationError("locale", LocaleErrorCodes.InvalidLocale, $"'{code}' is not a well-formed BCP 47 language tag.")]);
        }

        var rows = await context.Set<SiteLocale>().AsNoTracking().Where(item => item.SiteId == siteId).Select(item => new { item.Code, item.Position }).ToListAsync(cancellationToken);
        if (rows.Any(item => string.Equals(item.Code, locale, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var row = new SiteLocale { SiteId = siteId, Code = locale, Position = rows.Count == 0 ? 0 : rows.Max(item => item.Position) + 1, Enabled = true };
        context.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another instance added it between the read and the insert; that is what was wanted.
            context.Entry(row).State = EntityState.Detached;
            if (await context.Set<SiteLocale>().AsNoTracking().AnyAsync(item => item.SiteId == siteId && item.Code == locale, cancellationToken))
            {
                sites.Invalidate();
                return;
            }

            throw;
        }

        await LocaleChangedAsync("site.locale-added", await FindAsync(siteId, tracked: false, CancellationToken.None), locale);
    }

    // The foreign keys delete the site's locales, its roles with their grants, its settings and its plugin rows. A site with documents stays, because
    // they would be left in a site that no longer exists; trashed ones count, since restoring one needs its site.
    // The deletion waits for every write that is adding an entry to the site, and a later one finds no site (SiteRows).
    // SiteDeletedEvent goes into the outbox in the same transaction, so that the plugins' cleanups of the site run even
    // when the process stops right after the commit.
    public Task<Site> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => DeleteAsync(id, null, cancellationToken);

    // With source, SiteDeletedEvent is raised with it, in the transaction of the deletion.
    public async Task<Site> DeleteAsync(Guid id, EventSource? source, CancellationToken cancellationToken = default)
    {
        var site = await context.Set<Site>().AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {id}.")]);

        if (site.IsDefault)
        {
            throw new ValidationException([new ValidationError("site", SiteErrorCodes.DefaultSiteProtected, "The default site cannot be deleted.")]);
        }

        SiteDeletion outcome;
        events.Open();
        try
        {
            outcome = await SiteRows.DeleteAsync(
                context,
                provider,
                id,
                async () =>
                {
                    if (source is not null)
                    {
                        await bus.PublishAsync(new SiteDeletedEvent(site.Id, site.Slug) { Source = source }, cancellationToken);
                        await events.StageAsync(context, cancellationToken);
                    }
                },
                cancellationToken);
        }
        catch
        {
            events.Clear();
            throw;
        }
        finally
        {
            events.Close();
        }

        settings.InvalidateSite(id);
        sites.Invalidate();
        if (outcome == SiteDeletion.NotFound)
        {
            throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {id}.")]);
        }

        if (outcome == SiteDeletion.HasContent)
        {
            throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteHasContent, $"The site '{site.Slug}' still has content. Delete it first.")]);
        }

        // After the commit; what goes wrong here does not undo the deletion, and the outbox delivers the event's rows.
        await events.DispatchAsync(events.Take());
        return site;
    }

    // The sites the caller manages, the default first.
    public async Task<IReadOnlyList<SiteInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var sites = await context.Set<Site>().AsNoTracking().ToListAsync(cancellationToken);

        List<SiteInfo> managed = [];
        foreach (var site in sites.OrderByDescending(item => item.IsDefault).ThenBy(item => item.Slug, StringComparer.Ordinal))
        {
            if (await authority.AllowsAsync(CorePermissions.SitesManage, site.Id, cancellationToken))
            {
                managed.Add(Info(site));
            }
        }

        if (managed.Count == 0)
        {
            await authority.RequireAsync(CorePermissions.SitesManage, accessor.Current?.Site.Value, cancellationToken);
        }

        return managed;
    }

    // The sites in which the caller holds a grant, the default first: what an admin shows a user to choose from. A user with
    // roles in two sites reads both without sites.manage in either, with their locales for a locale switcher.
    public async Task<IReadOnlyList<MySiteInfo>> MineAsync(CancellationToken cancellationToken)
    {
        var sites = await context.Set<Site>().AsNoTracking().ToListAsync(cancellationToken);

        List<Site> held = [];
        foreach (var site in sites.OrderByDescending(item => item.IsDefault).ThenBy(item => item.Slug, StringComparer.Ordinal))
        {
            if (await authority.HoldsGrantInAsync(site.Id, cancellationToken))
            {
                held.Add(site);
            }
        }

        List<Guid> ids = [.. held.Select(site => site.Id)];
        var locales = (await context.Set<SiteLocale>().AsNoTracking().Where(item => ids.Contains(item.SiteId)).ToListAsync(cancellationToken))
            .ToLookup(row => row.SiteId);
        return [.. held.Select(site => new MySiteInfo(
            site.Id,
            site.Name,
            site.Slug,
            site.DefaultLocale,
            site.IsDefault,
            [.. locales[site.Id].OrderBy(row => row.Position).ThenBy(row => row.Code, StringComparer.Ordinal).Select(row => new MySiteLocale(row.Code, row.Position, row.Enabled))]))];
    }

    // Null when there is no such site. The caller checks the permission.
    public async Task<SiteInfo?> FindInfoAsync(Guid id, CancellationToken cancellationToken) =>
        await context.Set<Site>().AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken) is { } site ? Info(site) : null;

    public async Task<SiteInfo> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        return Info(await FindAsync(id, tracked: false, cancellationToken));
    }

    // The default locale is one the site allows and has enabled.
    public async Task<SiteInfo> UpdateAsync(Guid id, SiteChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        var site = await FindAsync(id, tracked: true, cancellationToken);

        List<ValidationError> errors = [];
        if (change.Name is { } name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameLength)
            {
                errors.Add(new("name", SiteErrorCodes.InvalidSite, $"A site has a name of 1 to {NameLength} characters."));
            }
            else if (NulText.In(name))
            {
                errors.Add(new("name", SiteErrorCodes.InvalidSite, $"The name {NulText.Problem}."));
            }
            else
            {
                site.Name = name.Trim();
            }
        }

        if (change.DefaultLocale is { } locale)
        {
            var rows = await LocalesOfAsync(id, cancellationToken);
            if (!LocaleTag.TryNormalize(locale, out var normalized))
            {
                errors.Add(new("defaultLocale", LocaleErrorCodes.InvalidLocale, $"'{locale}' is not a well-formed BCP 47 language tag."));
            }
            else if (rows.Find(row => row.Enabled && string.Equals(row.Code, normalized, StringComparison.OrdinalIgnoreCase)) is { } row)
            {
                site.DefaultLocale = row.Code;
            }
            else
            {
                errors.Add(new("defaultLocale", LocaleErrorCodes.LocaleNotAllowed, $"The default locale is one the site allows and has enabled, and '{normalized}' is not."));
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        if (context.Entry(site).State == EntityState.Modified)
        {
            await context.SaveChangesAsync(cancellationToken);
            sites.Invalidate();
            await UpdatedAsync(site);
        }

        return Info(site);
    }

    public async Task<IReadOnlyList<SiteLocaleInfo>> LocalesAsync(Guid id, CancellationToken cancellationToken)
    {
        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        await FindAsync(id, tracked: false, cancellationToken);
        return [.. (await LocalesOfAsync(id, cancellationToken)).Select(Info)];
    }

    // After the others unless a position is given; a fallback names another locale of the site.
    public async Task<SiteLocaleInfo> AddLocaleAsync(Guid id, string code, int? position, bool enabled, IReadOnlyList<string>? fallbacks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);

        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        var site = await FindAsync(id, tracked: false, cancellationToken);
        var rows = await LocalesOfAsync(id, cancellationToken);

        if (!LocaleTag.TryNormalize(code, out var locale))
        {
            throw new ValidationException([new ValidationError("code", LocaleErrorCodes.InvalidLocale, $"'{code}' is not a well-formed BCP 47 language tag.")]);
        }

        if (rows.Exists(row => string.Equals(row.Code, locale, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ValidationException([new ValidationError("code", LocaleErrorCodes.LocaleExists, $"The site has the locale '{locale}'.")]);
        }

        List<ValidationError> errors = [];
        var chain = Fallbacks(fallbacks, locale, rows, errors);
        if (position is < 0)
        {
            errors.Add(new("position", SiteErrorCodes.InvalidSite, "A position is zero or more."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var added = new SiteLocale
        {
            SiteId = id,
            Code = locale,
            Position = position ?? (rows.Count == 0 ? 0 : rows.Max(row => row.Position) + 1),
            Enabled = enabled,
            Fallbacks = chain is null ? null : JsonSerializer.Serialize(chain),
        };
        context.Add(added);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            throw new ValidationException([new ValidationError("code", LocaleErrorCodes.LocaleExists, $"The site has the locale '{locale}'.")]);
        }

        await LocaleChangedAsync("site.locale-added", site, locale);
        return Info(added);
    }

    // The default locale stays enabled.
    public async Task<SiteLocaleInfo> UpdateLocaleAsync(Guid id, string code, SiteLocaleChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        var site = await FindAsync(id, tracked: false, cancellationToken);
        var rows = await LocalesOfAsync(id, cancellationToken);
        var row = Locale(rows, code);

        List<ValidationError> errors = [];
        if (change.Enabled is false && IsDefault(site, row))
        {
            errors.Add(new("enabled", LocaleErrorCodes.LocaleInUse, $"'{row.Code}' is the default locale of the site, so it stays enabled."));
        }

        if (change.Position is < 0)
        {
            errors.Add(new("position", SiteErrorCodes.InvalidSite, "A position is zero or more."));
        }

        var chain = change.SetsFallbacks ? Fallbacks(change.Fallbacks, row.Code, rows, errors) : null;
        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var tracked = context.Attach(row).Entity;
        tracked.Enabled = change.Enabled ?? tracked.Enabled;
        tracked.Position = change.Position ?? tracked.Position;
        if (change.SetsFallbacks)
        {
            tracked.Fallbacks = chain is null ? null : JsonSerializer.Serialize(chain);
        }

        if (context.Entry(tracked).State == EntityState.Modified)
        {
            await context.SaveChangesAsync(cancellationToken);
            await LocaleChangedAsync("site.locale-updated", site, tracked.Code);
        }

        return Info(tracked);
    }

    // A locale with entries, trashed ones included, stays: removing it would leave them in a locale the site does not allow.
    // It can be disabled instead. A locale that another one names as a fallback stays too, so that no chain changes unseen.
    public async Task RemoveLocaleAsync(Guid id, string code, CancellationToken cancellationToken)
    {
        await authority.RequireAsync(CorePermissions.SitesManage, id, cancellationToken);
        var site = await FindAsync(id, tracked: false, cancellationToken);
        var rows = await LocalesOfAsync(id, cancellationToken);
        var row = Locale(rows, code);

        if (IsDefault(site, row))
        {
            throw new ValidationException([new ValidationError("code", LocaleErrorCodes.LocaleInUse, $"'{row.Code}' is the default locale of the site; make another the default first.")]);
        }

        // Entries first, so a client is not sent to change a chain for a locale it cannot remove anyway.
        var locale = row.Code;
        if (await context.Documents.IgnoreQueryFilters().AnyAsync(document => document.SiteId == id && document.Locale == locale, cancellationToken))
        {
            throw EntriesIn(locale);
        }

        // Fallbacks are JSON, which the statement below cannot read alike on every database. A chain set while this runs is not
        // seen, and breaks no read, since a chain skips a code the site does not have (SiteLocales.Chain).
        var naming = rows.Where(other => other != row && Chain(other.Fallbacks) is { } chain && chain.Contains(row.Code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (naming.Count > 0)
        {
            throw new ValidationException([.. naming.Select(other => new ValidationError(
                $"locales.{other.Code}.fallbacks",
                LocaleErrorCodes.LocaleIsFallback,
                $"'{other.Code}' names '{row.Code}' as a fallback; take '{row.Code}' out of the fallbacks of '{other.Code}' first."))]);
        }

        // One statement, so an entry written after the check above would stop it too.
        var removed = await context.Set<SiteLocale>()
            .Where(item => item.SiteId == id && item.Code == locale
                && !context.Documents.IgnoreQueryFilters().Any(document => document.SiteId == id && document.Locale == locale))
            .ExecuteDeleteAsync(cancellationToken);
        if (removed == 0)
        {
            throw EntriesIn(locale);
        }

        await LocaleChangedAsync("site.locale-removed", site, locale);
    }

    private static ValidationException EntriesIn(string locale) =>
        new([new ValidationError("code", LocaleErrorCodes.LocaleInUse, $"The site has entries in '{locale}'. Disable the locale instead, or delete them first.")]);

    private async Task<Site> FindAsync(Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var sites = tracked ? context.Set<Site>() : context.Set<Site>().AsNoTracking();
        return await sites.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {id}.")]);
    }

    private async Task<List<SiteLocale>> LocalesOfAsync(Guid id, CancellationToken cancellationToken)
    {
        var rows = await context.Set<SiteLocale>().AsNoTracking().Where(item => item.SiteId == id).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(row => row.Position).ThenBy(row => row.Code, StringComparer.Ordinal)];
    }

    private static SiteLocale Locale(List<SiteLocale> rows, string code) =>
        (LocaleTag.TryNormalize(code, out var normalized) ? rows.Find(row => string.Equals(row.Code, normalized, StringComparison.OrdinalIgnoreCase)) : null)
            ?? throw new ValidationException([new ValidationError("code", LocaleErrorCodes.LocaleNotFound, $"The site has no locale '{code}'.")]);

    private static bool IsDefault(Site site, SiteLocale row) => string.Equals(site.DefaultLocale, row.Code, StringComparison.OrdinalIgnoreCase);

    // Null for the implicit chain. Each code is another locale of the site, named once.
    private static List<string>? Fallbacks(IReadOnlyList<string>? fallbacks, string locale, List<SiteLocale> rows, List<ValidationError> errors)
    {
        if (fallbacks is null)
        {
            return null;
        }

        List<string> chain = [];
        foreach (var code in fallbacks)
        {
            var known = LocaleTag.TryNormalize(code, out var normalized)
                ? rows.Find(row => string.Equals(row.Code, normalized, StringComparison.OrdinalIgnoreCase))
                : null;
            if (known is null || string.Equals(known.Code, locale, StringComparison.OrdinalIgnoreCase) || chain.Contains(known.Code, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add(new("fallbacks", LocaleErrorCodes.LocaleNotAllowed, $"A fallback is another locale of the site, named once, and '{code}' is not."));
                continue;
            }

            chain.Add(known.Code);
        }

        return chain;
    }

    // What happens to a site is that site's.
    private EventSource SourceOf(Guid site) =>
        (accessor.Current is { } operation ? EventSource.From(operation) : EventSource.FromSystem(time.GetUtcNow())) with { SiteId = site };

    // A site's locales decide its fallbacks, so a change to them is a SiteUpdatedEvent, which evicts the site's Delivery copies (4.10).
    private async Task LocaleChangedAsync(string action, Site site, string locale)
    {
        sites.Invalidate();
        await UpdatedAsync(site);
        await activity.WriteAsync(new ActivityEntry(action) { TargetType = "site", TargetId = site.Id.ToString("D"), TargetLabel = site.Slug, Locale = locale }, SourceOf(site.Id), CancellationToken.None);
    }

    // After the commit, so a caller that goes away then does not leave the copies.
    private ValueTask UpdatedAsync(Site site) =>
        bus.PublishAsync(new SiteUpdatedEvent(site.Id, site.Slug) { Source = SourceOf(site.Id) }, CancellationToken.None);

    public static SiteInfo Info(Site site) => new(site.Id, site.Name, site.Slug, site.DefaultLocale, site.IsDefault, site.CreatedAt);

    private static SiteLocaleInfo Info(SiteLocale row) => new(row.Code, row.Position, Chain(row.Fallbacks), row.Enabled);

    private static List<string>? Chain(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<string?>>(json)?.OfType<string>().ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
