using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Media;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Shouldly;
using static FluentCMS.Plugins.Media.Tests.MediaHost;

namespace FluentCMS.Plugins.Media.Tests;

internal static class Transforms
{
    public static readonly SKColor Red = new(255, 0, 0);
    public static readonly SKColor Green = new(0, 255, 0);
    public static readonly SKColor Blue = new(0, 0, 255);
    public static readonly SKColor Yellow = new(255, 255, 0);

    // A media host whose image processor is the default wrapped in a RecordingProcessor.
    public static MediaHost RecordingHost(Action<ProcessorCalls>? configure = null)
    {
        var media = new MediaHost();
        var calls = new ProcessorCalls();
        configure?.Invoke(calls);
        media.Host
            .WithServices(services => services.AddSingleton(calls))
            .Configure(cms => cms.Providers.Use<IImageProcessor, RecordingProcessor>());
        return media;
    }

    // The calls the processor gets from now on, since the tests of a class share the host.
    public static Func<(int Identified, int Processed)> CallsFrom(MediaHost media)
    {
        var calls = media.Services.GetRequiredService<ProcessorCalls>();
        var (identified, processed) = (calls.Identified, calls.Processed);
        return () => (calls.Identified - identified, calls.Processed - processed);
    }

    // Four bands from left to right, a quarter of the width each: red, green, blue and yellow.
    public static byte[] Bands(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            SKColor[] colours = [Red, Green, Blue, Yellow];
            for (var band = 0; band < 4; band++)
            {
                using var paint = new SKPaint { Color = colours[band] };
                canvas.DrawRect(SKRect.Create(band * width / 4f, 0, width / 4f, height), paint);
            }
        }

        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    // A JPEG of the bands whose EXIF says to turn it a quarter clockwise to show it (orientation 6).
    public static byte[] TurnedJpeg(int width, int height)
    {
        var jpeg = Bands(width, height, SKEncodedImageFormat.Jpeg);
        byte[] tiff = [.. "MM"u8, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08, 0x00, 0x01, 0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, 0x06, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] app1 = [0xFF, 0xE1, 0x00, (byte)(2 + 6 + tiff.Length), .. "Exif\0\0"u8, .. tiff];
        return [.. jpeg.AsSpan(0, 2), .. app1, .. jpeg.AsSpan(2)];
    }

    // A GIF of one white pixel.
    public static byte[] Gif() =>
        [.. "GIF89a"u8, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x02, 0x02, 0x44, 0x01, 0x00, 0x3B];

    // A GIF of the frames given, each white and of the size given. Each pixel is a clear code then the colour, so that the
    // codes stay three bits wide.
    public static byte[] AnimatedGif(int width, int height, int frames)
    {
        List<byte> gif = [.. "GIF89a"u8, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0x80, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00];
        for (var frame = 0; frame < frames; frame++)
        {
            gif.AddRange([0x21, 0xF9, 0x04, 0x00, 0x0A, 0x00, 0x00, 0x00]);
            gif.AddRange([0x2C, 0x00, 0x00, 0x00, 0x00, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8), 0x00, 0x02]);
            List<byte> data = [];
            int buffer = 0, bits = 0;
            void Write(int code)
            {
                buffer |= code << bits;
                bits += 3;
                while (bits >= 8)
                {
                    data.Add((byte)buffer);
                    buffer >>= 8;
                    bits -= 8;
                }
            }

            for (var pixel = 0; pixel < width * height; pixel++)
            {
                Write(4);
                Write(0);
            }

            Write(5);
            if (bits > 0)
            {
                data.Add((byte)buffer);
            }

            foreach (var block in data.Chunk(255))
            {
                gif.Add((byte)block.Length);
                gif.AddRange(block);
            }

            gif.Add(0x00);
        }

        gif.Add(0x3B);
        return [.. gif];
    }

    // An animated WebP of the frames given, each the bands and of the size given.
    public static byte[] AnimatedWebp(int width, int height, int frames)
    {
        static byte[] Chunk(string type, byte[] data) =>
            [.. Encoding.ASCII.GetBytes(type), .. LittleEndian(data.Length, 4), .. data, .. new byte[data.Length % 2]];

        static byte[] LittleEndian(int value, int length) => [.. Enumerable.Range(0, length).Select(index => (byte)(value >> (8 * index)))];

        // The image alone: the chunk of the pixels after the RIFF header of a WebP of one frame.
        var image = Bands(width, height, SKEncodedImageFormat.Webp)[12..];
        while (!image.AsSpan().StartsWith("VP8 "u8) && !image.AsSpan().StartsWith("VP8L"u8))
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(4));
            image = image[(8 + length + (length % 2))..];
        }

        byte[] size = [.. LittleEndian(width - 1, 3), .. LittleEndian(height - 1, 3)];
        var frame = Chunk("ANMF", [.. new byte[6], .. size, .. LittleEndian(100, 3), 0x00, .. image]);
        byte[] body = [.. "WEBP"u8, .. Chunk("VP8X", [0x02, 0x00, 0x00, 0x00, .. size]), .. Chunk("ANIM", new byte[6]), .. Enumerable.Repeat(frame, frames).SelectMany(bytes => bytes)];
        return [.. "RIFF"u8, .. LittleEndian(body.Length, 4), .. body];
    }

    // An animated PNG of the frames given, each the bands and of the size given, the first of which is the still image.
    public static byte[] AnimatedPng(int width, int height, int frames)
    {
        static byte[] BigEndian(int value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            return bytes;
        }

        static byte[] Chunk(string type, byte[] data)
        {
            byte[] checkedBytes = [.. Encoding.ASCII.GetBytes(type), .. data];
            var crc = uint.MaxValue;
            foreach (var item in checkedBytes)
            {
                crc ^= item;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xEDB88320;
                }
            }

            return [.. BigEndian(data.Length), .. checkedBytes, .. BigEndian((int)~crc)];
        }

        var png = Bands(width, height);
        var header = png[16..29];
        List<byte> pixels = [];
        for (var offset = 8; offset < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            if (png.AsSpan(offset + 4).StartsWith("IDAT"u8))
            {
                pixels.AddRange(png[(offset + 8)..(offset + 8 + length)]);
            }

            offset += length + 12;
        }

        var sequence = 0;
        byte[] Control() => Chunk("fcTL", [.. BigEndian(sequence++), .. BigEndian(width), .. BigEndian(height), .. new byte[8], 0x00, 0x01, 0x00, 0x0A, 0x00, 0x00]);
        List<byte> bytes = [.. png[..8], .. Chunk("IHDR", header), .. Chunk("acTL", [.. BigEndian(frames), .. BigEndian(0)]), .. Control(), .. Chunk("IDAT", [.. pixels])];
        for (var frame = 1; frame < frames; frame++)
        {
            bytes.AddRange(Control());
            bytes.AddRange(Chunk("fdAT", [.. BigEndian(sequence++), .. pixels]));
        }

        return [.. bytes, .. Chunk("IEND", [])];
    }

    public static async Task<MediaAsset> UploadAsync(HttpClient admin, byte[] bytes, string name = "photo.png")
    {
        var items = await UploadedAsync(admin, null, (name, bytes));
        return items[0].Deserialize<MediaAsset>(JsonSerializerOptions.Web)!;
    }

    public static async Task<string> UrlAsync(MediaHost media, MediaAsset asset, MediaImageOptions? options = null)
    {
        await using var scope = media.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediaService>().GetImageUrlAsync(asset, options, Token);
    }

    public static async Task<HttpResponseMessage> FetchAsync(HttpClient client, string url, string? accept = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, UriKind.Relative));
        if (accept is not null)
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        return await client.SendAsync(request, Token);
    }

    public static async Task<HttpResponseMessage> RangeAsync(HttpClient client, string url, string? range, string? ifRange = null, HttpMethod? method = null, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, new Uri(url, UriKind.Relative));
        if (range is not null)
        {
            request.Headers.TryAddWithoutValidation("Range", range).ShouldBeTrue();
        }

        if (ifRange is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Range", ifRange).ShouldBeTrue();
        }

        if (ifNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch).ShouldBeTrue();
        }

        return await client.SendAsync(request, Token);
    }

    public static async Task<(string? Type, byte[] Bytes)> ImageAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(Token);
        response.IsSuccessStatusCode.ShouldBeTrue(System.Text.Encoding.UTF8.GetString(bytes));
        return (response.Content.Headers.ContentType?.MediaType, bytes);
    }

    public static SKBitmap Decode(byte[] bytes) => SKBitmap.Decode(bytes) ?? throw new InvalidDataException("No image.");

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!;
        return json["errors"]?.AsArray().FirstOrDefault()?["code"]?.GetValue<string>() ?? json["code"]?.GetValue<string>();
    }

    // The URL with one parameter of its query changed, keeping its signature.
    public static string WithParameter(string url, string name, string value)
    {
        var parts = url.Split('?', 2);
        var pairs = parts[1].Split('&').Select(pair => pair.Split('=', 2)).ToList();
        var index = pairs.FindIndex(pair => pair[0] == name);
        if (index < 0)
        {
            pairs.Insert(0, [name, value]);
        }
        else
        {
            pairs[index] = [name, value];
        }

        return $"{parts[0]}?{string.Join('&', pairs.Select(pair => $"{pair[0]}={pair[1]}"))}";
    }
}

// The hosts the transform tests share, each started on its first use: one as configured by default, one whose image
// processor counts its calls, and one that serves unsigned URLs. A test reads only the calls its own requests made.
public sealed class TransformHosts : IAsyncDisposable
{
    public TransformHosts() =>
        UnsignedUrls.Host.WithServices(services => services.PostConfigure<MediaOptions>(options => options.RequireSignedUrls = false));

    public MediaHost Media { get; } = new();

    public MediaHost Recording { get; } = Transforms.RecordingHost();

    public MediaHost UnsignedUrls { get; } = new();

    public async ValueTask DisposeAsync()
    {
        await Media.DisposeAsync();
        await Recording.DisposeAsync();
        await UnsignedUrls.DisposeAsync();
    }
}

internal sealed class ProcessorCalls
{
    private int _identified;
    private int _processed;

    public bool EncodesAvif { get; set; }

    // Set, ProcessAsync says it has started and then waits for Hold.
    public TaskCompletionSource? Entered { get; set; }

    public TaskCompletionSource? Hold { get; set; }

    public int Identified => Volatile.Read(ref _identified);

    public int Processed => Volatile.Read(ref _processed);

    public void Identify() => Interlocked.Increment(ref _identified);

    public void Process() => Interlocked.Increment(ref _processed);
}

// The default processor, counting its calls; with EncodesAvif, it also claims AVIF and writes four bytes for it.
internal sealed class RecordingProcessor(ProcessorCalls calls) : IImageProcessor
{
    private readonly SkiaImageProcessor _inner = new();

    public bool CanDecode(string mimeType) => _inner.CanDecode(mimeType);

    public bool CanEncode(string mimeType) => (calls.EncodesAvif && mimeType == "image/avif") || _inner.CanEncode(mimeType);

    public Task<ImageHeader?> IdentifyAsync(Stream image, CancellationToken cancellationToken = default)
    {
        calls.Identify();
        return _inner.IdentifyAsync(image, cancellationToken);
    }

    public async Task ProcessAsync(Stream image, ImageTransform transform, Stream output, CancellationToken cancellationToken = default)
    {
        calls.Process();
        if (calls.Hold is { } hold)
        {
            calls.Entered?.TrySetResult();
            await hold.Task.WaitAsync(cancellationToken);
        }

        if (transform.MimeType == "image/avif")
        {
            await output.WriteAsync("AVIF"u8.ToArray(), cancellationToken);
            return;
        }

        await _inner.ProcessAsync(image, transform, output, cancellationToken);
    }
}
