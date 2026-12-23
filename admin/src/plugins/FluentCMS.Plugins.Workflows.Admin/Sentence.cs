using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace FluentCMS.Plugins.Workflows.Admin;

// A text of the resources whose places take markup, such as "{0} moved version {1} to {2}, {3}." with the name in bold and
// the time as an element of its own, so that a translation keeps its own order.
internal static partial class Sentence
{
    public static RenderFragment Of(LocalizedString text, params IReadOnlyList<object?> parts) => builder =>
    {
        var at = 0;
        foreach (Match place in Places.Matches(text.Value))
        {
            builder.AddContent(0, text.Value[at..place.Index]);
            var index = int.Parse(place.ValueSpan[1..^1], CultureInfo.InvariantCulture);
            switch (index < parts.Count ? parts[index] : null)
            {
                case RenderFragment markup:
                    builder.AddContent(1, markup);
                    break;
                case { } plain:
                    builder.AddContent(2, plain.ToString());
                    break;
            }

            at = place.Index + place.Length;
        }

        builder.AddContent(3, text.Value[at..]);
    };

    // A name or a title, which may be written in another direction than the sentence.
    public static RenderFragment Strong(string text) => builder =>
    {
        builder.OpenElement(0, "strong");
        builder.AddAttribute(1, "dir", "auto");
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    public static RenderFragment Time(DateTimeOffset at, string text) => builder =>
    {
        builder.OpenElement(0, "time");
        builder.AddAttribute(1, "datetime", WorkflowTime.Machine(at));
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    [GeneratedRegex(@"\{\d\}")]
    private static partial Regex Places { get; }
}
