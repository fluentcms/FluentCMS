using System.Diagnostics.CodeAnalysis;
using System.Text;
using FluentCMS.Content;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;

namespace FluentCMS.Core.Identity;

// Identity's lookup normalizer throws for a name or address of more than 256 characters that is not all ASCII (from
// Microsoft.Extensions.Identity.Core 10.0.16). No user name or address is stored longer than 256, or with a U+0000, so such a
// one is nobody's: a sign-in with it is one with an unknown name, and a new one is refused as invalid (#3952, #4356).
internal static class LookupNames
{
    private const int MaxLength = 256;

    public static bool Refused([NotNullWhen(true)] string? value) => (value is { Length: > MaxLength } && !Ascii.IsValid(value)) || NulText.In(value);

    // The text that a list of users or members is searched for, or null for every one. A longer text is no name's or address's
    // part, and SQL Server fails on a LIKE pattern of more than 4,000 characters (#4351).
    public static string? SearchText(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return null;
        }

        NulText.Refuse("search", search);
        var text = search.Trim();
        return text.Length <= MaxLength
            ? text
            : throw new ValidationException([new ValidationError("search", QueryErrorCodes.LimitExceeded, $"A search text has at most {MaxLength} characters.")]);
    }
}
