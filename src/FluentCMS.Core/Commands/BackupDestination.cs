using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FluentCMS.Core.Commands;

internal static class BackupDestination
{
    private static readonly string[] JournalSuffixes = ["-wal", "-shm", "-journal"];

    static BackupDestination()
    {
        // Bind it now: binding on its first call loads ntdll exports and overwrites the status it should read.
        if (OperatingSystem.IsWindows())
        {
            _ = LastNtStatus();
        }
    }

    public static IEnumerable<FileInfo> Check(string output, string database, DirectoryInfo? media, CancellationToken cancellationToken)
    {
        if (Directory.Exists(output))
        {
            throw new CommandException(TransferCommandErrorCodes.UnsafeBackupDestination, $"{output} is a directory. Choose an archive file instead.");
        }

        var destinations = Names(output);
        var databaseNames = Names(database);
        var journals = databaseNames.SelectMany(name => JournalSuffixes.SelectMany(suffix => Names(name + suffix)));
        if (databaseNames.Concat(journals).Any(input => destinations.Any(path => CouldMatch(input, path, descendants: false)))
            || (media is not null && Names(media.FullName).Any(root => destinations.Any(path => CouldMatch(root, path, descendants: true)))))
        {
            throw new CommandException(TransferCommandErrorCodes.UnsafeBackupDestination,
                $"{output} could name the database, a journal file or a path in the local media storage. Choose an archive outside those paths.");
        }

        if (media is null)
        {
            return [];
        }

        // Check before SQLite or any writes, then use a fresh checked walk to include uploads made since the snapshot.
        foreach (var file in Files(media, cancellationToken))
        {
            CheckFileLink(file, destinations);
        }

        return Files(media, cancellationToken).Where(file => CheckFileLink(file, destinations));
    }

    private static bool CheckFileLink(FileInfo file, HashSet<string> destinations)
    {
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            var canonical = CanonicalPath(file.FullName);
            var target = file.LinkTarget;
            // Gone since enumeration, or a dangling link: no media file to copy, and no file the archive could replace.
            // An original that names it fails the verification of the archive instead.
            if (canonical is null)
            {
                return false;
            }

            if (target is null)
            {
                throw Uncertain(file.FullName);
            }

            if (Names(file.FullName).Any(input => destinations.Any(path => CouldMatch(input, path, descendants: false))))
            {
                throw new CommandException(TransferCommandErrorCodes.UnsafeBackupDestination,
                    $"The backup destination could replace the target of the media file link '{file.FullName}'. Choose another archive path.");
            }
        }

        return true;
    }

    private static IEnumerable<FileInfo> Files(DirectoryInfo root, CancellationToken cancellationToken)
    {
        var directories = new Stack<DirectoryInfo>();
        directories.Push(root);
        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemInfo[] entries;
            try
            {
                if (directory != root && (File.GetAttributes(directory.FullName) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new CommandException(TransferCommandErrorCodes.UnsafeBackupDestination,
                        $"The media directory '{directory.FullName}' is a link. Backup does not follow directory links below the local media root.");
                }

                entries = directory.GetFileSystemInfos();
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw Uncertain(directory.FullName);
            }

            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo child)
                {
                    directories.Push(child);
                }
                else
                {
                    yield return (FileInfo)entry;
                }
            }
        }
    }

    private static bool CouldMatch(string input, string output, bool descendants)
    {
        var left = Path.GetPathRoot(input)!;
        var right = Path.GetPathRoot(output)!;
        var a = input[left.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var b = output[right.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (b.Length < a.Length || (!descendants && b.Length != a.Length) || DifferentAsciiNames(left, right))
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            left = Path.Combine(left, a[i]);
            right = Path.Combine(right, b[i]);
            if (!a[i].Equals(b[i], StringComparison.OrdinalIgnoreCase)
                && (DifferentAsciiNames(a[i], b[i]) || KnownDistinctEntries(left, right)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DifferentAsciiNames(string left, string right) =>
        Ascii.IsValid(left) && Ascii.IsValid(right) && !left.Equals(right, StringComparison.OrdinalIgnoreCase);

    // Filesystems can fold a non-ASCII character to multiple letters. Don't guess that mapping, especially for
    // future journal names. If both lookups succeed, only two actual directory entries establish distinct spellings.
    private static bool KnownDistinctEntries(string input, string output)
    {
        if (CanonicalPath(output) is null)
        {
            return false;
        }

        if (CanonicalPath(input) is null)
        {
            return true;
        }

        var inputName = Path.GetFileName(input);
        var outputName = Path.GetFileName(output);
        var sawInput = false;
        var sawOutput = false;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(output)!))
            {
                var name = Path.GetFileName(entry);
                sawInput |= name == inputName;
                sawOutput |= name == outputName;
                if (sawInput && sawOutput)
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Uncertain(output);
        }

        return false;
    }

    // Keep the placement of the move and each existing ancestor's physical placement. A missing leaf takes its
    // parent's placement. Compare conservatively even on case-sensitive mounts; a case-only sibling may be refused.
    // This is a path guard in a stable, trusted mount namespace, not a file-ID check across alternate mounts or shares.
    private static HashSet<string> Names(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var names = new HashSet<string>(StringComparer.Ordinal) { path };
        var found = false;
        for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            var canonical = CanonicalPath(ancestor);
            if (canonical is null)
            {
                if (new FileInfo(ancestor).LinkTarget is not null)
                {
                    throw Uncertain(ancestor);
                }

                continue;
            }

            found = true;
            names.Add(Path.TrimEndingDirectorySeparator(Path.Join(canonical, path.AsSpan(ancestor.Length).TrimStart(Path.DirectorySeparatorChar))));
        }

        return found ? names : throw Uncertain(path);
    }

    private static CommandException Uncertain(string path) => new(TransferCommandErrorCodes.UnsafeBackupDestination,
        $"Cannot establish the location of '{path}' to check the backup destination. Choose an unambiguous path.");

    private static string? CanonicalPath(string path) => OperatingSystem.IsWindows() ? WindowsPath(path) : UnixPath(path);

    private static string? UnixPath(string path)
    {
        var resolved = RealPath(path, IntPtr.Zero);
        if (resolved == IntPtr.Zero)
        {
            return Marshal.GetLastPInvokeError() == 2 ? null : throw Uncertain(path); // ENOENT
        }

        try
        {
            return Marshal.PtrToStringUTF8(resolved)!;
        }
        finally
        {
            Free(resolved);
        }
    }

    // It calls a P/Invoke without the GC transition, bound when it is compiled: never inlined into code that compiles on Unix.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? WindowsPath(string path)
    {
        // A file deleted between the open and the lookup of its name, as a journal of a running SQLite can be, is looked up again.
        for (var attempt = 1; ; attempt++)
        {
            // Metadata access only, including for directories; SQLite is never opened by the guard.
            using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero);

            // Read before any managed call: a method's first call can run the runtime on this thread, to compile it or count
            // its calls, and that resets the thread's NTSTATUS. Only the Win32 error is kept for a P/Invoke.
            var status = RtlGetLastNtStatus();
            if (handle.IsInvalid)
            {
                // A file being deleted answers ACCESS_DENIED with STATUS_DELETE_PENDING. No file can be created at its name
                // until it is gone, so it is placed as missing; a true denial is not.
                var error = Marshal.GetLastPInvokeError();
                return error is 2 or 3 || (error == 5 && status == unchecked((int)0xC0000056)) ? null : throw Uncertain(path); // FILE/PATH_NOT_FOUND
            }

            var buffer = new char[512];
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length >= buffer.Length)
            {
                buffer = new char[length];
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            }

            if (length > 0 && length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            if (attempt == 3 || Marshal.GetLastPInvokeError() is not (2 or 3))
            {
                throw Uncertain(path);
            }
        }
    }

    // A P/Invoke without the GC transition is bound when its caller is compiled, so the static constructor binds it through
    // this method, which is compiled only on Windows: never inlined into code that compiles on Unix.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LastNtStatus() => RtlGetLastNtStatus();

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
#pragma warning disable CA2101 // POSIX realpath takes the UTF-8 bytes of the path, not a UTF-16 string.
    private static extern IntPtr RealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);
#pragma warning restore CA2101

    [DllImport("libc", EntryPoint = "free")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern void Free(IntPtr pointer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] buffer, uint size, uint flags);

    // The thread's last NTSTATUS, read straight after CreateFileW returns; if anything overwrote it, the guard refuses as before.
    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [SuppressGCTransition]
    private static extern int RtlGetLastNtStatus();
}
