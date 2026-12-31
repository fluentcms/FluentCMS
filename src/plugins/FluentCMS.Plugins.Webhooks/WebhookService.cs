using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Jobs;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Webhooks;

public sealed record WebhookRequest(
    string? Name,
    string? Url,
    IReadOnlyList<string>? Events,
    IReadOnlyList<string>? Types,
    IReadOnlyDictionary<string, string>? Headers,
    bool? Enabled,
    string? Secret);

public sealed record WebhookInfo(
    Guid Id,
    Guid SiteId,
    string Name,
    string Url,
    IReadOnlyList<string> Events,
    IReadOnlyList<string> Types,
    IReadOnlyDictionary<string, string> Headers,
    bool Enabled,
    DateTimeOffset CreatedAt,
    Guid CreatedBy,
    DateTimeOffset UpdatedAt,
    Guid UpdatedBy,
    int Version)
{
    // Only in the answer of a create that generated the secret.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Secret { get; init; }

    // While the secret that the last rotation replaced still signs deliveries.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? PreviousSecretExpiresAt { get; init; }

    // While the key ring cannot read the stored headers, which headers then leaves out and a PUT without headers keeps.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HeadersUnreadable { get; init; }
}

public sealed record DeliveryInfo(
    Guid Id,
    Guid DeliveryId,
    Guid EventId,
    string Event,
    int Attempt,
    string State,
    int? StatusCode,
    long DurationMs,
    string Request,
    string? Response,
    string? Error,
    DateTimeOffset? NextRetryAt,
    DateTimeOffset CreatedAt);

public sealed record DeliveryPage(IReadOnlyList<DeliveryInfo> Items, long Total, int Page, int PageSize);

// The webhooks of the site of the current operation. Every call needs webhooks.manage in that site; a webhook of another
// site is not found. Header values are secrets like the webhook's own: no answer holds them, the one to a create included.
internal sealed partial class WebhookService(
    PluginDbContext<WebhooksPlugin> database,
    IPermissionChecker permissions,
    IOperationContextAccessor operations,
    WebhookSigning signing,
    IJobScheduler scheduler,
    IEventBus events,
    SchemaModel schema,
    IOptions<WebhooksOptions> options,
    IHostEnvironment environment,
    TimeProvider time)
{
    public const int MaxPageSize = 100;
    public const int MaxHeaders = 20;
    public const int HeaderValueMaxLength = 1024;

    // PostgreSQL holds no such text, so it is refused on every database (#4356).
    private const string NulProblem = "The text holds the character U+0000, which no text can hold.";

    // What an answer gives for the value of every header. Sent back in a PUT, it keeps the value stored under that name.
    public const string RedactedValue = "***";

    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Type", "Content-Length", "Content-Encoding", "Transfer-Encoding", "Connection", "Upgrade", "Expect", "TE", "Trailer", "Keep-Alive", "Proxy-Authorization", "Proxy-Connection", "User-Agent",
    };

    public async Task<IReadOnlyList<WebhookInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var webhooks = await database.Set<Webhook>().AsNoTracking().Where(webhook => webhook.SiteId == site.Value).ToListAsync(cancellationToken);
        return [.. webhooks.OrderBy(webhook => webhook.Name, StringComparer.Ordinal).Select(Info)];
    }

    public async Task<WebhookInfo> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        return Info(await FindAsync(site, id, tracked: false, cancellationToken));
    }

    public async Task<WebhookInfo> CreateAsync(WebhookRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var site = await RequireAsync(cancellationToken);
        var valid = await ValidateAsync(request, new Dictionary<string, string>(), cancellationToken);
        var generated = request.Secret is null ? WebhookSigning.NewSecret() : null;
        var actor = Operation().AuditPrincipal.Id;
        var now = time.GetUtcNow();
        var webhook = new Webhook
        {
            Id = Guid.CreateVersion7(),
            SiteId = site.Value,
            Secret = signing.Protect(request.Secret ?? generated!),
            CreatedAt = now,
            CreatedBy = actor,
            UpdatedAt = now,
            UpdatedBy = actor,
        };
        valid.ApplyTo(webhook, signing);

        database.Add(webhook);
        await SaveAsync(site, webhook, added: true, cancellationToken);
        await events.PublishAsync(new WebhookCreatedEvent(webhook.Id, webhook.Name), cancellationToken);
        return Info(webhook) with { Secret = generated };
    }

    // The whole webhook; a request without a secret keeps the one that is stored. A new secret keeps the one it replaces
    // signing beside it for SecretOverlap, and every write drops a replaced secret whose overlap has ended. Writing
    // protects headers that a row from before their protection holds in plain JSON. Headers the key ring cannot read are kept
    // by a request that sends none, since a client that read the webhook was given none to send back. It is based on the
    // version the caller read, so that a change made meanwhile is refused rather than written over.
    public async Task<WebhookInfo> UpdateAsync(Guid id, WebhookRequest request, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var site = await RequireAsync(cancellationToken);
        var webhook = await FindAsync(site, id, tracked: true, cancellationToken);
        Expect(webhook, expectedVersion);
        var stored = signing.TryUnprotectHeaders(webhook.Headers);
        var valid = await ValidateAsync(request, stored ?? new Dictionary<string, string>(), cancellationToken, webhook.Url, unreadable: stored is null);
        var keptHeaders = webhook.Headers;
        valid.ApplyTo(webhook, signing);
        if (stored is null && valid.Headers.Count == 0)
        {
            webhook.Headers = keptHeaders;
        }

        // Written even when unchanged: the headers were checked against this URL, so a PUT that changed the URL since the
        // read must not keep its URL beside these headers.
        database.Entry(webhook).Property(item => item.Url).IsModified = true;

        var now = Changed(webhook);
        if (request.Secret is not null)
        {
            var overlap = options.Value.SecretOverlap;
            webhook.PreviousSecret = overlap > TimeSpan.Zero ? webhook.Secret : null;
            webhook.PreviousSecretExpiresAt = overlap > TimeSpan.Zero ? now + overlap : null;
            webhook.Secret = signing.Protect(request.Secret);
        }

        await SaveAsync(site, webhook, added: false, cancellationToken);
        await events.PublishAsync(new WebhookUpdatedEvent(webhook.Id, webhook.Name, request.Secret is not null), cancellationToken);
        return Info(webhook);
    }

    // Turns the webhook on or off and changes nothing else, so that a switch need not send the whole webhook back. A webhook
    // already so is answered as it is, without a write or an event. Without an expected version it applies to whatever version
    // is stored.
    public async Task<WebhookInfo> SetEnabledAsync(Guid id, bool enabled, int? expectedVersion, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var webhook = await FindAsync(site, id, tracked: true, cancellationToken);
        Expect(webhook, expectedVersion);
        if (webhook.Enabled == enabled)
        {
            return Info(webhook);
        }

        webhook.Enabled = enabled;
        Changed(webhook);
        await SaveAsync(site, webhook, added: false, cancellationToken);
        await events.PublishAsync(new WebhookUpdatedEvent(webhook.Id, webhook.Name, SecretChanged: false), cancellationToken);
        return Info(webhook);
    }

    // What every change of a webhook writes beside its members: a new version, who and when, and the end of a replaced
    // secret whose overlap is over.
    private DateTimeOffset Changed(Webhook webhook)
    {
        var now = time.GetUtcNow();
        if (webhook.PreviousSecretExpiresAt <= now)
        {
            webhook.PreviousSecret = null;
            webhook.PreviousSecretExpiresAt = null;
        }

        webhook.Version++;
        webhook.UpdatedAt = now;
        webhook.UpdatedBy = Operation().AuditPrincipal.Id;
        return now;
    }

    private static void Expect(Webhook webhook, int? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != webhook.Version)
        {
            throw Conflict(expected, webhook.Version);
        }
    }

    // A 412 as an entry's, with core's code of a version conflict, worded for a webhook.
    private static PluginException Conflict(int expected, int current) =>
        new(WebhookErrorCodes.VersionConflict, $"The write was based on version {expected}, but the webhook is at version {current}.");

    // The webhook and its delivery log, in one transaction. A retry already scheduled finds no webhook and sends nothing; an
    // attempt that was running as the log went is left to the retention job. The event follows the commit, since a publish
    // inside the plugin's transaction is refused, and only the delete that removed the webhook raises it.
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var webhook = await FindAsync(site, id, tracked: false, cancellationToken);

        await using (var transaction = await database.BeginWriteAsync(cancellationToken))
        {
            if (await database.Set<Webhook>().Where(item => item.Id == webhook.Id).ExecuteDeleteAsync(cancellationToken) == 0)
            {
                throw new PluginException(WebhookErrorCodes.NotFound, $"The site has no webhook {id:D}.");
            }

            await database.Set<WebhookDelivery>().Where(delivery => delivery.WebhookId == webhook.Id).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await events.PublishAsync(new WebhookDeletedEvent(webhook.Id, webhook.Name), cancellationToken);
    }

    // The webhooks of a deleted site with their attempts, for the system rather than a caller, so nothing is checked. No
    // event is raised for each, since no one could read the activity of that site. A second run finds nothing.
    public async Task<(int Webhooks, int Attempts)> RemoveAllAsync(Guid siteId, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        var ids = await database.Set<Webhook>().Where(webhook => webhook.SiteId == siteId).Select(webhook => webhook.Id).ToListAsync(cancellationToken);
        var attempts = await database.Set<WebhookDelivery>().Where(delivery => ids.Contains(delivery.WebhookId)).ExecuteDeleteAsync(cancellationToken);
        var webhooks = await database.Set<Webhook>().Where(webhook => ids.Contains(webhook.Id)).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (webhooks, attempts);
    }

    // The attempts of the webhook's deliveries, newest first.
    public async Task<DeliveryPage> DeliveriesAsync(Guid id, int page, int pageSize, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            throw Invalid("pageSize", $"The page size is from 1 to {MaxPageSize}.");
        }

        if (page < 1 || (long)(page - 1) * pageSize > int.MaxValue)
        {
            throw Invalid("page", "The page number starts at 1 and is not past the end of every log.");
        }

        var webhook = await FindAsync(site, id, tracked: false, cancellationToken);
        var query = database.Set<WebhookDelivery>().AsNoTracking().Where(delivery => delivery.WebhookId == webhook.Id);
        var total = await query.LongCountAsync(cancellationToken);
        var rows = await query.OrderByDescending(delivery => delivery.CreatedAt).ThenByDescending(delivery => delivery.Attempt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new DeliveryPage([.. rows.Select(Info)], total, page, pageSize);
    }

    // Sends the body of a delivery again, once, as a new delivery.
    public async Task<Guid> RedeliverAsync(Guid id, Guid deliveryId, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var webhook = await FindAsync(site, id, tracked: false, cancellationToken);
        var sent = await database.Set<WebhookDelivery>().AsNoTracking()
            .Where(delivery => delivery.WebhookId == webhook.Id && delivery.DeliveryId == deliveryId)
            .OrderBy(delivery => delivery.Attempt)
            .Select(delivery => new { delivery.EventId, delivery.Event, delivery.RequestBody })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new PluginException(WebhookErrorCodes.DeliveryNotFound, $"The webhook {id:D} has no delivery {deliveryId:D}.");

        return await EnqueueAsync(webhook, sent.EventId, sent.Event, sent.RequestBody, cancellationToken);
    }

    // Sends a ping event, once.
    public async Task<Guid> PingAsync(Guid id, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var webhook = await FindAsync(site, id, tracked: false, cancellationToken);
        var eventId = Guid.CreateVersion7();
        return await EnqueueAsync(webhook, eventId, WebhookEvents.Ping, WebhookPayload.Ping(eventId, time.GetUtcNow(), Operation()), cancellationToken);
    }

    private async Task<Guid> EnqueueAsync(Webhook webhook, Guid eventId, string name, string body, CancellationToken cancellationToken)
    {
        var deliveryId = Guid.CreateVersion7();
        var attempt = new WebhookAttempt(webhook.Id, deliveryId, eventId, name, 1, Manual: true, body);
        await scheduler.EnqueueAsync<WebhookDeliveryJob, WebhookAttempt>(attempt, WebhookDeliveryJob.Options(webhook.SiteId), cancellationToken);
        return deliveryId;
    }

    private OperationContext Operation() =>
        operations.Current ?? throw new InvalidOperationException("The webhooks of a site are managed inside an operation, which names the site.");

    private async Task<SiteId> RequireAsync(CancellationToken cancellationToken)
    {
        var site = Operation().Site;
        await permissions.RequireAsync(WebhookPermissions.Manage, site, cancellationToken);
        return site;
    }

    private async Task<Webhook> FindAsync(SiteId site, Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var webhooks = tracked ? database.Set<Webhook>() : database.Set<Webhook>().AsNoTracking();
        return await webhooks.FirstOrDefaultAsync(webhook => webhook.Id == id && webhook.SiteId == site.Value, cancellationToken)
            ?? throw new PluginException(WebhookErrorCodes.NotFound, $"The site has no webhook {id:D}.");
    }

    // Two writers that both found the name free meet at the unique index.
    // A new webhook holds its site to its commit, so that the site's deletion waits for it and it goes with
    // DeletedSiteWebhooks, or it finds the site gone and is refused with FCMS2301 (#3586). A changed one stays in its site.
    private async Task SaveAsync(SiteId site, Webhook webhook, bool added, CancellationToken cancellationToken)
    {
        if (await NameTakenAsync(site, webhook, cancellationToken))
        {
            throw NameTaken(webhook.Name);
        }

        try
        {
            if (added)
            {
                await using var transaction = await database.BeginWriteAsync(cancellationToken);
                await database.HoldSiteAsync(site, cancellationToken);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(CancellationToken.None);
            }
            else
            {
                await database.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException) when (!added)
        {
            // Another write committed between the read and this save.
            var current = await database.Set<Webhook>().AsNoTracking().Where(item => item.Id == webhook.Id).Select(item => (int?)item.Version).FirstOrDefaultAsync(CancellationToken.None);
            throw current is { } version
                ? Conflict(webhook.Version - 1, version)
                : new PluginException(WebhookErrorCodes.NotFound, $"The site has no webhook {webhook.Id:D}.");
        }
        catch (DbUpdateException)
        {
            if (await NameTakenAsync(site, webhook, CancellationToken.None))
            {
                throw NameTaken(webhook.Name);
            }

            throw;
        }
    }

    private Task<bool> NameTakenAsync(SiteId site, Webhook webhook, CancellationToken cancellationToken) =>
        database.Set<Webhook>().AsNoTracking().AnyAsync(item => item.SiteId == site.Value && item.Name == webhook.Name && item.Id != webhook.Id, cancellationToken);

    private static PluginException NameTaken(string name) => new(WebhookErrorCodes.NameTaken, $"The site has a webhook named '{name}'.");

    // Stored holds the headers of the webhook being replaced, whose values a redacted value keeps while the URL keeps the
    // scheme, host and port of storedUrl, so that a caller cannot send them to a host of their own without knowing them.
    // Unreadable stored headers are kept by a request without headers on the same terms, so such a request that moves the
    // webhook to another origin is refused.
    private async Task<ValidRequest> ValidateAsync(WebhookRequest request, IReadOnlyDictionary<string, string> stored, CancellationToken cancellationToken, string? storedUrl = null, bool unreadable = false)
    {
        List<ValidationError> errors = [];
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > WebhookModel.NameMaxLength)
        {
            errors.Add(new("name", WebhookErrorCodes.InvalidField, $"A name is required, of at most {WebhookModel.NameMaxLength} characters."));
        }
        else if (name.Contains('\0', StringComparison.Ordinal))
        {
            errors.Add(new("name", WebhookErrorCodes.InvalidField, NulProblem));
        }

        var url = request.Url?.Trim();
        if (string.IsNullOrEmpty(url) || url.Length > WebhookModel.UrlMaxLength)
        {
            errors.Add(new("url", WebhookErrorCodes.InvalidUrl, $"A URL is required, of at most {WebhookModel.UrlMaxLength} characters."));
        }
        else if (url.Contains('\0', StringComparison.Ordinal))
        {
            errors.Add(new("url", WebhookErrorCodes.InvalidUrl, NulProblem));
        }
        else if (WebhookAddresses.UrlRefusal(url, environment.IsDevelopment()) is { } refusal)
        {
            errors.Add(new("url", WebhookErrorCodes.InvalidUrl, refusal));
        }
        else if (!options.Value.AllowPrivateNetworks && await WebhookAddresses.AddressRefusalAsync(new Uri(url), cancellationToken) is { } notPublic)
        {
            errors.Add(new("url", WebhookErrorCodes.PrivateAddress, notPublic));
        }

        var subscribed = request.Events ?? [];
        if (subscribed.Count == 0)
        {
            errors.Add(new("events", WebhookErrorCodes.UnknownEvent, $"Name one or more events: {string.Join(", ", WebhookEvents.Subscribable.Order(StringComparer.Ordinal))}."));
        }

        for (var index = 0; index < subscribed.Count; index++)
        {
            if (subscribed[index] is not { } item || !WebhookEvents.Subscribable.Contains(item))
            {
                errors.Add(new($"events[{index}]", WebhookErrorCodes.UnknownEvent, $"'{subscribed[index]}' is not an event a webhook can subscribe to."));
            }
        }

        var types = request.Types ?? [];
        for (var index = 0; index < types.Count; index++)
        {
            if (types[index] is not { } item || !schema.ContentTypes.Any(type => type.Name == item))
            {
                errors.Add(new($"types[{index}]", WebhookErrorCodes.InvalidField, $"'{types[index]}' is not a content type of the schema."));
            }
        }

        var headers = request.Headers ?? new Dictionary<string, string>();
        if (headers.Count > MaxHeaders)
        {
            errors.Add(new("headers", WebhookErrorCodes.InvalidField, $"A webhook has at most {MaxHeaders} headers."));
        }

        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sameOrigin = storedUrl is not null && url is not null && SameOrigin(storedUrl, url);
        if (unreadable && headers.Count == 0 && url is not null && !sameOrigin)
        {
            errors.Add(new("headers", WebhookErrorCodes.InvalidField, "The stored headers could not be read and are kept only while the URL keeps its scheme, host and port, so send the headers again."));
        }

        foreach (var (header, given) in headers)
        {
            var storedValue = stored.FirstOrDefault(pair => string.Equals(pair.Key, header, StringComparison.OrdinalIgnoreCase)).Value;
            var value = given == RedactedValue && sameOrigin && storedValue is { } kept ? kept : given;
            var problem = !HeaderName().IsMatch(header) ? "is not a header name"
                : !named.TryAdd(header, value) ? "is named twice"
                : ReservedHeaders.Contains(header) || header.StartsWith("X-FluentCMS-", StringComparison.OrdinalIgnoreCase) ? "is set by the delivery"
                : value == RedactedValue && storedValue is not null ? $"keeps its stored value for '{RedactedValue}' only while the URL keeps its scheme, host and port, so it needs its value"
                : value == RedactedValue ? $"has no stored value for '{RedactedValue}' to keep, so it needs its value"
                : value is null || value.Length > HeaderValueMaxLength || value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0 ? $"needs a value of at most {HeaderValueMaxLength} characters on one line"
                : null;
            if (problem is not null)
            {
                errors.Add(new($"headers.{header}", WebhookErrorCodes.InvalidField, $"The header '{header}' {problem}."));
            }
        }

        if (request.Secret is { } secret && (secret.Length < WebhookSigning.SecretMinLength || secret.Length > WebhookSigning.SecretMaxLength || string.IsNullOrWhiteSpace(secret)))
        {
            errors.Add(new("secret", WebhookErrorCodes.InvalidField, $"A secret has from {WebhookSigning.SecretMinLength} to {WebhookSigning.SecretMaxLength} characters."));
        }

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        return new ValidRequest(name!, url!, [.. subscribed.Distinct(StringComparer.Ordinal)], [.. types.Distinct(StringComparer.Ordinal)], named, request.Enabled ?? true);
    }

    // Compares what a URL is sent to, so a change of its path or query keeps the stored headers. The host is compared as
    // Uri normalizes it, without case and in its punycode form.
    private static bool SameOrigin(string stored, string url) =>
        Uri.TryCreate(stored, UriKind.Absolute, out var before)
        && Uri.TryCreate(url, UriKind.Absolute, out var after)
        && string.Equals(before.Scheme, after.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(before.IdnHost, after.IdnHost, StringComparison.OrdinalIgnoreCase)
        && before.Port == after.Port;

    private static ValidationException Invalid(string path, string message) => new([new ValidationError(path, WebhookErrorCodes.InvalidField, message)]);

    // The names of the headers, each with the redacted value; none when the key ring cannot read them, as a delivery then
    // reports, and the answer says so.
    private WebhookInfo Info(Webhook webhook)
    {
        var headers = signing.TryUnprotectHeaders(webhook.Headers);
        return new(
            webhook.Id,
            webhook.SiteId,
            webhook.Name,
            webhook.Url,
            WebhookJson.List(webhook.Events),
            WebhookJson.List(webhook.Types),
            (headers ?? new Dictionary<string, string>()).ToDictionary(header => header.Key, _ => RedactedValue),
            webhook.Enabled,
            webhook.CreatedAt,
            webhook.CreatedBy,
            webhook.UpdatedAt,
            webhook.UpdatedBy,
            webhook.Version)
        {
            PreviousSecretExpiresAt = webhook.PreviousSecretExpiresAt > time.GetUtcNow() ? webhook.PreviousSecretExpiresAt : null,
            HeadersUnreadable = headers is null,
        };
    }

    private static DeliveryInfo Info(WebhookDelivery delivery) => new(
        delivery.Id,
        delivery.DeliveryId,
        delivery.EventId,
        delivery.Event,
        delivery.Attempt,
        delivery.State,
        delivery.StatusCode,
        delivery.DurationMs,
        delivery.RequestBody,
        delivery.ResponseExcerpt,
        delivery.Error,
        delivery.NextRetryAt,
        delivery.CreatedAt);

    // RFC 9110 token characters.
    [GeneratedRegex(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderName();

    private sealed record ValidRequest(string Name, string Url, List<string> Events, List<string> Types, Dictionary<string, string> Headers, bool Enabled)
    {
        public void ApplyTo(Webhook webhook, WebhookSigning signing)
        {
            webhook.Name = Name;
            webhook.Url = Url;
            webhook.Events = WebhookJson.Of(Events);
            webhook.Types = WebhookJson.Of(Types);
            webhook.Headers = signing.ProtectHeaders(Headers);
            webhook.Enabled = Enabled;
        }
    }
}
