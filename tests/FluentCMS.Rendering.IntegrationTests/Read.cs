using System.Text.Json.Serialization;
using FluentCMS.Client;

namespace FluentCMS.Rendering.IntegrationTests;

// The note as the frontend reads it through FluentCMS.Client.
[ContentType("note")]
public sealed class NoteRead : Entry
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("slug")]
    public string? Slug { get; set; }
}
