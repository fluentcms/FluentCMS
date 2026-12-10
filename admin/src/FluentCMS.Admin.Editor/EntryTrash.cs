using System.Text.Json;
using FluentCMS.Admin.Api;
using FluentCMS.Admin.Shell;

using FluentCMS.Admin.Content;

namespace FluentCMS.Admin.Editor;

// An entry whose read answered 404 may be in the trash (decided in slice S3, point 2). The trash is read in one locale with
// no fallback, so it is looked up in the content locale first and then in each other locale the user reads. Only a row found
// counts: a refusal, a failure or no row in any locale finds nothing, so a user who may not look in the trash learns nothing
// of the entry.
internal static class EntryTrash
{
    public sealed record Found(ContentEntry Entry, string? Locale);

    public static async Task<Found?> FindAsync(ManagementClient client, AdminContext context, SchemaTypeDescription type, Guid id, string? site, string? locale)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(type);
        List<string?> locales = [locale];
        if (type.Localized && context.ContentLocales.Count > 1)
        {
            var first = locales[0] = locale ?? context.Site?.DefaultLocale;
            locales.AddRange((await context.ReadableLocalesAsync(type.Name)).Where(code => !string.Equals(code, first, StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var code in locales)
        {
            try
            {
                if (await client.FindInTrashAsync(type.Name, id, site, code, CancellationToken.None) is { } entry)
                {
                    return new Found(entry, code);
                }
            }
            catch (Exception exception) when (exception is ApiProblemException or HttpRequestException or TaskCanceledException or JsonException)
            {
                // A grant may be limited to locales, so another locale is still asked.
            }
        }

        return null;
    }

    // The day the entry is removed for good: its deletedAt and the days the type keeps its trash.
    public static DateTimeOffset? RemovedOn(SchemaTypeDescription type, ContentEntry entry) =>
        entry.DeletedAt is { } at && type.TrashRetentionDays is { } days ? at.AddDays(days) : null;
}
