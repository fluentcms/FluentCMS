using FluentCMS.Content;
using FluentCMS.Core.ActivityLog;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content.Hooks;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Localization;
using FluentCMS.Publishing;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// The publish gates (spec 4.5). A closed gate refuses a publish, a schedule of one and its run, unless who publishes asked to
// bypass it and holds the permission the gate names in the site, with no site limit for a global type, which every site
// shares, or is the system principal. In a scheduled run the
// system principal publishes for the one that made the schedule, so what counts is what that one may do by then.
internal sealed partial class ContentService
{
    internal const string PublishGateKey = "publishGate";

    // The permissions of the principal a schedule runs for, while its job runs, so that a publish by a hook of that run is
    // held to them as well. Null outside a run, and in one of a schedule that the system itself made.
    private EffectivePermissions? _scheduler;

    // Asked in the transaction of the write, once the principal is known to be allowed to publish. Whether a closed gate was bypassed.
    private async Task<bool> CheckPublishGatesAsync(WriteScope write, Document document, PublishGateOperation kind, bool bypass, CancellationToken cancellationToken)
    {
        // An import brings the states of its package.
        if (importMode.Active)
        {
            return false;
        }

        var permissions = write.Permissions.IsSystem && _scheduler is { } scheduler ? scheduler : write.Permissions;
        var closed = await ClosedGatesAsync(write.Operation, write.Type.Name, document.DocumentId, document.Locale, document.DraftVersion, kind, cancellationToken);
        foreach (var gate in closed)
        {
            if (!permissions.IsSystem && !(bypass && MayBypass(permissions, gate.Result, write.Type, write.Operation)))
            {
                var refused = new PublishGateClosedException(gate.Result.Code!, gate.Result.Message!);
                ActivityCode.SetSource(refused, gate.Gate);
                throw refused;
            }
        }

        _pending.AddRange(closed.Select(gate => new EntryChange(EntryChangeKind.PublishGateBypassed, write.Type.Name, document.DocumentId, document.Locale, document.DraftVersion, write.Operation)
        {
            GateCode = ActivityCode.Of(gate.Result.Code!, gate.Gate.FullName ?? gate.Gate.Name, logger),
            GatePermission = gate.Result.BypassPermission is { } permission ? ActivityCode.Of(permission, gate.Gate.FullName ?? gate.Gate.Name, logger, ActivityCode.PermissionMaxLength) : null,
            GateOperation = kind,
        }));
        return closed.Count > 0;
    }

    // What the principal of a read would meet if it published the draft of the locale read, for an entry it has just read
    // as a draft. Null when the entry has no row in the locale, so there is nothing to publish, and for a type with a field of
    // this name, whose value is the one a client reads there.
    internal async Task<ContentDocument?> ReadPublishGateAsync(string typeName, Guid id, string? locale, CancellationToken cancellationToken)
    {
        var operation = Current();
        if (schema.FindContentType(typeName) is not { } type || HasField(type, PublishGateKey))
        {
            return null;
        }

        var resolved = await ResolveLocaleAsync(operation.Site, locale ?? operation.Locale, cancellationToken);
        var documentLocale = type.Localized ? resolved : "";
        var documents = resolved == ILocaleResolver.All ? [] : await store.DocumentsAsync(type, id, operation.Site, trashed: false, cancellationToken);
        if (documents.Find(item => item.Locale == documentLocale) is not { } document)
        {
            return null;
        }

        var readingPermissions = false;
        try
        {
            if (!await gates.AnyAsync(operation.Site, cancellationToken))
            {
                return Gate(null, null, canBypass: false);
            }

            // Before the gates: one that runs past its time is left running, and may still use the context of the scope.
            readingPermissions = true;
            var permissions = await evaluator.ResolveAsync(operation, cancellationToken);
            var target = new AccessTarget(operation.Site, resolved) { EntryLocales = [.. documents.Select(item => item.Locale)], Found = true };
            var mayPublish = await evaluator.CanAccessEntryAsync(operation, type, ContentOperation.Publish, id, target, QueryStatus.Draft, cancellationToken);
            readingPermissions = false;

            var closed = await ClosedGatesAsync(operation, type.Name, id, documentLocale, document.DraftVersion, PublishGateOperation.Publish, cancellationToken);
            return closed is [{ Result: var first }, ..]
                ? Gate(first.Code, first.Message, mayPublish && closed.All(gate => MayBypass(permissions, gate.Result, type, operation)))
                : Gate(null, null, canBypass: false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A publish fails on this, but whoever reads the draft can still work on it.
            if (readingPermissions)
            {
                ContentLog.PublishGatePermissionsNotRead(logger, exception, type.Name, id, documentLocale);
            }
            else
            {
                ContentLog.PublishGateNotAsked(logger, exception, type.Name, id, documentLocale);
            }

            return Gate(ContentErrorCodes.PublishGateNotAsked, "Whether this draft may be published could not be checked. Try again later.", canBypass: false);
        }
    }

    private static ContentDocument Gate(string? code, string? message, bool canBypass) => new()
    {
        ["open"] = code is null,
        ["code"] = code,
        ["message"] = message,
        ["canBypass"] = canBypass,
    };

    private ValueTask<List<ClosedGate>> ClosedGatesAsync(OperationContext operation, string type, Guid id, string locale, int version, PublishGateOperation kind, CancellationToken cancellationToken) =>
        gates.ClosedAsync(new PublishGateContext(type, id, locale, operation.Site, version, kind, operation), cancellationToken);

    private static bool MayBypass(EffectivePermissions permissions, PublishGateResult gate, SchemaType type, OperationContext operation) =>
        permissions.IsSystem || (gate.BypassPermission is { } permission && permissions.Allows(permission, new AccessTarget(type.Scope == ContentScope.Global ? null : operation.Site, null)));

    private static bool HasField(SchemaType type, string name) => type.Fields.Any(field => field.Name == name);
}
