using System.Globalization;
using System.IO.Compression;
using FluentCMS.Content;

namespace FluentCMS.Core.Transfer;

// One file of a package as an import reads it (spec 4.14). The import checks the sizes the zip declares, and before .NET
// 10.0.16 a stored entry yields its compressed size whatever its declared one, so a file that yields more than it declares
// is refused with FCMS3200. Since 10.0.16 a stored entry stops at its declared size, as a deflated one always did, so a
// file opened without a budget, as the import opens each file it reads through before any write, is refused as well when
// what it yields does not have the CRC-32 its entry declares. A file opened with the budget is held to its CRC-32 too, so a
// file cut at its declared size is refused when it is read to its end, wherever its compressed size falls (#3608).
// Opened with the import's budget, a .jsonl file is refused too once a line is longer than FluentCms:Transfer:MaxLineLength,
// before a reader holds it whole, and a refusal is the budget's, which every later open throws again.
internal sealed class PackageEntryStream(Stream inner, string path, long declared, uint? checksum, PackageBudget? budget, int? lineLimit) : Stream
{
    private static readonly uint[] ChecksumTable = CreateChecksumTable();

    private long _read;
    private long _line;
    private uint _checksum = uint.MaxValue;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public static async Task<PackageEntryStream> OpenAsync(ZipArchiveEntry entry, CancellationToken cancellationToken) =>
        new(await entry.OpenAsync(cancellationToken), entry.FullName, entry.Length, entry.Crc32, null, null);

    public static async Task<PackageEntryStream> OpenAsync(ZipArchiveEntry entry, PackageBudget budget, CancellationToken cancellationToken)
    {
        budget.Open(entry);
        return new(await entry.OpenAsync(cancellationToken), entry.FullName, entry.Length, entry.Crc32, budget, budget.LineLimit(entry));
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int read;
        try
        {
            read = inner.Read(buffer, offset, count);
        }
        catch (InvalidDataException exception)
        {
            throw Unreadable(exception);
        }

        return Count(buffer.AsSpan(offset, read), read == 0 && count > 0);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read;
        try
        {
            read = await inner.ReadAsync(buffer, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            throw Unreadable(exception);
        }

        return Count(buffer.Span[..read], read == 0 && !buffer.IsEmpty);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Count(ReadOnlySpan<byte> read, bool ended)
    {
        _read += read.Length;
        if (_read > declared)
        {
            throw Refuse($"{path} of the package holds more than the {declared.ToString(CultureInfo.InvariantCulture)} bytes its zip entry declares.");
        }

        if (checksum is { } expected)
        {
            foreach (var value in read)
            {
                _checksum = ChecksumTable[(byte)(_checksum ^ value)] ^ (_checksum >> 8);
            }

            if (ended && ~_checksum != expected)
            {
                throw Refuse($"{path} of the package is not the file its zip entry declares: the {_read.ToString(CultureInfo.InvariantCulture)} bytes it yields do not have the entry's CRC-32.");
            }
        }

        if (lineLimit is { } limit)
        {
            var rest = read;
            int end;
            while ((end = rest.IndexOf((byte)'\n')) >= 0)
            {
                CheckLine(_line + end, limit);
                _line = 0;
                rest = rest[(end + 1)..];
            }

            _line += rest.Length;
            CheckLine(_line, limit);
        }

        return read.Length;
    }

    private void CheckLine(long length, int limit)
    {
        if (length > limit)
        {
            throw Refuse($"{path} of the package has a line longer than {limit.ToString(CultureInfo.InvariantCulture)} bytes, FluentCms:Transfer:MaxLineLength.");
        }
    }

    // The CRC-32 of a zip: the reflected polynomial 0xEDB88320, a byte at a time.
    private static uint[] CreateChecksumTable()
    {
        var table = new uint[256];
        for (var index = 0u; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 1) == 0 ? value >> 1 : (value >> 1) ^ 0xEDB88320u;
            }

            table[index] = value;
        }

        return table;
    }

    // Compressed data that cannot be read refuses the package as a bound does, so that the run stops with it too.
    private ValidationException Unreadable(InvalidDataException exception) => Refuse($"{path} of the package cannot be read: {exception.Message}");

    private ValidationException Refuse(string message) => budget?.Refuse(path, message) ?? TransferImporter.Invalid(message);
}
