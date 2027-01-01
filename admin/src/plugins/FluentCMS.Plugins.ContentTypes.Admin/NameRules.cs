using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.ContentTypes.Admin;

// The names a definition takes, checked here so that a mistake shows beside its input; the server decides.
internal static partial class NameRules
{
    public const int MaxLength = 64;

    // ContentItem.ReservedFieldNames, which every entry has.
    private static readonly HashSet<string> OfEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "status", "locale", "version", "createdAt", "createdBy", "updatedAt", "updatedBy", "publishedAt", "fallbacks",
        "scheduledPublishAt", "scheduledUnpublishAt", "deletedAt", "deletedBy",
    };

    // The endpoints of the types, and pages of the admin.
    internal static readonly HashSet<string> OfTypes = new(StringComparer.Ordinal) { "deletions", "export", "import", "new", "plan" };

    // What is wrong with the name of a type, or null. One it already has is not questioned.
    public static string? TypeNameError(string name, string? known, IStringLocalizer<ContentTypesResources> L) =>
        name == known ? null
        : !IsTypeName(name) ? L["Types.New.NameShape"].Value
        : OfTypes.Contains(name) ? L["Types.New.NameReserved", name].Value
        : null;

    public static bool IsTypeName(string name) => name.Length is > 0 and <= MaxLength && TypeName().IsMatch(name);

    public static bool IsFieldName(string name) => name.Length is > 0 and <= MaxLength && FieldName().IsMatch(name);

    public static bool IsReserved(string field, string kind) => kind switch
    {
        TypeKinds.Block => field.Equals("type", StringComparison.OrdinalIgnoreCase) || field.Equals("id", StringComparison.OrdinalIgnoreCase),
        TypeKinds.Component => false,
        _ => OfEntries.Contains(field),
    };

    // "Case studies" gives case-studies, as the user wrote it: which word is the singular is not known here.
    public static string TypeNameOf(string label) => string.Join('-', Words(label)) is { Length: > MaxLength } name ? name[..MaxLength].TrimEnd('-') : string.Join('-', Words(label));

    // "Published on" gives publishedOn.
    public static string FieldNameOf(string label)
    {
        var name = string.Concat(Words(label).Select((word, index) => index == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]));
        return name.Length > MaxLength ? name[..MaxLength] : name;
    }

    // Lower case words of letters and digits without their accents, the first of which starts with a letter.
    private static List<string> Words(string label)
    {
        StringBuilder plain = new(label.Length);
        foreach (var character in label.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                plain.Append(char.ToLowerInvariant(character));
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark && character is not '\'' and not '’')
            {
                plain.Append(' ');
            }
        }

        return [.. plain.ToString().TrimStart(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex TypeName();

    [GeneratedRegex("^[a-z][a-zA-Z0-9]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldName();
}
