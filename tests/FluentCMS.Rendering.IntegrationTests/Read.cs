using System.Text.Json.Serialization;
using FluentCMS.Client;

namespace FluentCMS.Rendering.IntegrationTests;

// The entries as the frontend reads them through FluentCMS.Client, with the members of a generated class that a route needs.
[ContentType("note")]
public sealed class NoteRead : Entry
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

[ContentType("article")]
public sealed class ArticleRead : Entry
{
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }

    [JsonPropertyName("fallbacks")]
    public Dictionary<string, string>? Fallbacks { get; set; }
}

[ContentType("meeting")]
public sealed class MeetingRead : Entry
{
    [JsonPropertyName("startsAt")]
    public DateTimeOffset? StartsAt { get; set; }
}

[ContentType("about")]
public sealed class AboutRead : Entry
{
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

[ContentType("page")]
public sealed class PageRead : Entry
{
    [JsonPropertyName("seo")]
    public PageSeoRead? Seo { get; set; }
}

public sealed class PageSeoRead
{
    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}

public sealed class MediaRead : Entry
{
    [JsonPropertyName("width")]
    public int? Width { get; set; }

    [JsonPropertyName("height")]
    public int? Height { get; set; }

    [JsonPropertyName("alt")]
    public string? Alt { get; set; }

    [JsonPropertyName("urls")]
    public MediaUrls? Urls { get; set; }
}
