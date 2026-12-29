using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FluentCMS.Rendering;

// X-FluentCMS-Signature: t=<unix seconds>,v1=<hex>[,v1=<hex>], with one v1 for each secret that signs.
internal sealed class WebhookSignature
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    private const int MaxLength = 1024;
    private const int MaxTimestampLength = 12;

    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    private readonly string timestamp;
    private readonly List<byte[]> signatures;

    private WebhookSignature(string timestamp, List<byte[]> signatures)
    {
        this.timestamp = timestamp;
        this.signatures = signatures;
    }

    // Null for a header that is not of that form.
    public static WebhookSignature? Parse(string? header)
    {
        if (header is null || header.Length > MaxLength)
        {
            return null;
        }

        string? timestamp = null;
        List<byte[]> signatures = [];
        foreach (var part in header.Split(','))
        {
            if (part.StartsWith("t=", StringComparison.Ordinal) && timestamp is null && part.Length is > 2 and <= 2 + MaxTimestampLength && part.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                timestamp = part[2..];
            }
            else if (part.StartsWith("v1=", StringComparison.Ordinal) && part.Length == 3 + (2 * HMACSHA256.HashSizeInBytes) && part.AsSpan(3).IndexOfAnyExcept(HexDigits) < 0)
            {
                signatures.Add(Convert.FromHexString(part.AsSpan(3)));
            }
            else
            {
                return null;
            }
        }

        return timestamp is not null && signatures.Count > 0 ? new WebhookSignature(timestamp, signatures) : null;
    }

    public bool IsFresh(DateTimeOffset now) =>
        Math.Abs(now.ToUnixTimeSeconds() - long.Parse(timestamp, CultureInfo.InvariantCulture)) <= Tolerance.TotalSeconds;

    // Over the body's bytes as they arrived. Every v1 is compared, so the time taken does not tell which one matched.
    public bool Matches(ReadOnlySpan<byte> body, string secret)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.ASCII.GetBytes($"{timestamp}."));
        hmac.AppendData(body);
        var expected = hmac.GetHashAndReset();

        var matched = false;
        foreach (var signature in signatures)
        {
            matched |= CryptographicOperations.FixedTimeEquals(signature, expected);
        }

        return matched;
    }
}
