using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace FluentCMS.Core.Identity;

// Identity's lookup normalizer throws for a name or address of more than 256 characters that is not all ASCII (from
// Microsoft.Extensions.Identity.Core 10.0.16). No user name or address is stored longer than 256, so such a one is nobody's:
// a sign-in with it is one with an unknown name, a search for it finds nothing, and a new one is refused as invalid (#3952).
internal static class LookupNames
{
    private const int MaxLength = 256;

    public static bool Refused([NotNullWhen(true)] string? value) => value is { Length: > MaxLength } && !Ascii.IsValid(value);
}
