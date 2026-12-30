using System.Globalization;
using System.IO.Compression;
using FluentCMS.Content;
using FluentCMS.Core.Diagnostics;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Transfer;
using FluentCMS.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Commands;

// Puts a backup back into a host on SQLite (spec 4.15) with the host stopped: the database file, then the media files into
// the local storage's root. Everything that refuses is asked before the database is touched: an archive that is no backup or
// is of a newer FluentCMS, a backup of another schema or of migrations the host does not have unless
// --allow-schema-mismatch is given, a database that exists unless --force is given, one that something has open, media
// files with no local storage to take them, a link below the media root on the way to a media file, and a database in the
// archive that SQLite does not read whole. Then it says which migrations the host has that the backup had not.
internal sealed class RestoreCommand : HostCommand
{
    public const string Force = "--force";
    public const string AllowSchemaMismatch = "--allow-schema-mismatch";

    private const int ListedIncompleteOriginals = 10;

    public override string Name => "restore";

    public override string Description => "Restores a backup of 'fluentcms backup' into a host on SQLite that is stopped: the database and the local media files.";

    public override IReadOnlyList<string> Arguments => ["file"];

    public override IReadOnlyList<CommandOption> Options { get; } =
    [
        new(Force, "Replaces the database and the media files the host has."),
        new(AllowSchemaMismatch, "Restores a backup of another schema or with migrations the host does not have, which is refused otherwise."),
    ];

    public override async Task<int> RunAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var services = context.Services;
        var (database, databasePath) = BackupArchive.DatabaseOf(services, Name);
        var path = Path.GetFullPath(context.Arguments.Positional[0]);
        var force = context.Arguments.Has(Force);

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(TransferCommandErrorCodes.FileNotRead, $"{path} could not be read: {exception.Message}");
        }

        await using (stream)
        {
            ZipArchive archive;
            try
            {
                archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken);
            }
            catch (InvalidDataException)
            {
                throw NoBackup(path, "it is not a zip archive");
            }

            await using (archive)
            {
                var manifest = await BackupArchive.ReadManifestAsync(archive, cancellationToken)
                    ?? throw NoBackup(path, $"it has no {BackupArchive.Manifest} that can be read");
                var snapshot = archive.GetEntry(BackupArchive.Database);
                var provider = services.GetRequiredService<IDataProvider>().Name;
                if (manifest.FormatVersion != BackupArchive.FormatVersion || snapshot is null || manifest.Provider != provider)
                {
                    throw NoBackup(path, $"it is not a backup of the format {BackupArchive.FormatVersion} of a host on {provider} with its database");
                }

                switch (BackupArchive.Compare(manifest.FluentCmsVersion ?? "", BackupArchive.HostVersion))
                {
                    case null:
                        throw NoBackup(path, $"'{manifest.FluentCmsVersion}' is not a version of FluentCMS");
                    case > 0:
                        throw new CommandException(
                            TransferCommandErrorCodes.ArchiveNewer,
                            $"{path} is a backup of FluentCMS {manifest.FluentCmsVersion}, and this host runs {BackupArchive.HostVersion}; a backup is restored into the same or a newer version, so upgrade the host first.");
                }

                var mismatch = Mismatch(services, manifest, path, context.Arguments.Has(AllowSchemaMismatch));

                var media = archive.Entries.Where(entry => entry.FullName.StartsWith(BackupArchive.MediaFolder, StringComparison.Ordinal) && entry.Name.Length > 0).ToList();
                var root = BackupArchive.LocalMediaRoot(services);
                if (media.Count > 0 && root is null)
                {
                    throw new CommandException(
                        TransferCommandErrorCodes.NoLocalMedia,
                        $"{path} has {media.Count} media files and this host has no local media storage to put them in; add the media plugin to the host first.");
                }

                var targets = media.Select(entry => (Entry: entry, Path: BackupArchive.MediaPath(root!, entry.FullName) ?? throw NoBackup(path, $"{entry.FullName} names a path outside the media folder"))).ToList();
                if (File.Exists(databasePath) && !force)
                {
                    throw new CommandException(
                        TransferCommandErrorCodes.DatabaseExists,
                        $"{databasePath} exists; pass {Force} to replace it with the backup, which loses everything written to it since. Stop every host that runs on it first: one that keeps the rollback journal holds no lock while it is idle, so it is not seen, and would go on writing to the database it has open.");
                }

                if (database.IsInUse())
                {
                    throw new CommandException(
                        TransferCommandErrorCodes.DatabaseInUse,
                        $"{databasePath} is open in another process, such as a running host; stop it and run 'fluentcms restore' again.");
                }

                if (targets.Count > 0 && !force && root!.Exists && root.EnumerateFiles("*", SearchOption.AllDirectories).Any())
                {
                    throw new CommandException(
                        TransferCommandErrorCodes.MediaNotEmpty,
                        $"{root.FullName} has files; pass {Force} to write the media files of the backup over them.");
                }

                if (targets.Select(target => UnsafeMediaTarget(root!, target.Path)).FirstOrDefault(reason => reason is not null) is { } unsafeTarget)
                {
                    throw new CommandException(TransferCommandErrorCodes.UnsafeRestoreDestination, $"{unsafeTarget}; nothing was restored. Remove the link and run 'fluentcms restore' again.");
                }

                await RestoreDatabaseAsync(database, databasePath, snapshot, path, cancellationToken);
                if (mismatch is not null)
                {
                    await context.Error.WriteLineAsync($"{TransferCommandErrorCodes.BackupOfAnotherSchema}: warning: {mismatch}; restored because of {AllowSchemaMismatch}.");
                }

                var written = 0;
                try
                {
                    foreach (var (entry, target) in targets)
                    {
                        if (await RestoreMediaFileAsync(root!, entry, target, cancellationToken) is { } reason)
                        {
                            throw new CommandException(
                                TransferCommandErrorCodes.UnsafeRestoreDestination,
                                $"the database is restored and {written} of {targets.Count} media files, then {reason}; remove the link and run 'fluentcms restore' again with {Force}.");
                        }

                        written++;
                    }
                }
                catch (ValidationException exception)
                {
                    throw new CommandException(
                        TransferCommandErrorCodes.InvalidArchive,
                        $"the database is restored and {written} of {targets.Count} media files, then {PrintableText.Escape(exception.Errors[0].Message)}; the backup is damaged, so restore another one with {Force}.");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    throw new CommandException(
                        CommandErrorCodes.OutputNotWritten,
                        $"the database is restored and {written} of {targets.Count} media files, then {exception.Message}; run 'fluentcms restore' again with {Force} once the cause is fixed.");
                }

                await context.Output.WriteLineAsync(targets.Count == 0
                    ? $"Restored {databasePath} from the backup of {manifest.CreatedAt.ToString("u", CultureInfo.InvariantCulture)}."
                    : $"Restored {databasePath} and {(targets.Count == 1 ? "1 media file" : $"{targets.Count} media files")} into {root!.FullName} from the backup of {manifest.CreatedAt.ToString("u", CultureInfo.InvariantCulture)}.");
                if (manifest.IncompleteOriginals is { Count: > 0 } incomplete)
                {
                    var listed = string.Join(", ", incomplete.Take(ListedIncompleteOriginals).Select(key => $"'{PrintableText.Escape(key)}'"));
                    var more = incomplete.Count > ListedIncompleteOriginals ? $" and {incomplete.Count - ListedIncompleteOriginals} more" : "";
                    await context.Error.WriteLineAsync(
                        $"{TransferCommandErrorCodes.IncompleteBackupMedia}: warning: the backup was written with {BackupCommand.AllowIncompleteMedia} and lacks the local originals {listed}{more}, missing or changed when it was taken; the assets of the database that name them have no file.");
                }

                if (manifest.MediaStorage is { } storage && storage != BackupArchive.LocalStorage)
                {
                    await context.Output.WriteLineAsync($"The backup was taken with new uploads going to the {storage} storage; its files are not in the backup.");
                }
            }
        }

        await WritePendingAsync(context, cancellationToken);
        return CommandExitCodes.Success;
    }

    // The schema hash of the backup and the migrations of every stream against the host's: another schema or a migration
    // the host does not have leaves tables that a start refuses (FCMS1301) or content that nothing reads. A migration the
    // host has and the backup had not is pending, which is what restoring into a newer host is for. Null when they match;
    // what differs when it is allowed, which is said once the database is restored.
    private static string? Mismatch(IServiceProvider services, BackupManifest manifest, string path, bool allowed)
    {
        var differences = new List<string>();
        var hash = TableTypes.SnapshotOf(services.GetRequiredService<SchemaModel>()).Hash;
        if (!string.Equals(manifest.SchemaHash, hash, StringComparison.Ordinal))
        {
            differences.Add($"the schema hash is {manifest.SchemaHash ?? "missing"} in the backup and {hash} in the host");
        }

        var runner = services.GetRequiredService<MigrationRunner>();
        foreach (var stream in manifest.Migrations ?? [])
        {
            if (!runner.Streams.Contains(stream.Name, StringComparer.Ordinal))
            {
                differences.Add($"the backup has the stream {stream.Name}, which the host does not have");
                continue;
            }

            var known = runner.MigrationsOf(stream.Name);
            var unknown = (stream.Applied ?? []).Where(id => !known.Contains(id, StringComparer.Ordinal)).ToList();
            if (unknown.Count > 0)
            {
                differences.Add($"stream {stream.Name} has applied {Listed(unknown)}, which the host does not have");
            }
        }

        if (differences.Count == 0)
        {
            return null;
        }

        var mismatch = $"{path} is a backup of another schema or of migrations this host does not have: {PrintableText.Escape(string.Join("; ", differences))}";
        return allowed
            ? mismatch
            : throw new CommandException(
                TransferCommandErrorCodes.BackupOfAnotherSchema,
                $"{mismatch}. Restore it into a host of the same schema, or pass {AllowSchemaMismatch} to restore it anyway; a start may then refuse a missing table or column with FCMS1301.");
    }

    private static string Listed(List<string> ids) => ids.Count <= 3 ? string.Join(", ", ids) : $"{string.Join(", ", ids.Take(3))} and {ids.Count - 3} more";

    // Unpacked beside the database, so that it is moved into place on the same volume, and checked before the database is
    // touched, so that an entry that is not a SQLite database, or one cut off, never replaces it. The move keeps the
    // owner-only mode it is created with, so a restore never leaves the database readable by others.
    private static async Task RestoreDatabaseAsync(IDatabaseFile database, string databasePath, ZipArchiveEntry snapshot, string archive, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var unpacked = $"{databasePath}.{Guid.NewGuid():N}.restore";
        try
        {
            try
            {
                await using var target = BackupArchive.CreateOwnerOnly(unpacked);
                await using var source = await PackageEntryStream.OpenAsync(snapshot, cancellationToken);
                await source.CopyToAsync(target, cancellationToken);
            }
            catch (InvalidDataException exception)
            {
                throw NoBackup(archive, $"its database cannot be read: {exception.Message}");
            }
            catch (ValidationException exception)
            {
                throw NoBackup(archive, $"its database is not the file its zip entry declares ({PrintableText.Escape(exception.Errors[0].Message)})");
            }

            if (database.Check(unpacked) is { } problem)
            {
                throw NoBackup(archive, $"its database is not a whole SQLite database ({PrintableText.Escape(problem)}), so {databasePath} was left as it was");
            }

            try
            {
                database.Restore(unpacked);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new CommandException(CommandErrorCodes.OutputNotWritten, $"{databasePath} could not be replaced: {exception.Message}");
            }
        }
        finally
        {
            File.Delete(unpacked);
        }
    }

    // Checked again once its folders exist, then unpacked into a new file beside it and moved over it: the move replaces a
    // link or a hard link that appears at the file in the meantime rather than writing through it. Why it is unsafe when a link is found.
    // Read through the size and CRC-32 checks of an import (#3992), so a file that does not hold what its entry declares is
    // refused before it is moved into place.
    private static async Task<string?> RestoreMediaFileAsync(DirectoryInfo root, ZipArchiveEntry entry, string target, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        if (UnsafeMediaTarget(root, target) is { } reason)
        {
            return reason;
        }

        var unpacked = Path.Combine(folder, $".{Guid.NewGuid():N}.restore");
        try
        {
            await using (var file = new FileStream(unpacked, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await using var source = await PackageEntryStream.OpenAsync(entry, cancellationToken);
                await source.CopyToAsync(file, cancellationToken);
            }

            File.Move(unpacked, target, overwrite: true);
            return null;
        }
        finally
        {
            File.Delete(unpacked);
        }
    }

    // The folders below the media root on the way to a media file, and the file, must not be links: a directory symlink, a
    // junction or a file symlink there would take the write outside the root. The root itself may be a link, as for a backup.
    // Why the path is unsafe, or null when it is safe.
    private static string? UnsafeMediaTarget(DirectoryInfo root, string target)
    {
        var path = Path.TrimEndingDirectorySeparator(root.FullName);
        foreach (var segment in target[(path.Length + 1)..].Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"{path} could not be checked for a link: {exception.Message}";
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return $"{path} is a link below the media root {root.FullName}, and restore does not write through links there, which could lead outside it";
            }
        }

        return null;
    }

    private static async Task WritePendingAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var pending = await context.Services.GetRequiredService<MigrationRunner>().GetPendingMigrationsAsync(cancellationToken);
        if (pending.Count == 0)
        {
            await context.Output.WriteLineAsync("No migration is pending.");
            return;
        }

        foreach (var stream in pending.GroupBy(migration => migration.Stream))
        {
            await context.Output.WriteLineAsync(stream.Key);
            foreach (var migration in stream)
            {
                await context.Output.WriteLineAsync($"  {migration.Id}");
            }
        }

        await context.Output.WriteLineAsync($"{MigrateCommand.Count(pending.Count)} pending; run 'fluentcms migrate' to apply them, or start the host if it migrates on start.");
    }

    private static CommandException NoBackup(string path, string reason) =>
        new(TransferCommandErrorCodes.InvalidArchive, $"{path} is not a backup of 'fluentcms backup': {reason}.");
}
