using System.Runtime.Versioning;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Core.Tests.Transfer;
using FluentCMS.Data.Tests.Sqlite;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Migrations;

public sealed partial class BackupCommandTests
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // A directory symlink on Unix and a junction on Windows: the media file would be written through it, outside the root.
    [SqliteFact("restoring the media files of a SQLite backup")]
    public async Task RestoreRefusesADirectoryLinkBelowTheMediaRootBeforeReplacingAnything()
    {
        var media = _directory.CreateSubdirectory("media");
        var library = media.CreateSubdirectory("library");
        var original = Path.Combine(library.FullName, "original.bin");
        await File.WriteAllTextAsync(original, "backed up", Token);
        using var host = Host(_database, media.FullName);
        (await RunAsync(host, "migrate")).ExitCode.ShouldBe(0);
        (await RunAsync(host, "backup", "--output", Archive)).ExitCode.ShouldBe(0);
        _database.Execute("CREATE TABLE restore_probe (value TEXT);");
        library.Delete(recursive: true);
        var outside = _directory.CreateSubdirectory("outside");
        var target = Path.Combine(outside.FullName, "original.bin");
        await File.WriteAllTextAsync(target, "outside the root", Token);
        await LinkDirectoryAsync(library.FullName, outside.FullName);
        try
        {
            var (exitCode, output, error) = await RunAsync(host, "restore", Archive, "--force");

            exitCode.ShouldBe(1);
            output.ShouldBeEmpty();
            error.ShouldStartWith("FCMS3256: ");
            error.ShouldContain(library.FullName);
            (await File.ReadAllTextAsync(target, Token)).ShouldBe("outside the root");
            outside.EnumerateFileSystemInfos().Select(entry => entry.Name).ShouldBe(["original.bin"]);
            _database.Tables().ShouldContain("restore_probe");
        }
        finally
        {
            Directory.Delete(library.FullName);
        }

        await File.WriteAllTextAsync(Path.Combine(media.FullName, "unrelated.bin"), "kept", Token);
        var restored = await RunAsync(host, "restore", Archive, "--force");

        restored.ExitCode.ShouldBe(0, restored.Error);
        (await File.ReadAllTextAsync(original, Token)).ShouldBe("backed up");
        (await File.ReadAllTextAsync(Path.Combine(media.FullName, "unrelated.bin"), Token)).ShouldBe("kept");
        Directory.EnumerateFiles(media.FullName, "*.restore", SearchOption.AllDirectories).ShouldBeEmpty();
        _database.Tables().ShouldNotContain("restore_probe");
    }

    [SqliteFact("restoring the media files of a SQLite backup")]
    public async Task RestoreRefusesAFileLinkAtAMediaFileBeforeReplacingAnything()
    {
        var media = _directory.CreateSubdirectory("media");
        var original = Path.Combine(media.CreateSubdirectory("library").FullName, "original.bin");
        await File.WriteAllTextAsync(original, "backed up", Token);
        using var host = Host(_database, media.FullName);
        (await RunAsync(host, "migrate")).ExitCode.ShouldBe(0);
        (await RunAsync(host, "backup", "--output", Archive)).ExitCode.ShouldBe(0);
        _database.Execute("CREATE TABLE restore_probe (value TEXT);");
        File.Delete(original);
        var target = Path.Combine(_directory.CreateSubdirectory("outside").FullName, "target.bin");
        await File.WriteAllTextAsync(target, "outside the root", Token);
        try
        {
            File.CreateSymbolicLink(original, target);
        }
        catch (IOException exception) when (OperatingSystem.IsWindows() && (exception.HResult & 0xffff) == 1314)
        {
            Assert.Skip("File symlinks require Windows developer mode or the symlink privilege.");
        }

        var (exitCode, output, error) = await RunAsync(host, "restore", Archive, "--force");

        exitCode.ShouldBe(1);
        output.ShouldBeEmpty();
        error.ShouldStartWith("FCMS3256: ");
        error.ShouldContain(original);
        (await File.ReadAllTextAsync(target, Token)).ShouldBe("outside the root");
        new FileInfo(original).LinkTarget.ShouldBe(target);
        _database.Tables().ShouldContain("restore_probe");
    }

    // A media file that holds more than its entry declares is cut at that size by the runtime, so its CRC-32 refuses it before it
    // is moved over the file the host has (#3992).
    [SqliteFact("restoring the media files of a SQLite backup")]
    public async Task RestoreRefusesAMediaFileThatDoesNotHoldWhatItsEntryDeclaresBeforeWritingIt()
    {
        var media = _directory.CreateSubdirectory("media");
        var original = Path.Combine(media.CreateSubdirectory("library").FullName, "original.bin");
        await File.WriteAllTextAsync(original, "backed up and longer than its entry says", Token);
        using var host = Host(_database, media.FullName);
        (await RunAsync(host, "migrate")).ExitCode.ShouldBe(0);
        (await RunAsync(host, "backup", "--output", Archive)).ExitCode.ShouldBe(0);
        await File.WriteAllBytesAsync(Archive, ZipCentralDirectory.Declare(await File.ReadAllBytesAsync(Archive, Token), "media/library/original.bin", 4), Token);
        await File.WriteAllTextAsync(original, "kept", Token);

        var (exitCode, output, error) = await RunAsync(host, "restore", Archive, "--force");

        exitCode.ShouldBe(1);
        output.ShouldBeEmpty();
        error.ShouldStartWith("FCMS3242: ");
        error.ShouldContain("media/library/original.bin");
        (await File.ReadAllTextAsync(original, Token)).ShouldBe("kept");
        Directory.EnumerateFiles(media.FullName, "*.restore", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    // The database a restore unpacks holds what the archive holds, so it is owner-only from its first byte, and stays so once it
    // is moved into place, whether it is new or replaces a database that others could read.
    [SqliteTheory("the backup of a SQLite database")]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public async Task RestoreUnpacksTheDatabaseReadableByItsOwnerOnlyAndKeepsItSo(bool force)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no file mode; the database takes the permissions of its folder.");
        using var source = Host(_database);
        (await RunAsync(source, "migrate")).ExitCode.ShouldBe(0);
        (await RunAsync(source, "backup", "--output", Archive)).ExitCode.ShouldBe(0);
        using var target = new SqliteFileDatabase();
        using var host = Host(target);
        var path = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(target.ConnectionString).DataSource;
        if (force)
        {
            (await RunAsync(host, "migrate")).ExitCode.ShouldBe(0);
            File.SetUnixFileMode(path, OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        UnixFileMode? unpacked = null;
        target.BeforeCheck = snapshot => unpacked = File.GetUnixFileMode(snapshot);

        var (exitCode, _, error) = force ? await RunAsync(host, "restore", Archive, "--force") : await RunAsync(host, "restore", Archive);

        exitCode.ShouldBe(0, error);
        unpacked.ShouldBe(OwnerOnly);
        File.GetUnixFileMode(path).ShouldBe(OwnerOnly);
    }
}
