global using FluentCMS.Admin.PseudoLocalization;
using System.Globalization;
using AngleSharp.Dom;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Admin.PseudoLocalization;

// The checks of the pseudo-cultures in the component tests of every admin assembly (spec 7), beside the marking that
// admin/eng/PseudoCulture.cs shares with the build: a visible text that is not marked did not come from a resource.
internal static partial class PseudoCulture
{
    private static readonly string[] TextAttributes =
    [
        "aria-label", "aria-description", "aria-valuetext", "aria-roledescription", "title", "placeholder", "alt", "label",
    ];

    private static readonly string[] ButtonInputTypes = ["button", "submit", "reset"];

    // A text is localized when no letter is left once its marked segments are taken out, so that a hard-coded word between
    // two resources fails, and numbers and punctuation pass.
    public static bool IsLocalized(string text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            if (c == Open)
            {
                depth++;
            }
            else if (c == Close && depth > 0)
            {
                depth--;
            }
            else if (depth == 0 && char.IsLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    // The visible texts and the text attributes of the markup that are not localized, data aside.
    public static IReadOnlyList<string> Unlocalized(INodeList nodes)
    {
        var found = new List<string>();
        foreach (var node in nodes)
        {
            Collect(node, found);
        }

        return found;
    }

    public static int TextCount(INodeList nodes) =>
        nodes.Sum(node => node.GetDescendantsAndSelf().OfType<IText>().Count(text => text.Data.Trim().Length > 0));

    private static void Collect(INode node, List<string> found)
    {
        // A style or script element holds code, not text; the library's drawer renders a style element. A kbd element names a
        // key as the keyboard prints it, as the library's command palette writes Esc and Enter.
        if (node is IElement { LocalName: "style" or "script" or "kbd" })
        {
            return;
        }

        if (node is IText text)
        {
            var value = text.Data.Trim();
            if (!IsLocalized(value))
            {
                found.Add(value);
            }
        }

        if (node is IElement element)
        {
            var attributes = element.LocalName == "input" && ButtonInputTypes.Contains(element.GetAttribute("type"))
                ? TextAttributes.Append("value")
                : TextAttributes;
            foreach (var name in attributes)
            {
                var value = element.GetAttribute(name)?.Trim();
                if (value is not null && !IsLocalized(value))
                {
                    found.Add($"{name}=\"{value}\"");
                }
            }
        }

        foreach (var child in node.ChildNodes)
        {
            Collect(child, found);
        }
    }
}

internal sealed class PseudoStringLocalizerFactory(IStringLocalizerFactory inner, CultureInfo culture) : IStringLocalizerFactory
{
    public IStringLocalizer Create(Type resourceSource) => new PseudoStringLocalizer(inner.Create(resourceSource), culture);

    public IStringLocalizer Create(string baseName, string location) => new PseudoStringLocalizer(inner.Create(baseName, location), culture);
}

// A key missing from the resources comes out unmarked, so the check also fails on it.
internal sealed class PseudoStringLocalizer(IStringLocalizer inner, CultureInfo culture) : IStringLocalizer
{
    public LocalizedString this[string name] => Mark(inner[name]);

    public LocalizedString this[string name, params object[] arguments] => Mark(inner[name, arguments]);

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => inner.GetAllStrings(includeParentCultures).Select(Mark);

    private LocalizedString Mark(LocalizedString value) =>
        value.ResourceNotFound
            ? value
            : new LocalizedString(value.Name, PseudoCulture.Transform(value.Value, culture.Name), false, value.SearchedLocation);
}
