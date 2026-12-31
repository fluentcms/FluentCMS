using System.Globalization;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Hooks;
using FluentCMS.Plugins;
using FluentCMS.Plugins.ContentTypes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsPlugin(typeof(ContentTypesPlugin))]

namespace FluentCMS.Plugins.ContentTypes;

// The endpoints, permissions, limits and audit of the content types that are defined while the host runs (decision record
// 0017, section 10). Core keeps the definitions and puts them in force, behind IRuntimeSchema.
[FluentCmsPlugin(Name, SdkRange = "[1.5.0,2.0.0)")]
public sealed class ContentTypesPlugin : IPlugin
{
    public const string Name = "types";
    public const string Prefix = "/types";

    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        plugin.Services.AddOptions<ContentTypesOptions>()
            .BindConfiguration(ContentTypesOptions.Section)
            .Validate(
                options => options.MaxTypes > 0 && options.MaxFieldsPerType > 0 && options.MaxIndexedFieldsPerType >= 0 && options.MaxPatternLength > 0 && options.MaxEntryBytes > 0,
                $"{ContentTypesOptions.Section}: MaxTypes, MaxFieldsPerType, MaxPatternLength and MaxEntryBytes must be positive, and MaxIndexedFieldsPerType not negative.");
        plugin.Services.AddScoped<ContentTypesService>();
        plugin.Services.AddScoped<ChangeReader>();
        plugin.Services.AddScoped<UsedNames>();
        plugin.Services.AddScoped<Deletions>();
        plugin.Services.AddScoped<StoredEntry>();
        plugin.Services.AddScoped<IBeforeValidateHook<ContentDocument>, StoredEntryHook>();
        plugin.Services.AddScoped<IFieldValidator<object>, EntrySizeValidator>();

        plugin
            .AddOutboxHandler<JobDeadLetteredEvent, FailedDeletions>(FailedDeletions.Name)
            .AddPermissions<ContentTypesPermissions>()
            .AddErrorCode(ContentTypesErrorCodes.InvalidDefinitions, StatusCodes.Status400BadRequest, "Invalid definitions")
            .AddErrorCode(ContentTypesErrorCodes.VersionMissing, StatusCodes.Status400BadRequest, "Version missing")
            .AddErrorCode(ContentTypesErrorCodes.OneTypeExpected, StatusCodes.Status400BadRequest, "One type expected")
            .AddErrorCode(ContentTypesErrorCodes.AmbiguousName, StatusCodes.Status400BadRequest, "Type name is ambiguous")
            .AddErrorCode(ContentTypesErrorCodes.TypeNotFound, StatusCodes.Status404NotFound, "Type not found")
            .AddErrorCode(ContentTypesErrorCodes.FieldNotFound, StatusCodes.Status404NotFound, "Field not found")
            .AddErrorCode(ContentTypesErrorCodes.DefinedInCode, StatusCodes.Status409Conflict, "Type is defined in code")
            .AddErrorCode(ContentTypesErrorCodes.NameTaken, StatusCodes.Status409Conflict, "Type name taken")
            .AddErrorCode(ContentTypesErrorCodes.ReservedName, StatusCodes.Status400BadRequest, "Type name reserved")
            .AddErrorCode(ContentTypesErrorCodes.IdNotAccepted, StatusCodes.Status400BadRequest, "Id not accepted")
            .AddErrorCode(ContentTypesErrorCodes.OwnRequest, StatusCodes.Status400BadRequest, "Retire and restore are requests of their own")
            .AddErrorCode(ContentTypesErrorCodes.TypeRetired, StatusCodes.Status409Conflict, "Type is retired")
            .AddErrorCode(ContentTypesErrorCodes.NameUsedBefore, StatusCodes.Status409Conflict, "Type name was used before")
            .AddErrorCode(ContentTypesErrorCodes.ConfirmationMissing, StatusCodes.Status409Conflict, "Confirmation missing")
            .AddErrorCode(ContentTypesErrorCodes.UnknownKind, StatusCodes.Status400BadRequest, "Unknown kind of type")
            .AddErrorCode(ContentTypesErrorCodes.TooManyTypes, StatusCodes.Status422UnprocessableEntity, "Too many types")
            .AddErrorCode(ContentTypesErrorCodes.TooManyFields, StatusCodes.Status422UnprocessableEntity, "Too many fields")
            .AddErrorCode(ContentTypesErrorCodes.TooManyIndexedFields, StatusCodes.Status422UnprocessableEntity, "Too many indexed fields")
            .AddErrorCode(ContentTypesErrorCodes.PatternTooLong, StatusCodes.Status422UnprocessableEntity, "Pattern too long")
            .AddErrorCode(ContentTypesErrorCodes.EntryTooLarge, StatusCodes.Status422UnprocessableEntity, "Entry too large")
            .AddActivity<ContentTypeCreatedEvent>("type.created", created => Activity("type.created", created, new() { ["reusedNames"] = created.ReusedNames }))
            .AddActivity<ContentTypeChangedEvent>("type.changed", changed => Activity("type.changed", changed, new() { ["changes"] = changed.Changes, ["reusedNames"] = changed.ReusedNames }))
            .AddActivity<ContentTypeRetiredEvent>("type.retired", retired => Activity("type.retired", retired))
            .AddActivity<ContentTypeRestoredEvent>("type.restored", restored => Activity("type.restored", restored))
            .AddActivity<ContentTypeDeletedEvent>("type.deleted", deleted => Activity("type.deleted", deleted, new() { ["entries"] = Number(deleted.Entries) }))
            .AddActivity<ContentFieldRetiredEvent>("type.field_retired", retired => Activity("type.field_retired", retired, Field(retired.FieldId, retired.Field)))
            .AddActivity<ContentFieldRestoredEvent>("type.field_restored", restored => Activity("type.field_restored", restored, Field(restored.FieldId, restored.Field)))
            .AddActivity<ContentFieldDeletedEvent>("type.field_deleted", deleted => Activity("type.field_deleted", deleted, new(Field(deleted.FieldId, deleted.Field)) { ["entries"] = Number(deleted.Entries) }))
            .AddActivity<ContentTypesImportedEvent>("type.imported", imported => new ActivityEntry("type.imported")
            {
                TargetType = TargetType,
                Details = new Dictionary<string, string?> { ["version"] = Number(imported.Version), ["types"] = imported.Types, ["changes"] = Number(imported.Changes), ["reusedNames"] = imported.ReusedNames },
            });
    }

    public void Configure(IPluginAppBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapManagement(Prefix).MapContentTypesEndpoints();
    }

    private const string TargetType = "type";

    private static ActivityEntry Activity(string action, ContentTypeEvent change, Dictionary<string, string?>? details = null) => new(action)
    {
        TargetType = TargetType,
        TargetId = change.TypeId,
        TargetLabel = change.Name,
        Details = new Dictionary<string, string?>(details ?? []) { ["kind"] = change.Kind.ToString(), ["version"] = Number(change.Version) },
    };

    private static Dictionary<string, string?> Field(string id, string? name) => new() { ["fieldId"] = id, ["field"] = name };

    private static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);
}
