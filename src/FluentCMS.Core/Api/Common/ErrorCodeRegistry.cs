using System.Collections.Frozen;
using FluentCMS.Content;
using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Api.Delivery;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Commands;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Idempotency;
using FluentCMS.Core.Identity;
using FluentCMS.Core.Identity.ApiKeys;
using FluentCMS.Core.Identity.Members;
using FluentCMS.Core.Identity.Oidc;
using FluentCMS.Core.Identity.PreviewTokens;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Localization;
using FluentCMS.Core.Plugins;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Seeding;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Transfer;
using FluentCMS.Publishing;
using Microsoft.AspNetCore.Http;

namespace FluentCMS.Core.Api.Common;

// Every FCMS code the engine raises, once, with the status a client sees and a title. A code that is raised only while the
// host starts or a job runs is 500, since a request never reaches it. An unlisted code, such as a plugin's, is 422.
public static class ErrorCodeRegistry
{
    public static IReadOnlyList<ErrorCodeInfo> All { get; } =
    [
        // 11xx host, found when the host starts
        Startup(HostErrorCodes.InvalidOption, "Invalid option"),
        Startup(HostErrorCodes.GeneratedSigningKeyInProduction, "Generated signing key outside Development"),
        Startup(HostErrorCodes.NotRegistered, "FluentCMS not registered"),
        Startup(HostErrorCodes.PipelineMissing, "FluentCMS pipeline missing"),
        Startup(HostErrorCodes.PublicOriginUnsetInProduction, "Public origin unset outside Development"),
        Startup(HostErrorCodes.UnencryptedKeyRingInProduction, "Unencrypted key ring outside Development"),
        Startup(HostErrorCodes.MalformedFile, "Served file malformed"),

        // 12xx schema, found when the host starts
        Startup(SchemaErrorCodes.DuplicateType, "Duplicate content type"),
        Startup(SchemaErrorCodes.DuplicateField, "Duplicate field"),
        Startup(SchemaErrorCodes.FieldTypeNotRegistered, "Field type not registered"),
        Startup(SchemaErrorCodes.RelationTargetMissing, "Relation target missing"),
        Startup(SchemaErrorCodes.SlugSourceMissing, "Slug source missing"),
        Startup(SchemaErrorCodes.ReservedName, "Reserved name"),
        Startup(SchemaErrorCodes.NestingTooDeep, "Nesting too deep"),
        Startup(SchemaErrorCodes.LocalizableOnUnlocalizedType, "Localizable field on an unlocalized type"),
        Startup(SchemaErrorCodes.DuplicateReverseRelation, "Duplicate reverse relation"),
        Startup(SchemaErrorCodes.ComponentOrBlockMissing, "Component or block missing"),
        Startup(SchemaErrorCodes.InvalidField, "Invalid field"),
        Startup(SchemaErrorCodes.InvalidCondition, "Invalid condition"),
        Startup(SchemaErrorCodes.InvalidSchemaFile, "Invalid schema file"),
        Startup(SchemaErrorCodes.InvalidName, "Invalid name"),
        Startup(SchemaErrorCodes.InvalidType, "Invalid content type"),
        Startup(SchemaErrorCodes.InvalidProperty, "Invalid property"),
        Startup(SchemaErrorCodes.ReverseRelationOutsideContentType, "Reverse relation outside a content type"),
        Startup(SchemaErrorCodes.NameTooLong, "Name too long"),
        Startup(SchemaErrorCodes.FormerNameInUse, "Former name in use"),
        Startup(SchemaErrorCodes.InvalidTitleField, "Invalid title field"),
        Startup(SchemaErrorCodes.InvalidId, "Invalid id of a runtime type or field"),
        Startup(SchemaErrorCodes.RetiredInUse, "Retired type or field in use"),
        Startup(SchemaErrorCodes.NameOfHostType, "Runtime type with the name of a host type"),
        Startup(SchemaErrorCodes.RuntimePartInHostType, "Runtime component or block in a host type"),

        // 12xx schema, a change of the types defined at run time that is refused. A definition with one of the codes above is
        // refused with 400 (ProblemMapper).
        new(SchemaErrorCodes.DefinitionsMoved, StatusCodes.Status409Conflict, "Another change of the types came first"),
        new(SchemaErrorCodes.FixedByEntries, StatusCodes.Status409Conflict, "Fixed once there are entries"),
        new(SchemaErrorCodes.UniqueBroken, StatusCodes.Status409Conflict, "Entries share a value that is to be unique"),
        new(SchemaErrorCodes.NotRetired, StatusCodes.Status409Conflict, "Not retired"),
        new(SchemaErrorCodes.DefinitionsBusy, StatusCodes.Status409Conflict, "Another change of the schema is running"),
        new(SchemaErrorCodes.NameOfPluginRoute, StatusCodes.Status409Conflict, "Name taken by a route of a plugin"),
        new(SchemaErrorCodes.BeingDeleted, StatusCodes.Status409Conflict, "Type being deleted"),
        new(SchemaErrorCodes.UnknownId, StatusCodes.Status404NotFound, "Runtime type or field not found"),
        new(SchemaErrorCodes.NameOfRetired, StatusCodes.Status409Conflict, "Name taken by a retired type or field"),
        new(SchemaErrorCodes.StillNamed, StatusCodes.Status409Conflict, "Type still named by a field"),
        new(SchemaErrorCodes.NameHasEntries, StatusCodes.Status409Conflict, "Name with entries of another type"),
        new(SchemaErrorCodes.DefinitionsNotTaken, StatusCodes.Status409Conflict, "This instance cannot change the types"),

        // 13xx storage
        Startup(StorageErrorCodes.MissingContentSchema, "Content tables out of date"),
        Startup(StorageErrorCodes.NoDataProvider, "No data provider"),
        Startup(StorageErrorCodes.SeveralDataProviders, "Several data providers"),
        Startup(StorageErrorCodes.InvalidDatabaseSetting, "Invalid database setting"),
        Startup(StorageErrorCodes.PendingStreamMigrations, "Pending stream migrations"),
        Startup(StorageErrorCodes.ForeignMigrations, "Migrations of another provider"),
        Startup(StorageErrorCodes.MigrationsBeforeBaseline, "Migrations from before the baseline"),
        Startup(StorageErrorCodes.EarlierBaseline, "Database without a part of its baseline"),
        Startup(StorageErrorCodes.RemovedAfterMigration, "Tables of an applied migration removed"),

        // 14xx authorization and content writes
        Startup(AuthorizationErrorCodes.DuplicatePermission, "Duplicate permission"),
        Startup(AuthorizationErrorCodes.ReservedPermission, "Reserved permission"),
        Startup(AuthorizationErrorCodes.UnsupportedRowRule, "Unsupported row rule"),
        Startup(AuthorizationErrorCodes.DuplicateRowRule, "Duplicate row rule"),
        Startup(AuthorizationErrorCodes.InvalidRowRule, "Invalid row rule"),
        Invalid(AuthorizationErrorCodes.FieldNotWritable, "Field not writable"),
        Invalid(ContentErrorCodes.DuplicateBlockId, "Duplicate block id"),
        Startup(AuthorizationErrorCodes.NoOperation, "No operation context"),

        // 15xx plugin host and plugin contributions, found when the host starts, and per-site enablement; codes not listed up to 1599 are kept for later plugin work
        Startup(PluginErrorCodes.InvalidPlugin, "Invalid plugin"),
        Startup(PluginErrorCodes.InvalidName, "Invalid plugin name"),
        Startup(PluginErrorCodes.InvalidVersion, "Invalid plugin version"),
        Startup(PluginErrorCodes.InvalidSdkRange, "Invalid SDK range"),
        Startup(PluginErrorCodes.SdkNotSatisfied, "SDK version outside the plugin's range"),
        Startup(PluginErrorCodes.DuplicateName, "Duplicate plugin name"),
        Startup(PluginErrorCodes.MissingDependency, "Plugin dependency missing"),
        Startup(PluginErrorCodes.DependencyCycle, "Plugin dependency cycle"),
        Startup(SchemaErrorCodes.FieldReferenceMissing, "Field reference missing"),
        Startup(PluginErrorCodes.DuplicateFieldType, "Duplicate field type"),
        Startup(PluginErrorCodes.InvalidErrorCode, "Invalid plugin error code"),
        Startup(PluginErrorCodes.TableOutsidePrefix, "Plugin table outside its prefix"),
        Startup(PluginErrorCodes.InvalidEndpointPrefix, "Invalid plugin endpoint prefix"),
        Startup(PluginErrorCodes.SecondMigrations, "Plugin migrations added twice"),
        Startup(PluginErrorCodes.RequiredFieldReference, "Required field reference"),
        Startup(PluginErrorCodes.InvalidProtectedResource, "Invalid protected resource"),
        Startup(PluginErrorCodes.InvalidFieldTypeName, "Invalid field type name"),
        Startup(PluginErrorCodes.NameTooLong, "Plugin storage name too long"),
        Startup(PluginErrorCodes.ReservedSetting, "Reserved field type setting"),
        new(PluginErrorCodes.PluginDisabled, StatusCodes.Status404NotFound, "Plugin not enabled"),
        new(PluginErrorCodes.PluginNotFound, StatusCodes.Status404NotFound, "Plugin not found"),

        // 154x provider slots, found when the host starts
        Startup(ProviderErrorCodes.SeveralPluginsReplaceSlot, "Provider slot replaced by several plugins"),
        Startup(ProviderErrorCodes.NotASlot, "Not a provider slot"),
        Startup(ProviderErrorCodes.NotAnImplementation, "Provider slot implementation cannot be created"),
        Startup(ProviderErrorCodes.SlotsSettled, "Provider slots already settled"),
        Startup(ProviderErrorCodes.SlotDeclaredTwice, "Provider slot declared twice"),

        // 21xx validation
        Invalid(ApiErrorCodes.ValidationFailed, "Validation failed"),
        Invalid(ValidationErrorCodes.Required, "Value required"),
        Invalid(ValidationErrorCodes.MinLength, "Too short"),
        Invalid(ValidationErrorCodes.MaxLength, "Too long"),
        Invalid(ValidationErrorCodes.BelowMinimum, "Below the minimum"),
        Invalid(ValidationErrorCodes.AboveMaximum, "Above the maximum"),
        Invalid(ValidationErrorCodes.PatternMismatch, "Does not match the pattern"),
        Invalid(ValidationErrorCodes.NotAnAllowedOption, "Not an allowed option"),
        Invalid(ValidationErrorCodes.InvalidValue, "Invalid value"),
        Invalid(ValidationErrorCodes.Custom, "Validation rule failed"),
        Invalid(ValidationErrorCodes.RequiredByCondition, "Value required by a condition"),
        Invalid(ValidationErrorCodes.NotUnique, "Value not unique"),
        Invalid(ValidationErrorCodes.EmptySlug, "No slug from the source"),
        Invalid(ValidationErrorCodes.UnknownReference, "Reference not found"),
        Invalid(ValidationErrorCodes.UnsafeUrl, "Unsafe URL"),

        // 22xx query
        BadQuery(QueryErrorCodes.InvalidParameter, "Invalid query parameter"),
        BadQuery(QueryErrorCodes.UnknownField, "Unknown field"),
        BadQuery(QueryErrorCodes.OperatorNotAllowed, "Operator not allowed"),
        BadQuery(QueryErrorCodes.InvalidValue, "Invalid query value"),
        BadQuery(QueryErrorCodes.NotSortable, "Field not sortable"),
        BadQuery(QueryErrorCodes.InvalidCursor, "Invalid cursor"),
        BadQuery(QueryErrorCodes.LimitExceeded, "Query limit exceeded"),
        BadQuery(QueryErrorCodes.NotARelation, "Not a relation"),
        new(QueryErrorCodes.DraftNotAllowed, StatusCodes.Status403Forbidden, "Drafts not allowed"),
        BadQuery(QueryErrorCodes.ReverseRelation, "Reverse relation not queryable"),
        BadQuery(QueryErrorCodes.NoSearchIndex, "No search index"),

        // 23xx sites and locales
        new(SiteErrorCodes.SiteNotFound, StatusCodes.Status404NotFound, "Site not found"),
        new(SiteErrorCodes.DefaultSiteProtected, StatusCodes.Status409Conflict, "Default site protected"),
        new(SiteErrorCodes.SiteHasContent, StatusCodes.Status409Conflict, "Site has content"),
        Invalid(SiteErrorCodes.InvalidSite, "Invalid site"),
        Invalid(LocaleErrorCodes.InvalidLocale, "Invalid locale"),
        Invalid(LocaleErrorCodes.LocaleNotAllowed, "Locale not allowed"),

        // 24xx content and publishing
        new(ContentErrorCodes.SingletonExists, StatusCodes.Status409Conflict, "Singleton already exists"),
        new(ContentErrorCodes.NotPublished, StatusCodes.Status409Conflict, "Entry not published"),
        Invalid(PublishWarningCodes.UnpublishedReference, "Reference to an unpublished entry"),
        Invalid(PublishWarningCodes.UnavailableReference, "Reference to an unavailable entry"),
        new(ContentErrorCodes.DraftMovedByHook, StatusCodes.Status409Conflict, "Draft changed by a hook"),
        new(ContentErrorCodes.NotScheduled, StatusCodes.Status409Conflict, "Nothing scheduled"),
        Invalid(ContentErrorCodes.ScheduleNotInFuture, "Schedule not in the future"),
        Invalid(ContentErrorCodes.NonexistentLocalTime, "Local time does not exist"),
        new(ContentErrorCodes.ScheduledDraftChanged, StatusCodes.Status409Conflict, "Draft changed since it was scheduled"),
        new(ContentErrorCodes.HookTimedOut, StatusCodes.Status503ServiceUnavailable, "Hook timed out"),
        new(ContentErrorCodes.EntryBusy, StatusCodes.Status503ServiceUnavailable, "Entry busy"),
        new(ContentErrorCodes.EntryGone, StatusCodes.Status404NotFound, "Entry not found"),
        new(ContentErrorCodes.PublishGateClosed, StatusCodes.Status409Conflict, "Publishing needs a review"),
        new(ContentErrorCodes.PublishGateNotAsked, StatusCodes.Status503ServiceUnavailable, "Publish gate not asked"),
        new(ContentErrorCodes.AutosaveOff, StatusCodes.Status404NotFound, "Autosave is off"),
        new(ContentErrorCodes.RuntimeTypesNotTaken, StatusCodes.Status503ServiceUnavailable, "Instance being updated"),

        // 25xx jobs
        Startup(JobErrorCodes.UnknownJobType, "Unknown job type"),
        Startup(JobErrorCodes.BadPayload, "Bad job payload"),
        Startup(JobErrorCodes.InvalidCron, "Invalid cron expression"),
        Startup(JobErrorCodes.UnregisteredJob, "Unregistered job"),
        Startup(JobErrorCodes.DuplicateJobType, "Duplicate job type"),
        Startup(JobErrorCodes.InvalidRunnerOptions, "Invalid job runner options"),
        Startup(JobErrorCodes.BadActor, "Bad job actor"),
        Startup(JobErrorCodes.AttemptTimedOut, "Job attempt timed out"),

        // 26xx events
        Startup(EventErrorCodes.DuplicateOutboxHandler, "Duplicate outbox handler"),
        Startup(EventErrorCodes.PublishInForeignTransaction, "Event published in a foreign transaction"),
        Startup(EventErrorCodes.InvalidOutboxOptions, "Invalid outbox options"),

        // 27xx activity
        Startup(ActivityErrorCodes.InvalidOptions, "Invalid activity options"),
        Startup(ActivityErrorCodes.DuplicateActivity, "Duplicate activity"),
        BadQuery(ActivityErrorCodes.InvalidPage, "Invalid page"),
        Startup(ActivityErrorCodes.WriteInTransaction, "Activity written in a transaction"),

        // 28xx settings
        Startup(SettingsErrorCodes.InvalidRegistration, "Invalid settings registration"),
        new(SettingsErrorCodes.UnknownArea, StatusCodes.Status404NotFound, "Unknown settings area"),
        Invalid(SettingsErrorCodes.InvalidJson, "Invalid settings document"),
        Invalid(SettingsErrorCodes.UnknownKey, "Unknown settings key"),
        Invalid(SettingsErrorCodes.InvalidValue, "Invalid settings value"),
        new(SettingsErrorCodes.SiteNotFound, StatusCodes.Status404NotFound, "Site not found"),
        Startup(SettingsErrorCodes.WriteInTransaction, "Settings written in a transaction"),
        new(SettingsErrorCodes.VersionConflict, StatusCodes.Status412PreconditionFailed, "Settings changed since they were read"),

        // 29xx seeding
        Startup(SeedingErrorCodes.LocaleWithoutSeeder, "Locale without a seeder"),
        Startup(SeedingErrorCodes.InvalidTimeout, "Invalid seeding timeout"),

        // 30xx identity
        Startup(IdentityErrorCodes.InvalidOptions, "Invalid user options"),
        Invalid(IdentityErrorCodes.InvalidEmail, "Invalid email address"),
        new(IdentityErrorCodes.EmailTaken, StatusCodes.Status409Conflict, "Email address taken"),
        Invalid(IdentityErrorCodes.UnknownRole, "Unknown role"),
        new(IdentityErrorCodes.InvalidInvitation, StatusCodes.Status404NotFound, "Invitation not valid"),
        Invalid(IdentityErrorCodes.InvitationExpired, "Invitation expired"),
        new(IdentityErrorCodes.DeleteNotSupported, StatusCodes.Status409Conflict, "Users are deactivated, not deleted"),
        Startup(IdentityErrorCodes.NoEmailSender, "No email sender"),
        Startup(IdentityErrorCodes.WriteInTransaction, "Users written in a transaction"),
        Invalid(ApiKeyErrorCodes.InvalidName, "Invalid API key name"),
        Invalid(ApiKeyErrorCodes.UnknownSite, "Unknown site"),
        Invalid(ApiKeyErrorCodes.UnknownType, "Unknown content type"),
        Invalid(ApiKeyErrorCodes.InvalidExpiry, "Invalid API key expiry"),
        Invalid(ApiKeyErrorCodes.InvalidRateLimit, "Invalid rate limit"),
        new(ApiKeyErrorCodes.NotFound, StatusCodes.Status404NotFound, "API key not found"),
        new(ApiKeyErrorCodes.InvalidKey, StatusCodes.Status401Unauthorized, "API key not valid"),
        new(ApiKeyErrorCodes.Expired, StatusCodes.Status401Unauthorized, "API key expired"),
        new(ApiKeyErrorCodes.Revoked, StatusCodes.Status401Unauthorized, "API key revoked"),
        new(ApiKeyErrorCodes.SeveralCredentials, StatusCodes.Status401Unauthorized, "Several credentials"),
        Invalid(ApiKeyErrorCodes.EmptyBinding, "Empty API key binding"),
        Startup(OidcErrorCodes.InvalidClients, "Invalid client registration"),
        Startup(OidcErrorCodes.SigningCertificateUnusable, "Signing certificate unusable"),
        new(ApiKeyErrorCodes.AddressRefused, StatusCodes.Status401Unauthorized, "API key not allowed from this address"),
        Invalid(ApiKeyErrorCodes.InvalidAddress, "Invalid allowed address"),
        new(ApiKeyErrorCodes.NotRotatable, StatusCodes.Status409Conflict, "API key cannot be rotated"),
        Invalid(ApiKeyErrorCodes.InvalidOverlap, "Invalid rotation overlap"),
        Invalid(PreviewTokenErrorCodes.InvalidLifetime, "Invalid preview token lifetime"),
        new(PreviewTokenErrorCodes.OutsideToken, StatusCodes.Status403Forbidden, "Outside the preview token"),
        new(PreviewTokenErrorCodes.InvalidToken, StatusCodes.Status401Unauthorized, "Preview token not valid"),
        new(PreviewTokenErrorCodes.Expired, StatusCodes.Status401Unauthorized, "Preview token expired"),
        Invalid(PreviewTokenErrorCodes.InvalidUrlTemplate, "Invalid preview URL template"),
        Invalid(PreviewTokenErrorCodes.UnknownTemplateName, "Unknown type or field in a preview URL template"),
        new(RoleErrorCodes.RoleNotFound, StatusCodes.Status404NotFound, "Role not found"),
        Invalid(RoleErrorCodes.InvalidRole, "Invalid role"),
        Invalid(RoleErrorCodes.InvalidGrant, "Invalid grant"),
        new(RoleErrorCodes.RoleFixed, StatusCodes.Status409Conflict, "Role cannot be changed"),
        new(RoleErrorCodes.RoleInUse, StatusCodes.Status409Conflict, "Role in use"),
        new(RoleErrorCodes.RoleChanged, StatusCodes.Status409Conflict, "Role changed"),
        Invalid(RoleErrorCodes.LocalesOutsideContent, "Locale limit outside content"),
        new(IdentityErrorCodes.UserNotFound, StatusCodes.Status404NotFound, "User not found"),
        new(IdentityErrorCodes.SessionNotFound, StatusCodes.Status404NotFound, "Session not found"),
        new(IdentityErrorCodes.InvitationNotFound, StatusCodes.Status404NotFound, "Invitation not found"),
        Invalid(IdentityErrorCodes.InvalidUser, "Invalid user"),
        new(IdentityErrorCodes.RoleAlreadyHeld, StatusCodes.Status409Conflict, "Role already held"),
        new(IdentityErrorCodes.RoleNotHeld, StatusCodes.Status404NotFound, "Role not held"),
        new(IdentityErrorCodes.LastSuperAdmin, StatusCodes.Status409Conflict, "Last active Super Admin"),
        new(IdentityErrorCodes.TwoFactorEnabled, StatusCodes.Status409Conflict, "Two-factor sign-in is on"),
        new(IdentityErrorCodes.TwoFactorNotEnabled, StatusCodes.Status409Conflict, "Two-factor sign-in is off"),
        new(IdentityErrorCodes.NoAuthenticator, StatusCodes.Status409Conflict, "No authenticator enrolled"),
        Invalid(IdentityErrorCodes.InvalidTwoFactorCode, "Invalid two-factor code"),
        new(IdentityErrorCodes.SecondFactorRequired, StatusCodes.Status403Forbidden, "Second factor required"),
        new(IdentityErrorCodes.RecentSignInRequired, StatusCodes.Status403Forbidden, "Recent sign-in required"),

        // Admin SSO: options found when the host starts, and refusals of a sign-in that the hosted pages log
        Startup(IdentityErrorCodes.InvalidSsoOptions, "Invalid single sign-on options"),
        Startup(IdentityErrorCodes.SsoRoleNotFound, "Single sign-on role not found"),
        Startup(IdentityErrorCodes.SsoNoEmail, "No email address from the provider"),
        Startup(IdentityErrorCodes.SsoEmailTaken, "Email address of an unlinked user"),
        Startup(IdentityErrorCodes.SsoProvisioningFailed, "Single sign-on user not created"),

        // External logins: their removal over the Management API, and the invitations the hosted pages accept
        new(IdentityErrorCodes.LastWayIn, StatusCodes.Status409Conflict, "Last way to sign in"),
        new(IdentityErrorCodes.LoginNotFound, StatusCodes.Status404NotFound, "External login not found"),
        Invalid(IdentityErrorCodes.InvitationLoginRefused, "External login refused for the invitation"),
        Invalid(IdentityErrorCodes.LocalLoginDisabled, "Password sign-in is off"),

        // 31xx HTTP
        new(ApiErrorCodes.BadRequest, StatusCodes.Status400BadRequest, "Bad request"),
        new(ApiErrorCodes.Unauthorized, StatusCodes.Status401Unauthorized, "Authentication required"),
        new(ApiErrorCodes.Forbidden, StatusCodes.Status403Forbidden, "Forbidden"),
        new(ApiErrorCodes.NotFound, StatusCodes.Status404NotFound, "Not found"),
        new(ApiErrorCodes.VersionConflict, StatusCodes.Status412PreconditionFailed, "Version conflict"),
        new(ApiErrorCodes.Unavailable, StatusCodes.Status503ServiceUnavailable, "Service unavailable"),
        new(ApiErrorCodes.UnsupportedMediaType, StatusCodes.Status415UnsupportedMediaType, "Unsupported media type"),
        new(ApiErrorCodes.HttpsRequired, StatusCodes.Status403Forbidden, "HTTPS required"),
        new(ApiErrorCodes.InternalError, StatusCodes.Status500InternalServerError, "Internal error"),
        new(LimitErrorCodes.RateLimited, StatusCodes.Status429TooManyRequests, "Too many requests"),
        new(LimitErrorCodes.RequestTooLarge, StatusCodes.Status413PayloadTooLarge, "Request too large"),
        new(RequestErrorCodes.SiteOutsideBinding, StatusCodes.Status403Forbidden, "Site outside the key's binding"),
        BadQuery(RequestErrorCodes.SiteNotNamed, "Site not named"),
        BadQuery(DeliveryErrorCodes.FieldNotUnique, "Field not unique"),
        new(PreconditionErrorCodes.IfMatchRequired, StatusCodes.Status428PreconditionRequired, "If-Match required"),
        BadQuery(PreconditionErrorCodes.IfMatchInvalid, "Invalid If-Match"),
        new(JobErrorCodes.JobNotFound, StatusCodes.Status404NotFound, "Job not found"),
        new(JobErrorCodes.NotDeadLettered, StatusCodes.Status409Conflict, "Job not dead-lettered"),
        new(JobErrorCodes.NotCancellable, StatusCodes.Status409Conflict, "Job cannot be cancelled"),
        new(EventErrorCodes.DeliveryNotFound, StatusCodes.Status404NotFound, "Event delivery not found"),
        new(EventErrorCodes.DeliveryNotFailed, StatusCodes.Status409Conflict, "Event delivery not failed"),
        new(LocaleErrorCodes.LocaleNotFound, StatusCodes.Status404NotFound, "Locale not found"),
        new(LocaleErrorCodes.LocaleInUse, StatusCodes.Status409Conflict, "Locale in use"),
        new(LocaleErrorCodes.LocaleExists, StatusCodes.Status409Conflict, "Locale exists"),
        new(LocaleErrorCodes.LocaleIsFallback, StatusCodes.Status409Conflict, "Locale is a fallback"),
        BadQuery(IdempotencyErrorCodes.InvalidKey, "Invalid Idempotency-Key"),
        Invalid(IdempotencyErrorCodes.KeyReused, "Idempotency-Key used for another request"),
        new(IdempotencyErrorCodes.InProgress, StatusCodes.Status409Conflict, "Request with this Idempotency-Key still running"),

        // 316x the member pool: its options, found when the host starts, and the refusals of its APIs
        Startup(MemberErrorCodes.InvalidOptions, "Invalid member options"),
        new(MemberErrorCodes.MemberNotFound, StatusCodes.Status404NotFound, "Member not found"),
        Invalid(MemberErrorCodes.InvalidMember, "Invalid member"),
        new(MemberErrorCodes.EmailTaken, StatusCodes.Status409Conflict, "Email address of another member"),
        Invalid(MemberErrorCodes.InvalidEmail, "Invalid email address"),
        Invalid(MemberErrorCodes.InvalidPassword, "Password refused by the policy"),
        Invalid(MemberErrorCodes.InvalidToken, "Link not valid"),
        Invalid(MemberErrorCodes.WrongPassword, "Current password refused"),
        new(MemberErrorCodes.GroupNotFound, StatusCodes.Status404NotFound, "Member group not found"),
        Invalid(MemberErrorCodes.InvalidGroup, "Invalid member group"),
        new(MemberErrorCodes.GroupNameTaken, StatusCodes.Status409Conflict, "Member group name taken"),
        new(MemberErrorCodes.AlreadyInGroup, StatusCodes.Status409Conflict, "Member already in the group"),
        new(MemberErrorCodes.NotInGroup, StatusCodes.Status404NotFound, "Member not in the group"),
        new(MemberErrorCodes.NoMailLink, StatusCodes.Status409Conflict, "Member mail has nowhere to link to"),
        new(MemberErrorCodes.MemberChanged, StatusCodes.Status409Conflict, "Member changed"),

        // 318x the external providers of the member pool: a provider's options, found when the host starts, the refusals
        // of a sign-in that the member pages log, and the removal and linking of a member's external logins
        Startup(MemberErrorCodes.InvalidProvider, "Invalid member provider"),
        Startup(MemberErrorCodes.ProviderNoEmail, "No email address from the member provider"),
        Startup(MemberErrorCodes.ProviderEmailTaken, "Email address of an unlinked member"),
        Startup(MemberErrorCodes.ProviderMemberNotCreated, "Member not created through the provider"),
        new(MemberErrorCodes.LastWayIn, StatusCodes.Status409Conflict, "Last way to sign in"),
        new(MemberErrorCodes.LoginNotFound, StatusCodes.Status404NotFound, "External login not found"),
        new(MemberErrorCodes.LoginTaken, StatusCodes.Status409Conflict, "External login already linked"),
        Startup(MemberErrorCodes.ProviderRegistrationClosed, "Registration closed to the member provider"),

        // 320x to 323x transfer: the refusals of an export or an import as a whole, the codes of the items of an import's
        // report, which no response has as its own, and a contributor of a plugin, found when a transfer first runs
        Invalid(TransferErrorCodes.InvalidPackage, "Invalid package"),
        Invalid(TransferErrorCodes.UnsupportedFormat, "Package format not supported"),
        new(TransferErrorCodes.SchemaIncompatible, StatusCodes.Status409Conflict, "Package schema incompatible"),
        new(TransferErrorCodes.LocaleNotInSite, StatusCodes.Status409Conflict, "Package locale not allowed in the site"),
        new(TransferErrorCodes.PackageTooLarge, StatusCodes.Status413PayloadTooLarge, "Package too large"),
        new(TransferErrorCodes.ExportRunning, StatusCodes.Status409Conflict, "Export already running"),
        BadQuery(TransferErrorCodes.InvalidOption, "Invalid transfer option"),
        new(TransferErrorCodes.ImportRunning, StatusCodes.Status409Conflict, "Import already running"),
        new(TransferErrorCodes.IdTaken, StatusCodes.Status409Conflict, "Id taken by another item"),
        new(TransferErrorCodes.InTrash, StatusCodes.Status409Conflict, "Entry in the trash"),
        Invalid(TransferErrorCodes.InvalidItem, "Invalid package item"),
        Invalid(TransferErrorCodes.UnknownArea, "Settings area not in the instance"),
        Invalid(TransferErrorCodes.NoContributor, "No contributor for a package folder"),
        Startup(TransferErrorCodes.ItemFailed, "Package item failed"),
        Startup(TransferErrorCodes.InvalidContributor, "Invalid transfer contributor"),

        // 324x and 325x the commands export, import, backup and restore, in the host and in the fluentcms tool, whose codes
        // for what an instance answers are written out; a request never reaches either
        Startup(TransferCommandErrorCodes.BackupNotSupported, "Backup not supported by the data provider"),
        Startup(TransferCommandErrorCodes.NoDatabaseFile, "No database file"),
        Startup(TransferCommandErrorCodes.InvalidArchive, "Invalid backup archive"),
        Startup(TransferCommandErrorCodes.ArchiveNewer, "Backup of a newer FluentCMS"),
        Startup(TransferCommandErrorCodes.DatabaseExists, "Database exists"),
        Startup(TransferCommandErrorCodes.DatabaseInUse, "Database in use"),
        Startup(TransferCommandErrorCodes.MediaNotEmpty, "Media directory not empty"),
        Startup(TransferCommandErrorCodes.NoLocalMedia, "No local media storage"),
        Startup(TransferCommandErrorCodes.FileNotRead, "File not read"),
        Startup(TransferCommandErrorCodes.BackupOfAnotherSchema, "Backup of another schema or migrations"),
        Startup(TransferCommandErrorCodes.ImportNotClean, "Import reported conflicts or errors"),
        Startup("FCMS3251", "Instance refused the transfer"),
        Startup("FCMS3252", "Instance not reached for a transfer"),
        Startup("FCMS3253", "Unexpected transfer answer"),
        Startup(TransferCommandErrorCodes.UnsafeBackupDestination, "Unsafe backup destination"),
        Startup(TransferCommandErrorCodes.IncompleteBackupMedia, "Local original missing or changed in the backup"),
        Startup(TransferCommandErrorCodes.UnsafeRestoreDestination, "Unsafe restore destination"),

        // 315x the reference host (FluentCMS.Host, which this assembly does not reference, so its codes are written out) and the schema sync it allows, found when it starts
        Startup("FCMS3150", "Unknown data provider"),
        Startup("FCMS3151", "Connection string missing"),
        Startup("FCMS3152", "Unknown sample"),
        Startup("FCMS3153", "Schema file not found"),
        Startup(StorageErrorCodes.SchemaSyncNotSupported, "Schema sync not supported"),
        Startup("FCMS3155", "Key ring certificate unusable"),

        // 330x the commands that run inside the host, and 331x the fluentcms tool (FluentCMS.Cli, which this assembly does
        // not reference, so its codes are written out); a request never reaches either
        Startup(CommandErrorCodes.BadUsage, "Bad command usage"),
        Startup(CommandErrorCodes.NoEntryPoint, "Command entry point missing"),
        Startup(CommandErrorCodes.CommandFailed, "Command failed"),
        Startup(CommandErrorCodes.MigrationsPending, "Migrations pending"),
        Startup(CommandErrorCodes.UnknownStream, "Unknown migration stream"),
        Startup(CommandErrorCodes.UnknownMigration, "Unknown migration"),
        Startup(CommandErrorCodes.ScriptNotSupported, "Script not supported by the provider"),
        Startup(CommandErrorCodes.OutputNotWritten, "Output not written"),
        Startup(CommandErrorCodes.SecretsNotReprotected, "Stored values left under an older key"),
        Startup(CommandErrorCodes.SvgsNotSanitized, "Stored SVGs left as they are"),
        Startup("FCMS3310", "Host project not built"),
        Startup("FCMS3311", "Host assembly not found"),
        Startup("FCMS3312", "Host not started"),
        Startup("FCMS3313", "No content migration to remove"),
        Startup("FCMS3314", "Content migration applied"),
        Startup("FCMS3315", "Applied migrations unknown"),
        Startup("FCMS3316", "Invalid instance address or token"),
        Startup("FCMS3317", "MCP message too large"),

        // 3320 to 3334 the schema tools and doctor, inside the host and in the tool
        Startup(CommandErrorCodes.SchemaInvalid, "Schema invalid"),
        Startup(CommandErrorCodes.SchemaFileUnreadable, "Schema file unreadable"),
        Startup(CommandErrorCodes.SchemaDrift, "Schema drift"),
        Startup(CommandErrorCodes.NoAppliedSchema, "No applied schema"),
        Startup(CommandErrorCodes.AppliedSchemaUnreadable, "Applied schema unreadable"),
        Startup(CommandErrorCodes.HostWouldNotStart, "Host would not start"),
        Startup(CommandErrorCodes.MixedVersions, "FluentCMS assemblies of different versions"),
        Startup("FCMS3327", "Destructive migration refused"),
        Startup("FCMS3328", "Migration not checked"),
        Startup("FCMS3329", "Instance unreachable"),
        Startup("FCMS3330", "Instance refused the key"),
        Startup("FCMS3331", "Host schema not read"),

        // 335x the commands that administer an instance, in the host and in the tool alike, and 336x the tool's own
        Startup(CommandErrorCodes.UnknownRole, "Unknown role"),
        Startup(CommandErrorCodes.UnknownSite, "Unknown site"),
        Startup(CommandErrorCodes.PasswordNotRead, "Password not read"),
        Startup(CommandErrorCodes.UserNotFound, "User not found or deactivated"),
        Startup(CommandErrorCodes.PublicOriginRequired, "Public origin required"),
        Startup(CommandErrorCodes.UnknownJob, "Unknown recurring job"),
        Startup(CommandErrorCodes.InlineJobFailed, "Inline job failed"),
        Startup(CommandErrorCodes.UnknownSeeder, "Unknown seeder"),
        Startup(CommandErrorCodes.SeedingClaimed, "Seeding held by another run"),
        Startup(CommandErrorCodes.InvalidValue, "Invalid option value"),
        Startup("FCMS3361", "Unexpected answer from the instance"),
        Startup("FCMS3362", "Key refused by the MCP endpoint"),
        Startup("FCMS3363", "Key sent without TLS"),

        // 3335 to 3349 schema apply, inside the host
        Startup(CommandErrorCodes.ContentMigrationsExist, "Host has content migrations"),
        Startup(CommandErrorCodes.StreamsNotMigrated, "System or plugin migrations pending"),
        Startup(CommandErrorCodes.DestructiveSchemaChange, "Destructive schema change refused"),
        Startup(CommandErrorCodes.SchemaChangeNotApplicable, "Schema change cannot be applied"),
        Startup(CommandErrorCodes.SchemaApplyFailed, "Schema change failed in the database"),
        Startup(CommandErrorCodes.SchemaNotRecorded, "Schema history not written"),
        // 3370 to 3382 the generate commands: the tool's codes are written out, and the host's own are FCMS3379 and FCMS3382
        Startup("FCMS3370", "Schema snapshot unreadable"),
        Startup("FCMS3371", "Instance request failed"),
        Startup("FCMS3372", "Generated files out of date"),
        Startup("FCMS3373", "Generated files not written"),
        Startup("FCMS3374", "Invalid namespace"),
        Startup("FCMS3375", "Field type without a generated type"),
        Startup("FCMS3376", "Name without a generated identifier"),
        Startup("FCMS3377", "Conflicting schema sources"),
        Startup("FCMS3378", "Host gave no generator input"),
        Startup(GenerateErrorCodes.OpenApiUnavailable, "OpenAPI document unavailable"),
        Startup("FCMS3380", "Generated file names differ in case alone"),
        Startup("FCMS3381", "Generated file of another namespace"),
        Startup(GenerateErrorCodes.NoPaths, "OpenAPI document without paths"),
        // 339x the commands of the token keys, which run inside the host
        Startup(CommandErrorCodes.CertificateSigns, "No generated signing key to rotate"),
        Startup(CommandErrorCodes.RevocationNotForced, "Key revocation not forced"),
        // and settings remove-area
        Startup(CommandErrorCodes.SettingsAreaRegistered, "Settings area registered"),
        Startup(CommandErrorCodes.SettingsAreaRemovalNotConfirmed, "Settings area removal not confirmed"),
        Startup(CommandErrorCodes.SettingsAreaChanged, "Settings area changed during removal"),
        // and clients remove-stale
        Startup(CommandErrorCodes.ClientConfigured, "Client listed in the options"),
        Startup(CommandErrorCodes.UnknownClient, "Unknown client"),
        Startup(CommandErrorCodes.ClientNotFromOptions, "Client not registered from the options"),
        Startup(CommandErrorCodes.ClientRemovalNotConfirmed, "Client removal not confirmed"),
        Startup(CommandErrorCodes.UnknownRingKey, "Unknown key of the key ring"),
        Startup(CommandErrorCodes.DefaultRingKey, "Default key of the key ring"),
        Startup(CommandErrorCodes.RingKeyRevocationNotConfirmed, "Key ring revocation not confirmed"),
        Startup(CommandErrorCodes.ClientRemovalFailed, "Client removal refused by the database"),
    ];

    private static readonly FrozenDictionary<string, ErrorCodeInfo> byCode = All.ToFrozenDictionary(info => info.Code);

    public static ErrorCodeInfo? Find(string? code) => code is not null && byCode.TryGetValue(code, out var info) ? info : null;

    private static ErrorCodeInfo Startup(string code, string title) => new(code, StatusCodes.Status500InternalServerError, title);

    private static ErrorCodeInfo Invalid(string code, string title) => new(code, StatusCodes.Status422UnprocessableEntity, title);

    private static ErrorCodeInfo BadQuery(string code, string title) => new(code, StatusCodes.Status400BadRequest, title);
}
