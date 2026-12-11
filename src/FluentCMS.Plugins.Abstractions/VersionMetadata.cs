namespace FluentCMS.Plugins;

// A route that takes If-Match, required or not, or one whose success gives the ETag, which core's operation transformer
// writes into the OpenAPI document.
internal sealed record VersionMetadata(bool IfMatch, bool Required = false);
