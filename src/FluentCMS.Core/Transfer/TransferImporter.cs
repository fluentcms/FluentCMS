using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Localization;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Telemetry;
using FluentCMS.Events;
using FluentCMS.Providers;
using FluentCMS.Schema;
using FluentCMS.Sites;
using FluentCMS.Transfer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Transfer;

// An import into the site of the request (spec 4.14), whatever the site of the package. The body is kept in a temporary
// file for the length of the request only, because a zip is read from its end. Everything that refuses the whole package is
// asked before the first write and before the first line of the answer. Then the settings, the roles when asked, the
// contributors and the content are imported in that order, each entry in a transaction and a scope of its own, as the system
// under Origin.Import for the caller, so an import that stopped is finished by running it again. A bound of the package that
// only reading shows, such as a line too long, stops the run, and the report ends with it as the item of @package.
internal sealed class TransferImporter(
    IOperationContextAccessor accessor,
    ManagementAuthority authority,
    SchemaModel schema,
    LocaleRegistry locales,
    SettingsService settings,
    RoleService roles,
    TransferContributors contributors,
    IDistributedLock locks,
    IServiceScopeFactory scopes,
    IActivityLog activity,
    ErrorCodeCatalogue codes,
    TransferOptions options,
    TimeProvider time,
    ILogger<TransferImporter> logger)
{
    // The correlation id of an import's operation, which every event of it carries. The webhooks plugin delivers an event of
    // Origin.Import only when its correlation id starts with the second, which an import started with webhooks=true has.
    public const string CorrelationPrefix = "import:";
    public const string WebhooksCorrelationPrefix = "import+webhooks:";

    // The sections of the report that are no content type, whose names are lower kebab-case.
    public const string SettingsSection = "@settings";
    public const string RolesSection = "@roles";
    public const string PluginsSection = "@plugins";

    // The package itself, whose only item is the bound that stopped an import once it had started.
    public const string PackageSection = "@package";
    private const int ProgressEvery = 100;

    // The validation errors of one item that its message names; a line can hold one per value it has.
    private const int ErrorsNamed = 20;

    // The largest version number a line may give, far enough from int.MaxValue that the writes after an import never reach it.
    internal const int MaxVersion = 1_000_000_000;

    public async Task<TransferImportRun> PrepareAsync(Stream body, long? declaredLength, TransferImportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(request);

        var operation = accessor.Current ?? throw new InvalidOperationException("An import runs inside an operation; the entry point sets IOperationContextAccessor.Current.");
        await authority.RequireAsync(CorePermissions.TransferManage, operation.Site.Value, cancellationToken);

        if (declaredLength > options.MaxPackageSize)
        {
            throw TooLarge();
        }

        var file = CreateBodyFile();
        try
        {
            await CopyAsync(body, file, cancellationToken);

            // One import of a site at a time, so that two runs never write the same entries at once. It is taken once the
            // body is in, so that a slow upload holds no lock.
            var held = await locks.TryAcquireAsync($"transfer.import.{operation.Site.Value:N}", TimeSpan.Zero, cancellationToken)
                ?? throw new ValidationException([new ValidationError("", TransferErrorCodes.ImportRunning, "An import into this site is running; try again when it has finished.")]);
            try
            {
                file.Position = 0;
                var archive = await OpenAsync(file, cancellationToken);
                try
                {
                    await CheckEntryCountAsync(file, cancellationToken);
                    return await PlanAsync(operation, request, archive, file, held, cancellationToken);
                }
                catch
                {
                    await archive.DisposeAsync();
                    throw;
                }
            }
            catch
            {
                await held.DisposeAsync();
                throw;
            }
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    // In the temporary folder, readable by the owner only where the platform sets a mode, since the folder is shared on Unix.
    internal static FileStream CreateBodyFile()
    {
        var file = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            BufferSize = 81920,
            Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            file.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(Path.Combine(Path.GetTempPath(), $"fluentcms-import-{Guid.NewGuid():N}.zip"), file);
    }

    public async Task<TransferResult> RunAsync(TransferImportRun run, Func<object, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(progress);

        using var span = FluentCmsTelemetry.Start("transfer", "import", null, run.Operation);

        // An import whose lock was lost stops as a cancelled one does, at its next step, rather than going on beside the next
        // holder. A lease without fencing cannot rule out a moment of both: Lost fires only when a renewal fails.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, run.Lost);
        var token = stop.Token;
        var caller = run.Operation;
        var site = caller.Site;
        var correlation = (run.Request.Webhooks ? WebhooksCorrelationPrefix : CorrelationPrefix) + Guid.CreateVersion7().ToString("N");
        var siteLocales = await locales.GetAsync(site, token);
        var import = new OperationContext(Principal.System, Origin.Import, site, siteLocales.Default, caller.ClientId, correlation, time.GetUtcNow())
        {
            Actor = caller.AuditPrincipal.IsSystem ? null : caller.AuditPrincipal,
        };

        TransferLog.ImportStarted(logger, site.Value, correlation, run.Request.DryRun);
        var report = new TransferReport(run.Request.DryRun, options.MaxReportItems);
        var previous = accessor.Current;
        accessor.Current = import;
        try
        {
            await ImportSettingsAsync(run, report, token);
            await progress(new { section = SettingsSection, counts = report.Of(SettingsSection) }, token);

            if (run.Request.Roles && run.Roles.Count > 0)
            {
                await ImportRolesAsync(run, report, token);
                await progress(new { section = RolesSection, counts = report.Of(RolesSection) }, token);
            }

            var provided = await ImportContributorsAsync(run, report, progress, token);

            foreach (var type in run.Types)
            {
                await ImportTypeAsync(run, type, siteLocales, provided, report, progress, token);
                await progress(new { section = type, counts = report.Of(type) }, token);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException && run.Budget.Refusal is { } refusal)
        {
            // A bound of the package that the run reached: what was written stays, and the report says where it stopped.
            var error = refusal.Errors[0];
            TransferLog.ImportRefused(logger, error.Code, site.Value, error.Message);
            report.Stop(PackageSection, run.Budget.RefusedPath ?? "", error.Code, error.Message);
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            TransferLog.ImportStopped(logger, exception, site.Value);
            throw;
        }
        finally
        {
            accessor.Current = previous;
        }

        var total = report.Total;
        TransferLog.ImportFinished(logger, site.Value, total.Created, total.Updated, total.Skipped, total.Conflicts, total.Errors);
        if (!run.Request.DryRun)
        {
            await WriteActivityAsync(run, import, total);
        }

        return report.ToResult();
    }

    private async Task<TransferImportRun> PlanAsync(OperationContext operation, TransferImportRequest request, ZipArchive archive, FileStream file, IDistributedLockHandle held, CancellationToken cancellationToken)
    {
        CheckDirectory(archive, file.Length);
        var budget = new PackageBudget(options);

        var manifest = await ReadJsonAsync<TransferManifest>(archive, TransferPackage.Manifest, budget, cancellationToken)
            ?? throw Invalid($"The package has no {TransferPackage.Manifest}.");
        if (manifest.FormatVersion != TransferPackage.FormatVersion)
        {
            throw new ValidationException([new ValidationError("formatVersion", TransferErrorCodes.UnsupportedFormat, $"The package has the format {manifest.FormatVersion}; this instance reads the format {TransferPackage.FormatVersion}.")]);
        }

        // The serializer does not hold a record to its nullable annotations, and the run reads both.
        if (manifest.Site is null || manifest.Locales is null || manifest.Locales.Any(code => code is null))
        {
            throw Invalid($"{TransferPackage.Manifest} of the package has no site or no locales.");
        }

        var schemaEntry = archive.GetEntry(TransferPackage.Schema) ?? throw Invalid($"The package has no {TransferPackage.Schema}.");

        var inPackage = archive.Entries
            .Select(entry => entry.FullName)
            .Where(name => name.StartsWith(TransferPackage.ContentFolder, StringComparison.Ordinal) && name.EndsWith(TransferPackage.LinesExtension, StringComparison.Ordinal))
            .Select(name => name[TransferPackage.ContentFolder.Length..^TransferPackage.LinesExtension.Length])
            .Order(StringComparer.Ordinal)
            .ToList();
        var unknown = request.Types?.Where(type => !inPackage.Contains(type, StringComparer.Ordinal)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            throw new ValidationException([.. unknown.Select(type => new ValidationError("types", TransferErrorCodes.InvalidOption, $"The package has no content of the type '{type}'."))]);
        }

        var types = request.Types is { } asked ? [.. inPackage.Where(type => asked.Contains(type, StringComparer.Ordinal))] : inPackage;

        // A global type is every site's, so writing it needs transfer.manage for the instance, as writing it does (4.8). Its
        // file counts whatever size it declares, since only reading it tells what it holds.
        var global = types.Where(type => schema.FindContentType(type)?.Scope == ContentScope.Global).ToList();
        if (global.Count > 0 && !await authority.AllowsAsync(CorePermissions.TransferManage, null, cancellationToken))
        {
            throw new ManagementAccessDeniedException($"The package has the global types {string.Join(", ", global)}, whose import needs the instance-wide permission {CorePermissions.TransferManage}; import the other types by naming them, with types= of the endpoint or --types of fluentcms import.");
        }

        await CheckEntriesAsync(archive, await PackageDirectory.MethodsAsync(file, cancellationToken), cancellationToken);

        // The schema of the package is read only when it is not the instance's.
        var instance = SchemaSnapshot.Of(schema);
        List<ValidationError> errors;
        try
        {
            errors = manifest.SchemaHash == instance.Hash ? [] : SchemaCompatibility.Check(await ReadTextAsync(schemaEntry, budget, cancellationToken), instance.Json, types);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or InvalidCastException)
        {
            throw Invalid($"{TransferPackage.Schema} of the package cannot be read: {exception.Message}");
        }

        // Whatever the hashes say, since a file of the package is not held to its schema.
        foreach (var type in types.Where(type => schema.FindContentType(type) is null && !errors.Exists(error => error.Path == $"types.{type}")))
        {
            errors.Add(new ValidationError($"types.{type}", TransferErrorCodes.SchemaIncompatible, $"The instance has no content type '{type}', which the package brings."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        // Read whole before any write, so that a package that cannot be read is refused before it changes anything.
        var settingsFile = await ReadJsonAsync<List<TransferSetting>>(archive, TransferPackage.Settings, budget, cancellationToken) ?? [];
        var rolesFile = request.Roles ? await ReadJsonAsync<List<TransferRole>>(archive, TransferPackage.Roles, budget, cancellationToken) ?? [] : [];
        if (settingsFile.Any(item => item is null || string.IsNullOrEmpty(item.Area) || item.Value.ValueKind == JsonValueKind.Undefined)
            || rolesFile.Any(item => item is null || item.Id == Guid.Empty || item.Name is null || item.Grants is null || item.Grants.Any(grant => grant is null || grant.Permission is null)))
        {
            throw Invalid($"{TransferPackage.Settings} or {TransferPackage.Roles} of the package has an item without its id, name or value.");
        }

        var siteLocales = await locales.GetAsync(operation.Site, cancellationToken);
        var missing = manifest.Locales.Where(code => !siteLocales.Codes.Contains(code, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0 && !request.SkipMissingLocales)
        {
            throw new ValidationException([.. missing.Select(code => new ValidationError("locales", TransferErrorCodes.LocaleNotInSite, $"The site does not allow the locale '{code}' of the package; allow it, or import with missingLocales=skip."))]);
        }

        return new TransferImportRun(operation, request, manifest, types, settingsFile, rolesFile, archive, budget, file, held);
    }

    private async Task ImportSettingsAsync(TransferImportRun run, TransferReport report, CancellationToken cancellationToken)
    {
        foreach (var document in run.Settings)
        {
            await ItemAsync(report, SettingsSection, document.Area, () => settings.ImportAsync(document.Area, run.Operation.Site, document.Value.GetRawText(), run.Request.DryRun, run.Operation, cancellationToken), cancellationToken);
        }
    }

    // A grant limited to the site of the package is limited to the site of the import.
    private async Task ImportRolesAsync(TransferImportRun run, TransferReport report, CancellationToken cancellationToken)
    {
        var site = run.Operation.Site.Value;
        var packageSite = run.Manifest.Site.Id;
        foreach (var role in run.Roles)
        {
            await ItemAsync(
                report,
                RolesSection,
                role.Id.ToString("D"),
                () =>
                {
                    List<PermissionGrant> grants = [];
                    foreach (var grant in role.Grants)
                    {
                        var constraints = PermissionConstraints.FromJson(grant.Constraints);
                        if (constraints.Sites is { } limited)
                        {
                            constraints = PermissionConstraints.FromJson(JsonSerializer.Serialize(new
                            {
                                sites = limited.Select(item => item.Value == packageSite ? site : item.Value),
                                constraints.Locales,
                                constraints.Fields,
                                constraints.RowRule,
                                constraints.Resources,
                            }, TransferPackage.Json));
                        }

                        grants.Add(new PermissionGrant(grant.Permission, constraints));
                    }

                    var info = new RoleInfo(role.Id, site, role.Name, role.Description, BuiltIn: false, role.RequireTwoFactor, grants);
                    return roles.ImportAsync(info, site, run.Request.DryRun, run.Operation, cancellationToken);
                },
                cancellationToken);
        }
    }

    // A folder of the package that no contributor enabled in the site reads is reported, and the rest goes on.
    private async Task<HashSet<(string Target, Guid Id)>> ImportContributorsAsync(TransferImportRun run, TransferReport report, Func<object, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        HashSet<(string Target, Guid Id)> provided = [];
        var folders = run.Archive.Entries
            .Select(entry => entry.FullName)
            .Where(name => name.StartsWith(TransferPackage.PluginsFolder, StringComparison.Ordinal))
            .Select(name => name[TransferPackage.PluginsFolder.Length..].Split('/')[0])
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var enabled = await contributors.EnabledInAsync(run.Operation.Site, cancellationToken);
        foreach (var folder in folders.Where(folder => !enabled.Exists(contributor => contributor.Name == folder)))
        {
            report.Add(PluginsSection, folder, TransferOutcome.Error, TransferErrorCodes.NoContributor, $"No plugin enabled in this site reads the folder plugins/{folder}/ of the package.");
        }

        foreach (var contributor in enabled.Where(contributor => folders.Contains(contributor.Name, StringComparer.Ordinal)))
        {
            var context = new ImportContext(run, contributor.Name, report, provided);
            await contributor.Contributor.ImportAsync(context, cancellationToken);
            run.Budget.ThrowIfRefused();
            await progress(new { section = PluginsSection + "/" + contributor.Name }, cancellationToken);
        }

        return provided;
    }

    private async Task ImportTypeAsync(TransferImportRun run, string type, SiteLocales siteLocales, IReadOnlySet<(string Target, Guid Id)> provided, TransferReport report, Func<object, CancellationToken, Task> progress, CancellationToken cancellationToken)
    {
        var localized = schema.FindContentType(type)?.Localized ?? false;
        var entry = run.Archive.GetEntry(TransferPackage.ContentPath(type))!;
        await using var stream = await PackageEntryStream.OpenAsync(entry, run.Budget, cancellationToken);
        using var reader = new StreamReader(stream);
        var number = 0;
        var done = 0;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var at = number.ToString(CultureInfo.InvariantCulture);
            TransferEntry? read;
            try
            {
                read = JsonSerializer.Deserialize<TransferLine>(line, TransferPackage.Json)?.ToEntry();
            }
            catch (JsonException exception)
            {
                report.Add(type, $"line {at}", TransferOutcome.Error, TransferErrorCodes.InvalidItem, $"Line {at} is not an entry: {exception.Message}");
                continue;
            }

            // A missing id reads as the empty GUID, under which no entry is created.
            if (read?.Id == Guid.Empty)
            {
                report.Add(type, $"line {at}", TransferOutcome.Error, TransferErrorCodes.InvalidItem, $"Line {at} has no id.");
                continue;
            }

            if (read is null || read.Locales is null || read.Locales.Count == 0 || read.Locales.Any(locale => locale is null || locale.Locale is null || (locale.Draft is null && locale.Published is null)))
            {
                report.Add(type, read?.Id.ToString("D") ?? $"line {at}", TransferOutcome.Error, TransferErrorCodes.InvalidItem, $"Line {at} has no locale with its code and a draft or a published state.");
                continue;
            }

            var id = read.Id.ToString("D");
            if (read.Locales.Any(locale => locale.DraftVersion is < 1 or > MaxVersion || locale.PublishedVersion is < 1 or > MaxVersion))
            {
                report.Add(type, id, TransferOutcome.Error, TransferErrorCodes.InvalidItem, $"Line {at} has a version number outside 1 to {MaxVersion.ToString(CultureInfo.InvariantCulture)}.");
                continue;
            }

            // A type that is not localized has one row, under the empty locale; a hand-made line may name others.
            if (!localized && (read.Locales.Count != 1 || read.Locales[0].Locale.Length != 0))
            {
                var named = string.Join(", ", read.Locales.Select(locale => $"'{locale.Locale}'"));
                report.Add(type, id, TransferOutcome.Error, TransferErrorCodes.InvalidItem, $"Line {at} names the locales {named}, but {type} is not localized: its entry has one locale, the empty one.");
                continue;
            }

            // The plan refused the locales of the manifest that the site does not allow, and a line may name others.
            List<string> refused = localized ? [.. read.Locales.Where(locale => Locale(locale, siteLocales) is null).Select(locale => locale.Locale)] : [];
            if (refused.Count > 0 && !run.Request.SkipMissingLocales)
            {
                report.Add(type, id, TransferOutcome.Error, TransferErrorCodes.LocaleNotInSite, $"The site does not allow the locales {string.Join(", ", refused)} of the entry; allow them, or import with missingLocales=skip.");
                continue;
            }

            var kept = read.Locales
                .Select(locale => localized ? Locale(locale, siteLocales) : locale)
                .OfType<TransferEntryLocale>()
                .ToList();
            if (kept.Count == 0)
            {
                report.Add(type, id, TransferOutcome.Skipped, TransferErrorCodes.LocaleNotInSite, "The site allows none of the locales of the entry.");
            }
            else
            {
                await ItemAsync(report, type, id, () => ImportEntryAsync(run, type, read with { Locales = kept }, provided, cancellationToken), cancellationToken);
            }

            if (++done % ProgressEvery == 0)
            {
                await progress(new { section = type, done }, cancellationToken);
            }
        }
    }

    // The code as the site lists it, or null for a locale the site does not allow, which only missingLocales=skip leaves out.
    private static TransferEntryLocale? Locale(TransferEntryLocale locale, SiteLocales siteLocales) =>
        siteLocales.Codes.FirstOrDefault(code => string.Equals(code, locale.Locale, StringComparison.OrdinalIgnoreCase)) is { } code
            ? locale with { Locale = code }
            : null;

    private async Task<TransferOutcome> ImportEntryAsync(TransferImportRun run, string type, TransferEntry entry, IReadOnlySet<(string Target, Guid Id)> provided, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var mode = scope.ServiceProvider.GetRequiredService<TransferImportMode>();
        mode.Active = true;
        mode.DryRun = run.Request.DryRun;
        mode.Provided = provided;
        return await scope.ServiceProvider.GetRequiredService<ContentService>().ImportAsync(type, entry, run.Request.Overwrite, run.Request.AuthorsFromImporter, cancellationToken);
    }

    // One item: what the instance refuses is reported with its code, and anything else is logged and reported too, so that
    // the rest of the package is imported. Only a cancelled request stops the run.
    private async Task ItemAsync(TransferReport report, string section, string id, Func<Task<TransferOutcome>> import, CancellationToken cancellationToken)
    {
        try
        {
            var outcome = await import();
            report.Add(section, id, outcome, null, outcome == TransferOutcome.Conflict ? "The instance has a newer copy; import with overwrite=true to take the package's." : null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var problem = ProblemMapper.Map(exception, authenticated: true, codes);
            if (problem.Code == ApiErrorCodes.InternalError)
            {
                TransferLog.ItemFailed(logger, exception, TransferErrorCodes.ItemFailed, section, id);
                report.Add(section, id, TransferOutcome.Error, TransferErrorCodes.ItemFailed, ContentService.UnexpectedFailure);
                return;
            }

            var message = problem.Errors is { Count: > 0 } errors
                ? string.Join("; ", errors.Take(ErrorsNamed).Select(error => error.Path.Length > 0 ? $"{error.Path}: {error.Message}" : error.Message))
                    + (errors.Count > ErrorsNamed ? $"; and {(errors.Count - ErrorsNamed).ToString(CultureInfo.InvariantCulture)} more" : "")
                : problem.Detail;
            report.Add(section, id, TransferOutcome.Error, problem.Code, message);
        }
    }

    private async Task WriteActivityAsync(TransferImportRun run, OperationContext import, TransferCounts total)
    {
        try
        {
            var entry = new ActivityEntry("transfer.imported")
            {
                TargetType = "site",
                TargetId = import.Site.Value.ToString("D"),
                Details = new Dictionary<string, string?>
                {
                    ["packageSite"] = run.Manifest.Site.Id.ToString("D"),
                    ["created"] = total.Created.ToString(CultureInfo.InvariantCulture),
                    ["updated"] = total.Updated.ToString(CultureInfo.InvariantCulture),
                    ["skipped"] = total.Skipped.ToString(CultureInfo.InvariantCulture),
                    ["conflicts"] = total.Conflicts.ToString(CultureInfo.InvariantCulture),
                    ["errors"] = total.Errors.ToString(CultureInfo.InvariantCulture),
                    ["overwrite"] = run.Request.Overwrite ? "true" : "false",
                    ["webhooks"] = run.Request.Webhooks ? "true" : "false",
                },
            };
            await activity.WriteAsync(entry, EventSource.From(import), CancellationToken.None);
        }
        catch (Exception exception)
        {
            TransferLog.ActivityFailed(logger, exception, import.Site.Value);
        }
    }

    private async Task CopyAsync(Stream body, FileStream file, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > options.MaxPackageSize)
            {
                throw TooLarge();
            }

            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        await file.FlushAsync(cancellationToken);
    }

    private static async Task<ZipArchive> OpenAsync(FileStream file, CancellationToken cancellationToken)
    {
        try
        {
            return await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            throw Invalid($"The body is not a zip: {exception.Message}");
        }
    }

    // Before ZipArchive reads the central directory, which it holds whole.
    private async Task CheckEntryCountAsync(FileStream file, CancellationToken cancellationToken)
    {
        var declared = await PackageDirectory.DeclaredEntriesAsync(file, cancellationToken)
            ?? throw Invalid("The end of the central directory of the package cannot be read.");
        if (declared > options.MaxEntries)
        {
            throw TooManyEntries();
        }
    }

    // What the central directory shows, before any file is read: the number of files, their names, the size of each and
    // their sum unpacked, the four JSON files, and compressed sizes that fit in the package. The data of the files of a zip
    // never overlap, so files whose compressed sizes add up to more than the package share their data, which would have an
    // import read the same bytes once for each of them.
    private void CheckDirectory(ZipArchive archive, long packageLength)
    {
        ReadOnlyCollection<ZipArchiveEntry> entries;
        try
        {
            entries = archive.Entries;
        }
        catch (InvalidDataException exception)
        {
            throw Invalid($"The central directory of the package cannot be read: {exception.Message}");
        }

        if (entries.Count > options.MaxEntries)
        {
            throw TooManyEntries();
        }

        long unpacked = 0;
        long compressed = 0;
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            // ZipArchive.GetEntry reads one of two files of a name, and a list of the files both.
            if (!names.Add(entry.FullName))
            {
                throw Invalid($"The package has two files named {entry.FullName}.");
            }

            // A file of the package is never larger, unpacked, than the package may be.
            if (entry.Length > options.MaxPackageSize)
            {
                throw Invalid($"{entry.FullName} of the package is larger, unpacked, than {options.MaxPackageSize.ToString(CultureInfo.InvariantCulture)} bytes.");
            }

            if (entry.FullName is TransferPackage.Manifest or TransferPackage.Schema or TransferPackage.Settings or TransferPackage.Roles && entry.Length > options.MaxJsonSize)
            {
                throw Invalid($"{entry.FullName} of the package is larger than {options.MaxJsonSize.ToString(CultureInfo.InvariantCulture)} bytes, FluentCms:Transfer:MaxJsonSize.");
            }

            unpacked += entry.Length;
            compressed += entry.CompressedLength;
            if (unpacked > options.UnpackedLimit)
            {
                throw Invalid($"The files of the package are larger, unpacked, than {options.UnpackedLimit.ToString(CultureInfo.InvariantCulture)} bytes, FluentCms:Transfer:MaxUnpackedSize.");
            }

            if (compressed > packageLength)
            {
                throw Invalid($"The files of the package declare more compressed bytes than the package holds, so some of them share their data, which no package does; {entry.FullName} is one of them.");
            }
        }
    }

    // Every file is read through PackageEntryStream, so none yields more than it declares. Before .NET 10.0.16 a stored file
    // yields its compressed size, and a deflated one stops at its declared size, so only a file whose compressed size is the
    // larger can hold more. Each such file is read through here, at no more cost than the package, and since 10.0.16 stops a
    // stored file too, it is held to the CRC-32 of its entry as well, so that the package is refused before any write.
    // Every other file is opened, which reads its local header only, so that a compression method System.IO.Compression
    // cannot read is refused before any write too. A stored file whose two sizes differ is refused on every runtime: since
    // 10.0.16 one that holds more than it declares, with the CRC-32 of the bytes it declares, would be read (#3996).
    private static async Task CheckEntriesAsync(ZipArchive archive, IReadOnlyList<ushort>? methods, CancellationToken cancellationToken)
    {
        if (methods is null || methods.Count != archive.Entries.Count)
        {
            throw Invalid("The central directory of the package cannot be read as its end declares it.");
        }

        for (var index = 0; index < methods.Count; index++)
        {
            var entry = archive.Entries[index];
            if (methods[index] == PackageDirectory.Stored && entry.CompressedLength != entry.Length)
            {
                throw Invalid($"{entry.FullName} of the package is stored, uncompressed, but declares a compressed size that is not its size.");
            }

            try
            {
                if (entry.CompressedLength > entry.Length)
                {
                    await using var stream = await PackageEntryStream.OpenAsync(entry, cancellationToken);
                    await stream.CopyToAsync(Stream.Null, cancellationToken);
                }
                else
                {
                    await using var stream = await entry.OpenAsync(cancellationToken);
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                throw Invalid($"{entry.FullName} of the package cannot be read: {exception.Message}");
            }
        }
    }

    // The file was held to MaxJsonSize, and yields no more than it declares, so the text is never larger.
    private static async Task<string> ReadTextAsync(ZipArchiveEntry entry, PackageBudget budget, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await PackageEntryStream.OpenAsync(entry, budget, cancellationToken);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            throw Invalid($"{entry.FullName} of the package cannot be read: {exception.Message}");
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(ZipArchive archive, string path, PackageBudget budget, CancellationToken cancellationToken)
        where T : class
    {
        if (archive.GetEntry(path) is not { } entry)
        {
            return null;
        }

        try
        {
            await using var stream = await PackageEntryStream.OpenAsync(entry, budget, cancellationToken);
            return await JsonSerializer.DeserializeAsync<T>(stream, TransferPackage.Json, cancellationToken)
                ?? throw Invalid($"{path} of the package is empty.");
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or NotSupportedException)
        {
            throw Invalid($"{path} of the package cannot be read: {exception.Message}");
        }
    }

    internal static ValidationException Invalid(string message) => new([new ValidationError("", TransferErrorCodes.InvalidPackage, message)]);

    private ValidationException TooManyEntries() =>
        Invalid($"The package has more than {options.MaxEntries.ToString(CultureInfo.InvariantCulture)} files, FluentCms:Transfer:MaxEntries.");

    private ValidationException TooLarge() =>
        new([new ValidationError("", TransferErrorCodes.PackageTooLarge, $"The package is larger than {options.MaxPackageSize.ToString(CultureInfo.InvariantCulture)} bytes, FluentCms:Transfer:MaxPackageSize.")]);

    private sealed class ImportContext(TransferImportRun run, string name, TransferReport report, HashSet<(string Target, Guid Id)> provided) : ITransferImport
    {
        private readonly string _folder = TransferPackage.PluginFolder(name);

        public SiteId Site => run.Operation.Site;

        public SiteId PackageSite => new(run.Manifest.Site.Id);

        public IReadOnlyDictionary<string, string> Options => run.Request.Options;

        public bool DryRun => run.Request.DryRun;

        public bool Overwrite => run.Request.Overwrite;

        public IReadOnlyList<string> Paths =>
        [
            .. run.Archive.Entries
                .Select(entry => entry.FullName)
                .Where(path => path.StartsWith(_folder, StringComparison.Ordinal) && path.Length > _folder.Length && !path.EndsWith('/'))
                .Select(path => path[_folder.Length..]),
        ];

        public async Task<bool> ReadAsync(string path, Func<Stream, CancellationToken, Task> read, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(read);

            if (TransferPackage.CheckPath(path) is not { } checkedPath || run.Archive.GetEntry(_folder + checkedPath) is not { } entry)
            {
                return false;
            }

            await using var stream = await PackageEntryStream.OpenAsync(entry, run.Budget, cancellationToken);
            await read(stream, cancellationToken);
            return true;
        }

        public void Report(string section, string id, TransferOutcome outcome, string? code, string? message)
        {
            // A contributor that caught the refusal of a bound reports no more.
            run.Budget.ThrowIfRefused();
            report.Add(section, id, outcome, code, message);
            if (outcome is TransferOutcome.Created or TransferOutcome.Updated or TransferOutcome.Skipped && Guid.TryParse(id, out var target))
            {
                provided.Add((section, target));
            }
        }
    }
}

internal sealed class TransferImportRun(
    OperationContext operation,
    TransferImportRequest request,
    TransferManifest manifest,
    IReadOnlyList<string> types,
    IReadOnlyList<TransferSetting> settings,
    IReadOnlyList<TransferRole> roles,
    ZipArchive archive,
    PackageBudget budget,
    FileStream file,
    IDistributedLockHandle held) : IAsyncDisposable
{
    public IReadOnlyList<TransferSetting> Settings => settings;

    public IReadOnlyList<TransferRole> Roles => roles;

    public OperationContext Operation => operation;

    public TransferImportRequest Request => request;

    public TransferManifest Manifest => manifest;

    public IReadOnlyList<string> Types => types;

    public ZipArchive Archive => archive;

    public PackageBudget Budget => budget;

    public CancellationToken Lost => held.Lost;

    public async ValueTask DisposeAsync()
    {
        await archive.DisposeAsync();
        await file.DisposeAsync();
        await held.DisposeAsync();
    }
}
