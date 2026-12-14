// The same admin with and without the pseudo-cultures of the end-to-end checks (admin spec 4.17): two publishes of
// FluentCMS.Admin.App from the same folders, the second with FluentCmsAdminPseudoCultures, compared file by file. The second
// adds the satellite resources of the pseudo-cultures, and its boot configuration (_framework/dotnet.js), the gathered plugins
// manifest, which gives the menu items the pseudo-cultures' texts, and FluentCMS.Admin, which offers them, differ; every other file is the same, under the
// same name but for its fingerprint. An assembly is compared without the identity the compiler derives from all its inputs,
// its MVID and its debug directory, since the pseudo-cultures' resources are among those inputs. A compressed copy is in
// both publishes or neither, and holds its file in each; the copies themselves differ where their file does. It names each
// other difference and exits with 1.
//
//   dotnet run eng/compare-admin-publish.cs -- <publish without the pseudo-cultures> <publish with them>

// A file-based app publishes with Native AOT by default, which would restore the ILCompiler package for nothing.
#:property PublishAot=false

using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

if (args is not [var release, var pseudo] || !Directory.Exists(release) || !Directory.Exists(pseudo))
{
    Console.Error.WriteLine("usage: dotnet run eng/compare-admin-publish.cs -- <publish without the pseudo-cultures> <publish with them>");
    return 2;
}

string[] pseudoCultures = ["en-XA", "ar-XB"];
string[] allowed = ["fluentcms-admin.plugins.json", "_framework/dotnet.js", "_framework/FluentCMS.Admin.*.wasm"];

var (first, second) = (Files(release), Files(pseudo));
var problems = new List<string>();
foreach (var name in first.Keys.Except(second.Keys).Order(StringComparer.Ordinal))
{
    problems.Add($"{name} is in the publish without the pseudo-cultures only");
}

foreach (var name in second.Keys.Except(first.Keys).Where(name => !pseudoCultures.Any(culture => name.StartsWith($"_framework/{culture}/", StringComparison.Ordinal))).Order(StringComparer.Ordinal))
{
    problems.Add($"{name} is in the publish with the pseudo-cultures only");
}

foreach (var (files, which) in new[] { (first, "without"), (second, "with") })
{
    foreach (var name in files.Keys.Where(name => Compressed(name) is not null).Order(StringComparer.Ordinal))
    {
        if (!files.TryGetValue(name[..^3], out var file))
        {
            problems.Add($"{name} of the publish {which} the pseudo-cultures has no file of its own");
        }
        else if (!Decompress(files[name]).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
        {
            problems.Add($"{name} of the publish {which} the pseudo-cultures is not a copy of its file");
        }
    }
}

var compared = 0;
foreach (var name in first.Keys.Intersect(second.Keys).Where(name => Compressed(name) is null && !allowed.Contains(name, StringComparer.Ordinal)).Order(StringComparer.Ordinal))
{
    compared++;
    var (one, other) = (File.ReadAllBytes(first[name]), File.ReadAllBytes(second[name]));
    if (name.EndsWith(".wasm", StringComparison.Ordinal))
    {
        Webcil.MaskIdentity(one);
        Webcil.MaskIdentity(other);
    }

    if (!one.AsSpan().SequenceEqual(other))
    {
        problems.Add($"{name} differs");
    }
}

if (problems.Count == 0)
{
    Console.WriteLine($"ok    {compared} files are the same with and without the pseudo-cultures; {string.Join(", ", allowed)} differ, and the pseudo-cultures add {second.Keys.Count(name => Compressed(name) is null) - first.Keys.Count(name => Compressed(name) is null)} resources.");
    return 0;
}

foreach (var problem in problems)
{
    Console.WriteLine(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" ? $"::error::{problem}." : $"FAIL  {problem}.");
}

return 1;

// The files of a publish's wwwroot by their path, with the fingerprint written as *.
static Dictionary<string, string> Files(string publish)
{
    var root = Directory.Exists(Path.Combine(publish, "wwwroot")) ? Path.Combine(publish, "wwwroot") : publish;
    return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Fingerprints.Pattern().Replace(Path.GetRelativePath(root, file).Replace('\\', '/'), ".*."), StringComparer.Ordinal);
}

static string? Compressed(string name) =>
    name.EndsWith(".br", StringComparison.Ordinal) ? "br" : name.EndsWith(".gz", StringComparison.Ordinal) ? "gz" : null;

static byte[] Decompress(string file)
{
    using var stream = File.OpenRead(file);
    using Stream content = Compressed(file) == "br" ? new BrotliStream(stream, CompressionMode.Decompress) : new GZipStream(stream, CompressionMode.Decompress);
    using var bytes = new MemoryStream();
    content.CopyTo(bytes);
    return bytes.ToArray();
}

internal static partial class Fingerprints
{
    [GeneratedRegex(@"\.[0-9a-z]{10}\.(?=[0-9A-Za-z]+(\.br|\.gz)?$)")]
    public static partial Regex Pattern();
}

// An assembly as the WebAssembly publish writes it: a Webcil image inside a wasm module. Its header names the debug directory
// by RVA, and its sections map an RVA to an offset from the header; the metadata root names the #~ stream, whose first row,
// the module's, holds the index of the MVID in the #GUID heap.
internal static class Webcil
{
    public static void MaskIdentity(byte[] image)
    {
        var header = image.AsSpan().IndexOf("WbIL"u8);
        var metadata = image.AsSpan().IndexOf("BSJB"u8);
        if (header < 0 || metadata < 0)
        {
            return;
        }

        var (sections, debugRva, debugSize) = (U16(image, header + 8), U32(image, header + 20), U32(image, header + 24));
        int Offset(int rva)
        {
            for (var section = 0; section < sections; section++)
            {
                var at = header + 28 + (section * 16);
                var (size, address, pointer) = (U32(image, at), U32(image, at + 4), U32(image, at + 12));
                if (rva >= address && rva < address + size)
                {
                    return header + pointer + rva - address;
                }
            }

            return -1;
        }

        var directory = Offset(debugRva);
        for (var entry = directory; directory >= 0 && entry + 28 <= directory + debugSize; entry += 28)
        {
            Array.Clear(image, entry + 4, 4);
            var (size, data) = (U32(image, entry + 16), U32(image, entry + 20));
            if (Offset(data) is var at and >= 0)
            {
                Array.Clear(image, at, size);
            }
        }

        // The stream headers after the version string: an offset, a size and a name padded to four bytes, each.
        var versionLength = U32(image, metadata + 12);
        var streams = U16(image, metadata + 16 + versionLength + 2);
        var stream = metadata + 16 + versionLength + 4;
        var (tables, guids) = (-1, -1);
        for (var index = 0; index < streams; index++)
        {
            var offset = U32(image, stream);
            var end = Array.IndexOf(image, (byte)0, stream + 8);
            switch (Encoding.ASCII.GetString(image, stream + 8, end - stream - 8))
            {
                case "#~":
                    tables = metadata + offset;
                    break;
                case "#GUID":
                    guids = metadata + offset;
                    break;
            }

            stream = stream + 8 + ((end - stream - 8 + 4) & ~3);
        }

        if (tables < 0 || guids < 0)
        {
            return;
        }

        // After the header, a row count for each table present; the module's row is the first, after its generation and
        // its name, an index into #Strings, of four bytes when the heap sizes say so, as the MVID's into #GUID.
        var heapSizes = image[tables + 6];
        var present = BitOperations.PopCount(BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(tables + 8)));
        var module = tables + 24 + (present * 4);
        var mvidAt = module + 2 + ((heapSizes & 0x01) != 0 ? 4 : 2);
        var mvid = (heapSizes & 0x02) != 0 ? U32(image, mvidAt) : U16(image, mvidAt);
        if (mvid > 0)
        {
            Array.Clear(image, guids + ((mvid - 1) * 16), 16);
        }
    }

    private static int U16(byte[] image, int at) => BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(at));

    private static int U32(byte[] image, int at) => (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at));
}
