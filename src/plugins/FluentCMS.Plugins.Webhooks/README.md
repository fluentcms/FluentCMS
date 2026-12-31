# FluentCMS.Plugins.Webhooks

Signed deliveries of content and cache events to the webhooks of a site, with retries and a delivery log. The webhooks are managed under `/api/management/v1/webhooks` with the permission `webhooks.manage`. Section 5.2 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) has the full design.

## Settings

The options are in `FluentCms:Webhooks`:

| Key | Default | Meaning |
| --- | --- | --- |
| `AllowPrivateNetworks` | `false` | Lets deliveries reach loopback, private, link-local and the other addresses that are not public. Turn it on only when every receiver is internal. |
| `Timeout` | `00:00:10` | How long an attempt waits for the receiver's answer, at most five minutes. |
| `Retention` | `30.00:00:00` | How long the delivery log keeps an attempt. |
| `Workers` | `2` | Workers of the `webhooks` job queue on this instance. 0 runs no deliveries here. |
| `SecretOverlap` | `1.00:00:00` | How long the secret a rotation replaces keeps signing beside the new one. `00:00:00` ends it at the rotation. |
| `DisableAfter` | unset | Disables a webhook when a delivery to it dies and every attempt to it has failed for at least this long. Unset never disables one. At most `Retention`. |

## The types of a webhook

A webhook may be limited to content types with `types`. Each is checked against the schema in force when the webhook is saved, so a type that a running host gets can be named at once. A webhook that names a type that was retired since stays as it is, and its next save must leave that type out. An event of the type that was waiting when it was retired is still delivered.

## The webhooks queue

Every attempt runs on the job queue `webhooks`: the first attempt of a delivery, its retries at 1m, 5m, 30m, 2h and 24h, a redelivery and a ping. A receiver that hangs holds the workers of this queue for its timeout, and scheduled publishing and the other jobs of the `default` queue keep running. `FluentCms:Jobs:Queues:webhooks` sets the workers too, and wins over `Workers`.

One attempt of a webhook is in flight at a time, on every instance together. An attempt waits in its webhook's queue as a `queued` row, and its job claims it by turning the row `pending` before it sends. When an attempt ends, its job wakes the one that heads the queue, so the attempts to a webhook go one after another in the order of their events, each as soon as the one before ends, and a waiting attempt holds no worker. A job that runs every minute wakes a queue whose wake-up was lost. So a slow receiver delays its own deliveries and nobody else's.

A claim that is still pending a minute after the timeout has passed is abandoned, because its worker stopped before it recorded the result. The next job to find it marks the attempt `failed` and schedules the next attempt, without sending this one again. Since the receiver may have got the abandoned attempt, it can get a delivery more than once, and ignores a repeat by its `X-FluentCMS-Delivery` header.

## Dead deliveries

A delivery whose sixth attempt fails is dead, and its activity row is `webhook.delivery_dead`, with the delivery id, the event and the number of attempts. A ping or a redelivery is tried once and makes no such row. The webhook stays enabled unless `DisableAfter` is set: then, when a delivery dies and every attempt to the webhook has failed for at least that long, the webhook is disabled, with the activity row `webhook.disabled` and the time it started failing. A ping that succeeds counts as a success, and so does a change of the webhook, one made while an attempt is in flight included: the time starts again from it. Turn the webhook back on with `POST /{id}/enable` once the receiver works.

## Changes and If-Match

A webhook has a `version`, 1 on create, that each change moves on by one. Every answer carries it, the list's items included, and a read, a create and each change give it as the `ETag`, `"7"`. `PUT /{id}` replaces the whole webhook and requires it back as `If-Match`, as a save of an entry or of settings does: without the header the `PUT` is refused with `FCMS3130` (428). `POST /{id}/enable` and `POST /{id}/disable` change only whether the webhook is on, and take `If-Match` optionally. A stale `If-Match` is refused even when the webhook is already in the state asked for. When the webhook is at another version than the one sent, the change is refused with `412` and `FCMS3105` and changes nothing; read the webhook again and retry.

## Secrets and headers

The secret is the caller's, or generated and returned by that create call only. The values of a webhook's headers are secrets too, since a receiver's credentials, such as `Authorization`, are what they are for. Both are stored protected with Data Protection. No answer holds a header's value, the one to a create included: each header is listed by name with the value `***`. Sending `***` back in a `PUT` keeps the value stored under that name, so a webhook read and sent back keeps its headers, as long as the URL keeps its scheme, host and port; a `PUT` that moves the webhook to another host has to send the values again. Only the origin is checked, so on a host that routes its tenants by path a new path keeps the values. Deliveries send the real values.

When the key ring can no longer read a webhook's headers, an answer lists none and carries `headersUnreadable: true`, and each attempt fails until they are set again. A `PUT` without headers keeps them, so a webhook read and sent back, or turned off, does not lose them; such a `PUT` that moves the webhook to another scheme, host or port is refused, and a `PUT` with headers replaces them.

Webhooks saved before the headers were protected hold them in plain JSON. They are still delivered, and the plugin protects them once the host has started, or when the webhook is next saved.

`PUT` with a new `secret` rotates it. For `SecretOverlap`, 24 hours by default, the secret it replaces still signs every delivery beside the new one, and the answers carry `previousSecretExpiresAt`. Then only the new secret signs. Change the receiver over to the new secret within that time.

## The body

`{ version, id, event, occurredAt, site, origin, actor, data, links }`, where `version` is `1`. It changes only with a change that a receiver of version 1 could misread, and a new field is not one. A redelivery sends the body exactly as it was first sent.

The body names the entry and carries none of its fields. A receiver that needs the entry fetches it when the delivery arrives: it reads `data.type`, `data.documentId` and `data.locale`, and gets the entry from `links.delivery` with a Delivery key and `locale`, or from `links.management` with a Management key for a draft. It then has the entry as its own key sees it and as it is now, even for a retry that arrives hours later, and `data.version` tells it whether what it read is older or newer than the event. For `content.unpublished`, `data.version` is the version that was live until the unpublish, not the draft's.

Two events come from the review of an entry, when the host has the workflows plugin. They change nothing of the entry, so their `data` has no `status`:

| Event | `data` |
| --- | --- |
| `content.stage_changed` | `type`, `documentId`, `locale`, `version`, `workflow`, `transition`, `fromStage`, `toStage` |
| `content.assigned` | `type`, `documentId`, `locale`, `version`, `workflow`, `assigneeIds` |

`version` is the draft's. `transition` is `null` where nobody took one: the draft changed after it entered the stage, an agent saved it, or the workflow no longer has the stage. `assigneeIds` are the ids of the admin users the entry is assigned to now, and none when it is assigned to nobody. Neither event carries the comment of a move or an email address, so `actor.name` is empty for a user whose user name is an address, as it is for an invited user until they change it; `actor.id` names them. As for every event of an entry, the webhooks of the site it happened in get it, for a global type too, and those that name types only for these.

A `cache.invalidated` delivery carries `data.tags`, the tags the host evicted, and `data.types`, the content types they name, for a receiver that tags its own cache by type: every content type for a `site:{id}` tag, the type of each `type:{site}:{type}` tag, and none for an `entry:{id}` tag alone. When the references to a removed target go, such as an asset deleted while entries name it, `data.types` names the types of those entries too, whether or not the host sets `CacheTagHeader`; `data.tags` holds their type tags only while it does.

A `content.published`, `content.unpublished`, `content.trashed` or `content.restored` delivery goes out only once the host has evicted the Delivery API's output cache for that change, or the eviction has run out of attempts, so `links.delivery` does not answer with a copy from before it. The eviction reaches the store of the instance that ran it, every instance with a shared store; with several instances on the in-memory store, the others serve their copies until `OutputCacheDuration` ends ([host configuration](../../../docs/host-configuration.md#delivery-caching)).

## Receivers

A target URL uses `https` outside Development. Deliveries do not follow redirects and do not go through a system proxy. Every delivery carries:

- `X-FluentCMS-Event`, the event's name;
- `X-FluentCMS-Delivery`, the delivery id, the same for every attempt of a delivery;
- `X-FluentCMS-Signature: t=<unix>,v1=<hex>`, with one `v1` for each secret that signs: one, or two while a rotated secret overlaps, the new one first.

A receiver:

1. recomputes HMAC-SHA256 with its secret over `t + "." + body`, the body as received, before parsing it;
2. compares the result with every `v1` in constant time, and accepts the delivery when any of them matches;
3. refuses a `t` more than five minutes from its own clock, so a captured delivery cannot be replayed later;
4. answers 2xx quickly, and ignores a delivery whose `X-FluentCMS-Delivery` it has already handled, since a retry or an attempt whose result was lost sends it again.

An ASP.NET Core site that uses [FluentCMS.Rendering](../../FluentCMS.Rendering/README.md#webhook) maps a receiver that evicts its cached pages, `app.MapFluentCmsWebhook()`. In an endpoint of your own, in C#:

```csharp
static bool Verifies(string signature, string secret, string body, DateTimeOffset now)
{
    var parts = signature.Split(',').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).ToList();
    if (parts.FirstOrDefault(part => part[0] == "t")?[1] is not { } t
        || !long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
        || Math.Abs(now.ToUnixTimeSeconds() - seconds) > 300)
    {
        return false;
    }

    var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(t + "." + body));
    var expected = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(mac));
    return parts.Where(part => part[0] == "v1").Any(part => CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(part[1])));
}
```
