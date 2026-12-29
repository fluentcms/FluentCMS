using System.Text.Json;
using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using FluentCMS.Sites;

namespace FluentCMS.Core.Content;

// Fields is null in the answer of a write, whose caller has them. CurrentVersion is the draft version of the entry now, in
// the locale: 0 for an entry not created yet or a locale it does not have.
// Tag is what the next write or removal has to name.
internal sealed record AutosaveInfo(int BaseVersion, int CurrentVersion, string Tag, DateTimeOffset UpdatedAt, JsonObject? Fields);

// What a user typed and has not saved, kept beside the entry and never in it (ADR 0015): no validation, hook, version or
// event. It belongs to the signed-in user alone, so the key is always the caller's own.
internal sealed partial class ContentService
{
    // The tag of an autosave that is not there yet.
    internal const string NoAutosaveTag = "0";

    // A null id is an entry not created yet. Null when nothing is kept.
    internal async Task<AutosaveInfo?> GetAutosaveAsync(string type, Guid? id, CancellationToken cancellationToken)
    {
        using var span = Span("autosave", type);

        var user = AutosaveUser();
        var write = await BeginAsync(type, AutosaveOperation(id), cancellationToken);
        var (_, current) = await ReachForAutosaveAsync(write, id, cancellationToken);
        return await autosaves.FindAsync(AutosaveKeyOf(user, write.Site, write.Type, id, write.DocumentLocale), cancellationToken) is { } row
            ? new AutosaveInfo(row.BaseVersion, current, AutosaveTag(row), row.UpdatedAt, ReadableAutosave(write, row))
            : null;
    }

    // expectedTag is that of the autosave the caller read or wrote last, or NoAutosaveTag for none yet. A newer version of
    // the entry refuses nothing, since typed text would be lost; the answer says so.
    internal async Task<AutosaveInfo> SetAutosaveAsync(string type, Guid? id, int baseVersion, JsonElement fields, string expectedTag, CancellationToken cancellationToken)
    {
        using var span = Span("set-autosave", type);

        var user = AutosaveUser();
        var write = await BeginAsync(type, AutosaveOperation(id), cancellationToken);
        return await InTransactionAsync(
            async () =>
            {
                var (target, current) = await ReachForAutosaveAsync(write, id, cancellationToken);
                var writable = await evaluator.WritableFieldsAsync(write.Operation, write.Type, AutosaveOperation(id), id, target, cancellationToken);
                var key = AutosaveKeyOf(user, write.Site, write.Type, id, write.DocumentLocale);
                var next = new AutosaveRow
                {
                    Id = Guid.CreateVersion7(),
                    UserId = key.UserId,
                    SiteId = key.SiteId,
                    Type = key.Type,
                    EntryId = key.EntryId,
                    Locale = key.Locale,
                    BaseVersion = baseVersion,
                    Stamp = Guid.NewGuid(),
                    Fields = AutosaveJson(write.Type, fields, writable),
                    UpdatedAt = time.GetUtcNow(),
                };

                var stored = await autosaves.FindAsync(key, cancellationToken);
                if (AutosaveTag(stored) != expectedTag)
                {
                    throw AutosaveConflict();
                }

                if (stored is null)
                {
                    // As for a new entry: a site deleted on another instance, whose cache here still has it, is refused.
                    if (!await provider.LockSiteAsync(context, key.SiteId, exclusive: false, cancellationToken))
                    {
                        throw new ValidationException([new ValidationError("site", SiteErrorCodes.SiteNotFound, $"There is no site {key.SiteId}.")]);
                    }

                    await autosaves.AddAsync(next, cancellationToken);
                }
                else if (!await autosaves.ReplaceAsync(stored, next, cancellationToken))
                {
                    throw AutosaveConflict();
                }

                return new AutosaveInfo(baseVersion, current, AutosaveTag(next), next.UpdatedAt, null);
            },
            cancellationToken);
    }

    // Asks for no permission on the entry, which may be gone or out of the user's reach by now. That there is none is no
    // conflict: what the caller wants is done.
    internal async Task RemoveAutosaveAsync(string type, Guid? id, string expectedTag, CancellationToken cancellationToken)
    {
        using var span = Span("remove-autosave", type);

        var user = AutosaveUser();
        var operation = Current();
        var known = schema.FindContentType(type)
            ?? throw new ValidationException([new ValidationError("type", QueryErrorCodes.UnknownField, $"'{type}' is not a content type.")]);
        var locale = known.Localized ? await ResolveLocaleAsync(operation.Site, operation.Locale, cancellationToken) : "";
        await InTransactionAsync(
            async () =>
            {
                // One that was there and is gone when it is removed went by another removal, unless a newer one took its place.
                var key = AutosaveKeyOf(user, operation.Site, known, id, locale);
                if (await autosaves.FindAsync(key, cancellationToken) is { } stored
                    && (AutosaveTag(stored) != expectedTag
                        || (!await autosaves.RemoveAsync(stored, cancellationToken) && await autosaves.FindAsync(key, cancellationToken) is not null)))
                {
                    throw AutosaveConflict();
                }

                return true;
            },
            cancellationToken);
    }

    private Guid AutosaveUser()
    {
        if (Current().Principal is not { Kind: PrincipalKind.AdminUser } user)
        {
            throw new ManagementAccessDeniedException("An autosave belongs to a user; the caller is not one.");
        }

        return writeOptions.Autosave
            ? user.Id
            : throw new ValidationException([new ValidationError("", ContentErrorCodes.AutosaveOff, "Autosave is turned off on this host.")]);
    }

    private static AutosaveKey AutosaveKeyOf(Guid user, SiteId site, SchemaType type, Guid? id, string locale) =>
        new(user, site.Value, type.Name, id ?? Guid.Empty, locale);

    private static string AutosaveTag(AutosaveRow? row) => row?.Stamp.ToString("N") ?? NoAutosaveTag;

    private static ContentOperation AutosaveOperation(Guid? id) => id is null ? ContentOperation.Create : ContentOperation.Update;

    // Reading an autosave needs what a save of the entry would, as writing one does: a user who lost the entry no longer
    // reads its fields here.
    private async Task<(AccessTarget Target, int CurrentVersion)> ReachForAutosaveAsync(WriteScope write, Guid? id, CancellationToken cancellationToken)
    {
        if (id is not { } entry)
        {
            return (write.Target, 0);
        }

        var documents = await store.DocumentsAsync(write.Type, entry, write.Site, trashed: false, cancellationToken);
        if (documents.Count == 0)
        {
            throw new EntryNotFoundException(write.Type.Name, entry);
        }

        var existing = documents.Find(document => document.Locale == write.DocumentLocale);
        var target = SaveTarget(write, documents, existing);
        return await evaluator.CanAccessEntryAsync(write.Operation, write.Type, ContentOperation.Update, entry, target, QueryStatus.Draft, cancellationToken)
            ? (target, existing?.DraftVersion ?? 0)
            : throw new EntryNotFoundException(write.Type.Name, entry);
    }

    // Unfinished text is what an autosave is for, so no value is checked, and a field the save would refuse is left out
    // rather than refused with the others.
    private static string AutosaveJson(SchemaType type, JsonElement fields, WritableFields writable)
    {
        JsonObject kept = [];
        foreach (var property in fields.EnumerateObject())
        {
            if (type.FindField(property.Name) is { Hidden: false, ReadOnly: false } field && writable.Includes(field.Name))
            {
                kept[field.Name] = JsonValueNode(property.Value);
            }
        }

        try
        {
            return kept.ToJsonString(JsonDepth.Serializer);
        }
        catch (InvalidOperationException)
        {
            // JSON may hold half of a surrogate pair, which is no text and which no answer could write back.
            throw new ValidationException([new ValidationError("fields", ValidationErrorCodes.InvalidValue, "The fields hold a string that is not valid text.")]);
        }
    }

    private static JsonNode? JsonValueNode(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Object => JsonObject.Create(value),
        JsonValueKind.Array => JsonArray.Create(value),
        _ => JsonValue.Create(value),
    };

    // As a version is read: under the names the fields have now, without a field the type no longer has or the caller may no
    // longer read, and without a URL a write would refuse. A field the user emptied is there as null.
    private JsonObject ReadableAutosave(WriteScope write, AutosaveRow row)
    {
        var kept = VersionSnapshot.Parse(schema, write.Type, row.Fields, richTextOptions.Links);
        JsonObject fields = [];
        foreach (var field in write.Type.Fields)
        {
            if (!field.Hidden && kept.TryGetPropertyValue(field.Name, out var value) && write.Permissions.CanReadField(write.Type, field.Name, write.Target))
            {
                var visible = value?.DeepClone();
                HiddenFields.Remove(schema, visible, field, dropUnknown: true);
                fields[field.Name] = visible;
            }
        }

        return fields;
    }

    private static ValidationException AutosaveConflict() =>
        new([new ValidationError("", ApiErrorCodes.VersionConflict, "The autosave changed since it was read; read it again and retry.")]);
}
