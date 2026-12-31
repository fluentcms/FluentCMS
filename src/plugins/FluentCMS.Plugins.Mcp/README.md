# FluentCMS.Plugins.Mcp

The Model Context Protocol server of FluentCMS: an agent or an IDE connects to `/mcp` and works as the user or key it signed in with. It has tools for content and media, and serves the tools, resources and prompts that plugins add through the contracts of `FluentCMS.Agents`. Section 5.4 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md) has the full design.

## Connecting

The endpoint is `POST /mcp`, Streamable HTTP through [`ModelContextProtocol.AspNetCore`](https://www.nuget.org/packages/ModelContextProtocol.AspNetCore). It is stateless: every request is answered on its own, so any instance answers any request and nothing is kept between requests. There is no `GET` stream, no session and no legacy SSE endpoint. A client of a revision up to `2025-11-25` connects with `initialize`, and a newer one without it.

A caller is one of:

- a bearer token of the authorization server with the `mcp` scope. A client registered under `FluentCms:Clients:Applications` lists `mcp` in its `Scopes` to ask for it;
- an API key, sent as `Authorization: ApiKey <key>` or `X-Api-Key`. A Management key works as it does on the Management API, and a Delivery or Preview key reads what its class reads.

A request without credentials is answered 401 with `WWW-Authenticate: Bearer resource_metadata="..."`, and a token without the scope 403 with `error="insufficient_scope"`. The metadata (RFC 9728) is at `/.well-known/oauth-protected-resource/mcp` and `/.well-known/oauth-protected-resource`, open to anyone. It names the public URL of `/mcp`, the authorization server, the `mcp` scope and the `header` bearer method. The authorization server takes that URL as the `resource` parameter of an authorization or token request (RFC 8707) and refuses any other with `invalid_target`.

The URLs are built from `FluentCms:PublicOrigin` and the path base, and from the request when no public origin is set. Under a path base such as `/cms` the metadata is at `/cms/.well-known/oauth-protected-resource/mcp`, which the 401 names.

The site and the locale of a request are the ones the REST APIs resolve: `X-Cms-Site` or `?site=`, `X-Cms-Locale` or `?locale=`, the host, or the binding of a key. Where the plugin is disabled for a site, `/mcp` answers 404 (`FCMS1550`) to a signed-in caller.

## Settings

The options are in `FluentCms:Mcp`:

| Key | Default | Meaning |
| --- | --- | --- |
| `Name` | `fluentcms` | What the server calls itself to a client: 1 to 64 letters, digits, hyphens, underscores and dots. |
| `Title` | `FluentCMS` | Its name for people, which the resource metadata carries too. |
| `Documentation` | `true` | Whether the documentation of this version is served as resources ([Documentation](#documentation)). |

The permission `mcp.manage` is for managing the MCP clients, instructions and prompts of a site.

## Clients that register themselves

An MCP client such as an IDE registers itself with dynamic client registration (RFC 7591) and then sends the user through the authorization code flow. It finds the endpoint, `POST /connect/register`, as `registration_endpoint` in `/.well-known/openid-configuration`, which the resource metadata of `/mcp` leads it to. The authorization server of core serves the endpoint while this plugin is registered.

```http
POST /connect/register
Content-Type: application/json

{
  "client_name": "Desk agent",
  "redirect_uris": ["http://127.0.0.1:33418/callback"],
  "grant_types": ["authorization_code", "refresh_token"],
  "response_types": ["code"],
  "token_endpoint_auth_method": "none",
  "scope": "openid mcp offline_access"
}
```

The answer is a 201 with `client_id`, `client_id_issued_at` and the metadata as registered. A registered client is public and gets no secret. It uses the code flow with PKCE (`S256`) and refresh tokens, and the user is asked for consent. What it may send:

- `redirect_uris`, 1 to 10: `https`, or `http` on `localhost`, `127.0.0.1` or `[::1]`, with no wildcard, fragment or user information. The authorize endpoint compares a redirect URI exactly, the port included.
- `token_endpoint_auth_method`: `none`, which is also what a registration without it gets.
- `grant_types`: `authorization_code`, and `refresh_token` when the client refreshes.
- `response_types`: `code`.
- `scope`: any of `mcp`, `openid`, `profile`, `email` and `offline_access`, and all of them when it is left out. Never `management`.
- `client_name`: up to 128 characters, shown on the consent page and in the client list.

Anything else it asks for is refused with a 400 and the error body of RFC 7591, `invalid_redirect_uri` or `invalid_client_metadata`. Members the server has no use for, such as `client_uri`, are ignored.

### Policy

The policy is the settings area `mcp`, changed with `PUT /api/management/v1/settings/mcp/defaults` by a caller with `settings.mcp.manage` for the instance. The instance defaults are what counts, since the instance has one authorization server: what a site sets for itself in this area changes nothing of it.

| Key | Default | Meaning |
| --- | --- | --- |
| `clientRegistration` | `approval` | `approval`, `open` or `off`. |
| `defaultClientRole` | unset | The role a client gets under `open`: the id of a role, or the name of an instance-wide role. |
| `maxPendingClients` | `100` | How many clients may wait for approval at once. A registration beyond it is answered 503 with `temporarily_unavailable`. |
| `registrationsPerHour` | `10` | How many clients one client address registers in an hour, on each instance. One beyond it is answered 429 (`FCMS3110`). |
| `maxClients` | `1000` | How many MCP clients there may be at once, those an administrator registered included. A client's own registration beyond it is answered 503 with `temporarily_unavailable` in every mode; an administrator's is not refused. |
| `neverUsedClientHours` | `24` | After how many hours a client the `open` policy approved is removed when no user has consented to it. |
| `unusedClientDays` | `30` | After how many days a client the `open` policy approved is removed when it has no token or authorization left. |
| `maxConsentsPerUser` | `20` | How many clients the `open` policy approved one user may keep by consenting. A consent that would keep one more is refused, and the user frees a place by ending a consent with `DELETE /mcp/consents/{id}`. |

- **`approval`**: a registration creates a pending client. The authorize endpoint refuses it with a hosted error page that says it waits for approval, and no token is issued until an administrator approves it with a role.
- **`open`**: a registration is approved at once with `defaultClientRole`. While that is unset or names no role, the client waits for approval instead. The startup report lists `mcp-open-client-registration` outside Development. Use it only where every client that reaches the instance is trusted: `registrationsPerHour` is counted per address, so a few addresses can hold `maxClients` with clients nobody uses for as long as they go on registering. Such clients are gone `neverUsedClientHours` after they stop, and an administrator removes them at once ([Managing clients](#managing-clients)).
- **`off`**: `/connect/register` answers 404 and the discovery document does not name it.

### The role of a client

A call through a client is allowed what both the user's roles and the client's role allow. A Super Admin who signs in through a client approved with a reading role reads and nothing more, and a client approved with Super Admin gives an author nothing an author does not have. Core's evaluator applies it, so it holds for every tool and for every other surface that takes the token. A client whose role was deleted reaches nothing.

### Managing clients

The endpoints need `mcp.manage` for the instance, from a grant with no site limit, since clients belong to no site; those of `/mcp/consents` are the caller's own and need none.

| Endpoint | Does |
| --- | --- |
| `GET /api/management/v1/mcp/clients` | Lists the clients: `id`, `clientId`, `name`, `status` (`pending`, `approved` or `rejected`), `roleId`, `roleName`, `redirectUris`, `scopes`, `registeredAt`, `approvedBy`, `approvedAt`, `lastActivityAt`, the time of the newest token issued to the client, and `usedAt` and `usedBy`, the time and the user of the first consent to it. |
| `POST /api/management/v1/mcp/clients` | Registers a client for an agent that does not register itself, with `{ "name", "redirectUris", "role" }`, and answers 201 with the client. |
| `POST /api/management/v1/mcp/clients/{id}/approve` | Approves a pending client with `{ "role" }`: the id of a role, or the name of an instance-wide role. |
| `POST /api/management/v1/mcp/clients/{id}/reject` | Rejects a pending client, which is then refused for good. |
| `PUT /api/management/v1/mcp/clients/{id}/role` | Changes the role of an approved client with `{ "role" }`, and ends its tokens. |
| `DELETE /api/management/v1/mcp/clients/{id}` | Removes a client with its sessions and tokens. Its access tokens are refused from the next request on. |
| `POST /api/management/v1/mcp/clients/remove` | Removes the clients the `open` policy approved that registered in a span of time, with `{ "registeredFrom", "registeredBefore" }`, and answers `{ "removed", "more", "skipped" }`. |
| `GET /api/management/v1/mcp/consents` | Lists the clients that count toward the caller's `maxConsentsPerUser`: `id`, `clientId`, `name`, `redirectUris`, `registeredAt`, `consentedAt`, the time of the caller's newest consent to it, and `active`, whether that consent is valid. A caller that is no user, such as an API key, has none. |
| `DELETE /api/management/v1/mcp/consents/{id}` | Ends the caller's consent to such a client and frees its place, and answers 204. |

`{id}` is the `id` of the list, not the OAuth client id. A role is named as for an approval wherever it is given, and need not be one the caller holds, since it only narrows what the user's roles allow.

A client an administrator registers is the client a registration of its own would make: public with no secret, the code flow with PKCE and refresh tokens, the user's consent, and the scopes `mcp`, `openid`, `profile`, `email` and `offline_access`. Its redirect URIs are held to the same rules, and `name` is `MCP client` when left out. It is approved at once with the role, whatever `clientRegistration` says, and neither `maxPendingClients` nor `registrationsPerHour` counts it; `maxClients` counts it but does not refuse it.

The tokens of a client carry its role, so changing the role revokes every token of the client and every user's consent to it: its access tokens are refused from the next request on, and its refresh tokens too. A new role can widen what the client does, so the user signs in through the client again and is asked for consent again, and the new token carries the new role. A pending client is approved instead. Setting the role a client has ends nothing; on a client the `open` policy approved it records the caller as `approvedBy`, as a change does, which is how an administrator keeps such a client.

`POST /mcp/clients/remove` is for an instance that was filled under the `open` policy. It removes the clients that policy approved which registered from `registeredFrom` on and before `registeredBefore`, used or not, each as `DELETE` removes one. One of the two times is needed, since a call without either would remove every such client, and each is written with an offset, such as `2026-11-20T10:00:00Z`: a time without one is refused rather than read in the zone of the server. A call removes 100 clients at most; `more` is true when it stopped there, and the same call is sent again until it is false. `skipped` lists the ids of the clients the call left because a consent or a token arrived while it deleted them, which the database refused (event 9009), and a later call removes it as any other. A client an administrator approved, registered or gave a role is never removed by it, nor is a pending or rejected one.

The codes are `FCMS1603` for an unknown client, `FCMS1604` for a client that is not pending, `FCMS1605` for a request without a role, `FCMS1606` for an unknown role, `FCMS1607` for a role change of a client that is not approved, `FCMS1608` for a registration whose name or redirect URIs are refused, `FCMS1609` for a role change, or the end of a consent, that crossed another change of the client and `FCMS1610` for a bulk removal whose span of time is missing, is written without an offset, or is empty or reversed.

A client registered, approved, rejected, given another role and removed are the events `McpClientRegisteredEvent`, `McpClientApprovedEvent`, `McpClientRejectedEvent`, `McpClientRoleChangedEvent` and `McpClientRevokedEvent`, and the activity rows `mcp.client_registered`, `mcp.client_approved`, `mcp.client_rejected`, `mcp.client_role_changed` and `mcp.client_revoked`. The row of a client an administrator registered has the administrator as its actor and the status `approved`. A client that is not approved within 7 days, a rejected one included, is removed by the hourly job `mcp.client-cleanup`, and so is a client the `open` policy approved that no user consented to `neverUsedClientHours` after it registered, or that has no token or authorization `unusedClientDays` after it registered; one an administrator approved, registered or gave a role stays.

A consent keeps a client the `open` policy approved from that cleanup, so a user keeps `maxConsentsPerUser` such clients at most. A consent that would keep one more is refused: the hosted error page tells the user to end a consent they no longer use or to ask an administrator, the log has event 9008, and the client, which nobody consented to, goes after `neverUsedClientHours`. Consents given at the same moment are counted one at a time, so together they never pass the cap. A client counts for a user who consented to it while the user holds the consent, also one ended by its session or by a change of password until the prune of the authorization server removes it 14 days later, and for the user whose consent first used it (`usedBy`) for as long as it is there, so ending sessions makes no room for other clients. Allowing a client again that already counts is always possible. A client an administrator approved, registered or gave a role does not count.

A place is free again once its client is removed, by an administrator or by the cleanup, or once the user ends the consent with `DELETE /mcp/consents/{id}`. That deletes the user's authorizations of the client with every token issued under them, so the client's access tokens of the user are refused from the next request on, and the client no longer names the user as `usedBy`; other users' consents to it stay. The consent is revoked with its tokens, and that is committed, before it is deleted, so a client that refreshes while its consent ends gets no token that works. A client that then holds no consent or token of anyone is taken for one never used, so the cleanup removes it `neverUsedClientHours` after it registered: a user who ends a consent cannot keep the client alive without it counting. The end of a consent that was valid is the activity row `user.sessions_ended` with the reason `revoked`. `FCMS1603` answers a client that does not count for the caller, and `FCMS1609` an end that crossed another change, such as a token issued under the consent while it was deleted, or a database that chose the end as the victim of a deadlock: the place is not freed, what was revoked stays revoked, and the same call again frees the place. Any other failure of the end, such as one of the authorization server's store or of the event's write, is a 500 and no conflict, and the same call again may still free the place. Consents that take a place and their ends run one at a time; when the others keep one waiting for 45 seconds, the end answers 503 with `FCMS3106` and `Retry-After: 5`, and the consent page ends on the hosted error page with `temporarily_unavailable`, and nothing is changed.

## Content and media tools

The plugin's own tools reach content and media through the services, as the caller. A tool list holds a tool only where a grant of the caller's role gives its permission, so the list never offers more than a call would allow. A call is checked by the service again, whatever the list held, so a tool called by name without its permission is refused with the code of the REST APIs (`FCMS3103`). The list needs no `schema.read`: it shows the types and fields the caller may read, which every entry it reads shows too.

Each exposed content type the caller may read has tools of its own:

| Tool | Permission | What it does |
| --- | --- | --- |
| `{type}_list` | `content.{type}.read` | Lists entries, with `filter`, `sort`, `page` and `pageSize` or `cursor`, `withTotal`, `fields`, `populate`, `depth`, `status` and `locale`. |
| `{type}_get` | `content.{type}.read` | Reads one entry by `id`. |
| `{type}_search` | `content.{type}.read` | Lists the entries that match the text `q`. It is listed only while the `ISearchIndex` slot is filled, since core refuses a search without an index (`FCMS2211`). An answer whose search reached the most matches the index gives holds `"searchTruncated": true`, as in REST, and the tool's description says so, as that of `query` does. |
| `{type}_create_draft` | `content.{type}.create` | Creates a draft from `fields`. |
| `{type}_update_draft` | `content.{type}.update` | Changes the `fields` it is sent on the draft of `id` and keeps the others, as a merge patch does; `null` clears a field. It needs `expectedVersion`, and a draft changed since is a conflict (`FCMS3105`). |
| `{type}_discard_draft` | `content.{type}.update` | Goes back to what is published. |
| `{type}_delete` | `content.{type}.delete` | Moves the entry to the trash, after a [dry run](#dry-runs). |

A read that populates a media field shows the assets the media plugin gives the caller: a caller with the `mcp` scope or a management key gets those its `media.read` reaches, and a Delivery or Preview key, which reads content alone, gets the public assets of the site's library, as the Delivery API gives them.

A singleton has `{type}_get`, `{type}_update_draft` and `{type}_discard_draft` only, without an `id`. Its `{type}_update_draft` creates the entry when it has none and `expectedVersion` is 0, and `FCMS1613` says that it has none.

The shared tools take a `type`:

- `publish`, `unpublish` and `schedule`, listed for a caller that holds `content.{type}.publish` or `content.{type}.unpublish` for some exposed type. They are apart from the draft tools, so an agent role with `create` and `update` and without `publish` drafts an entry and cannot publish it. `schedule` takes `action`, `at` and `timeZone` as the schedule route of the Management API does. `unpublish` takes live content down, so it runs after a [dry run](#dry-runs), and so does `schedule` with `action: unpublish`, which would otherwise take an entry down a moment later with no plan. `publish` and a scheduled publish run at once.
- `query`, which lists the entries of any exposed type the caller may read, with the arguments of `{type}_list`.
- `bulk`, which publishes, unpublishes or deletes several entries at once, after a [dry run](#dry-runs). It is listed for a caller that holds `content.{type}.publish`, `content.{type}.unpublish` or `content.{type}.delete` for some exposed type, with the actions it holds ([Bulk](#bulk)).

`filter` is the filter of the REST APIs as JSON, and builds the same query: `{ "category": { "eq": "news" }, "or": [{ "title": { "startsWith": "A" } }, { "rating": { "in": [4, 5] } }] }` reads what `filter[category][eq]=news&filter[or][0][title][startsWith]=A&filter[or][1][rating][in]=4,5` reads. `contains` and `startsWith` take a text of at most 4,000 characters, and a longer one is refused with `FCMS2207`, as in REST; `contains` on a field with several values, such as a multi select, has no such limit. `sort`, `fields` and `populate` are arrays. A read answers the draft by default for a caller that may read drafts, as the Management API does, and what is published for any other, such as a Delivery key. A write runs in the locale of the connection (`X-Cms-Locale` or `?locale=`).

The input schema of a write tool is generated from the schema as the caller may read it. `fields` holds the fields the caller may write, each as its field type describes it for the OpenAPI document, so the lengths, ranges and patterns, the options of a select, the ids of a relation, and the components and blocks (under `$defs`) follow the schema. A field the caller may not read or write, a hidden one and a read-only one are left out. A required field is marked in its description and not in `required`, since a draft may leave it out. The server does not check the arguments against the schema: the service validates them.

The answers are the JSON of the Management API: an entry, without the `publishGate` that its read of one draft adds, `{ "items", "total", "page", "pageSize", "nextCursor" }` for a list, with `"searchTruncated": true` when its search `q` reached the most matches the search index gives, `{ "entry", "warnings" }` for a publish, the schedule for `schedule`, and `{ "type", "id", "deleted" }` for a delete that ran. A validation failure is an error result with its code and each error by field path.

Which types the tools reach is set in `FluentCms:Mcp`:

| Key | Default | Meaning |
| --- | --- | --- |
| `ExposedTypes` | empty | The content types the content tools reach, by name. Empty is every type the caller may read. A name the schema does not have is left out, with a warning in the log (event 9287), until a type of that name is there. It does not limit the tools of another plugin, such as [the workflow tools](#adding-tools-resources-and-prompts). |
| `MaxExposedTypes` | `10` | How many of those types get tools of their own, in the order of the schema, which is by name. A type over it is reached through `query`, its own tools are unknown even when called by name, and a warning (event 9288) names it once. |
| `UploadTimeout` | `00:00:30` | The longest `media_upload` waits for a URL, connection and body together. |

A type that is not exposed, that does not exist or that the caller may not read is answered alike: its own tools are unknown (`FCMS1600`), and a shared tool answers `FCMS1612`.

The media tools work through `IMediaService`. They are listed only in a host that has the media plugin, for a site where it is enabled, to a caller that holds the permission, a grant limited to folders included:

| Tool | Permission | What it does |
| --- | --- | --- |
| `media_list` | `media.read` | Lists assets by `folder`, `subfolders`, `type` and `tag`, with `page` and `pageSize`. |
| `media_search` | `media.read` | Lists the assets whose title, file name or tags contain `q`, with the filters of `media_list`. |
| `media_get` | `media.read` | Reads an asset by `id`. |
| `media_upload` | `media.upload` | Stores a file from `url` or from `data` in base64, under `fileName`, in `folderId` or the root. |
| `media_update` | `media.update` | Changes `title`, `alt`, `caption`, `credit`, `tags`, `focalPoint` and `isPrivate`. |

An upload from a URL never reaches the host's own network. The URL must use `https` on its own port, 443, carry no user name or password, and resolve to public addresses only: every address the name resolves to is checked on the connection itself, which is then made to one of them. The prefixes of a translator of the network's own, the local-use NAT64 prefix `64:ff9b:1::/48` and the IPv4-translated form `::ffff:0:0:0/96`, are not public, whatever address they carry. A redirect is followed up to three times and held to the same rules. No proxy, cookie or credential is used. A URL that breaks a rule is refused with `FCMS1614` before anything is sent to it, and one that does not answer with a file fails with `FCMS1615`, which does not say what the host answered, so that the server is no probe of what public hosts run. The media service checks the caller's permission before it reads the file, and the URL is fetched only then. The service reads the type from the bytes and stops at the upload limits of the site's media settings, so a file over them is refused with the media plugin's code (`FCMS1582`). The log names the host of a refused URL and never the URL (event 9289).

Every tool carries its hints. The read tools are read-only. `{type}_create_draft` and `media_upload` add and are not destructive, and `media_upload` is open world. The others change or remove what is there and are destructive, those with a dry run among them, whose descriptions say that a confirmation is needed.

The Management plugin list (`GET /api/management/v1/plugins`) names, under `contributions.tools`, the tools each plugin offers its caller in the site of the request.

## Dry runs, bulk and limits

An agent acts fast and can be wrong. The tools that remove an entry or change many run in two steps, a client may make only so many calls a minute, and a request and a list have a size they stay within. The settings are in `FluentCms:Mcp`:

| Key | Default | Meaning |
| --- | --- | --- |
| `MaxBulkItems` | `100` | The most entries one `bulk` call names or selects, from 1 to 1000. |
| `Limits:CallsPerMinute` | `120` | The tool calls a client may make in a minute. |
| `Limits:WritesPerMinute` | `30` | The calls of tools that change data a client may make in a minute, at most `CallsPerMinute`. |
| `MaxRequestBytes` | `1048576` | The largest body of a request to `/mcp`, 4096 or more. |
| `MaxResultBytes` | `262144` | The largest list a content tool answers, and the size its dry runs keep to, in bytes as sent: its JSON as structured content and again as text, 4096 or more. |
| `MaxListTextLength` | `500` | The characters of a text a list shows before it shortens it, 16 or more. |

### Dry runs

`{type}_delete`, `unpublish`, `schedule` with `action: unpublish` and `bulk` take `dryRun`, which is true unless the call says false. A dry run changes nothing and answers the plan:

```json
{
  "dryRun": true,
  "type": "writer",
  "action": "delete",
  "count": 1,
  "entries": [{ "id": "0192f2a4-7b1c-7d2e-9f10-2a3b4c5d6e7f", "title": "Ada", "status": "published", "version": 3 }],
  "references": [{ "type": "post", "id": "0192f2a5-1c0d-7e3f-8a21-3b4c5d6e7f80", "title": "By Ada", "field": "author" }],
  "confirmationToken": "v1.1794312300.…",
  "expiresAt": "2026-11-10T12:05:00Z"
}
```

- `entries` are the entries the call would touch, as the caller reads them: the draft where it may read drafts, in the `locale` of an `unpublish`, a scheduled unpublish or a `bulk` publish or unpublish, and otherwise in the locale of the connection. The schema names no title, so `title` is the text field called `title` or `name`, or else the first text field.
- A plan names every entry, since the token is of them all, so its titles keep it to `MaxResultBytes`: a title longer than `MaxListTextLength` is shortened as a list shortens a text, and where the plan is still over the limit every title is null and the plan says `"titlesOmitted": true`. A plan over the limit even then is answered whole.
- `references` are the entries whose relation would break: for a delete the entries that point to one of the plan, for an unpublish the published ones, and none for a publish. They are entries of the exposed types that the caller may read, found by the relation fields of a type itself, in the locale the entries are read in; a relation inside a component or a block is not looked for. A plan lists 50 at most and says `moreReferences` when there may be more. An entry of the plan is not a reference of it.
- The same call with `dryRun: false` and the `confirmationToken` runs it. A delete then answers `{ "type", "id", "deleted" }`, an unpublish the entry as the Management API answers it, and a scheduled unpublish its schedule.
- The plan of a scheduled unpublish is that of an unpublish, with `at`, and `timeZone` when the call has one, as the call wrote them. The token is of the arguments, so the plan of one time does not confirm another. A scheduled publish takes neither `dryRun` nor `confirmationToken` and refuses them, so that a dry run asked of it is not taken for a run.

The token is an HMAC-SHA256 over the plan: the tool, its arguments (all but `dryRun` and `confirmationToken`, in any order of their keys), the principal, the client, the site and the locale of the connection, the time the token ends, and the id, version and status of each entry. It lasts five minutes. Before a run the server reads the plan again, and refuses the call, with nothing run, when:

| Code | The token |
| --- | --- |
| `FCMS1630` | is missing. |
| `FCMS1631` | was not made for this call: it is of another tool, other arguments, another principal, client or site, or it is no token of this server. |
| `FCMS1632` | has expired. |
| `FCMS1633` | is of a plan that has changed: an entry has a new version or status, or the call reaches other entries. |

The key is 256 random bits of the instance. It travels in the token wrapped by Data Protection, so an instance that shares the key ring accepts the token of another, and nothing is stored. A run does not spend its token: the token stays good for its five minutes while the plan stands, which a run that changed the entries ends. The plan is checked just before the run and not in the same transaction, so a change in that instant is not seen; a delete moves the entry to the trash, where it can be restored, and a bulk publish names the draft version of the plan, so a draft changed since is a conflict. The service checks every run as the caller, whatever the plan showed: a dry run of a call the caller has no permission for answers a plan, and its run is refused (`FCMS3103`). Each refused confirmation is logged with event id 9296.

### Bulk

`bulk` runs one action on the entries of a type through `IContentService.BulkAsync`:

| Argument | Meaning |
| --- | --- |
| `type` | The content type. |
| `action` | `publish`, `unpublish` or `delete`. |
| `ids` or `filter` | The entries, by id or by a filter as `{type}_list` takes it, read as the plan reads its entries. One of the two, and a filter holds a condition at least. |
| `limit` | Required: the most entries the call may touch, at most `MaxBulkItems`. |
| `locale` | The locale to publish or unpublish; not for a delete. |
| `dryRun`, `confirmationToken` | As above. |

A `limit` over `MaxBulkItems`, more `ids` than the limit, and a filter that matches more entries than the limit are refused (`FCMS1635`), and nothing runs: a filter is never cut short. The filter is read for the plan and again for the run, and the run then names the entries of the plan by id, so it touches the entries the caller confirmed and no other. The answer is the one of the bulk route of the Management API, `{ "items": [{ "index", "id", "status", "version", "warnings", "problem" }], "cancelled" }`, where `status` is `succeeded`, `failed`, `duplicate` or `notRun` and `problem` holds the code the single call would have answered, except for an entry that is gone or out of reach by the time it runs, which has `FCMS2412` (404). An id that names no entry the caller reads is under `notFound`, in the plan and in the answer, and is not run.

### Call limits

The server counts the tool calls of each client: the client id of a token, or the key for an API key. A client may make `Limits:CallsPerMinute` calls a minute, and `Limits:WritesPerMinute` calls of tools that are not listed as read-only, which count as calls too; a dry run counts as a call of its tool, and a name that is no tool counts as one that changes data. A bucket holds the limit and fills again over a minute, as core's rate limits do. A call over a limit is not an HTTP 429: it is a tool error, `FCMS1634`, whose text says in how many seconds to retry, with the seconds under `_meta` as `fluentcms/retryAfter`. No tool runs for it. A write of a listed tool that its limit refuses takes nothing from the limit of calls, so a client that retries a refused write keeps its reads; a name that is no tool keeps the call it took, so made-up names run out of calls.

Whether a tool is read-only is how its provider lists it for the caller. The first call of a name the server does not know yet lists the tools, and what that list showed of every tool holds for that principal in that site for a minute; a name no provider lists is not kept.

The limits are counted per instance, as core's are, so a client spread over three instances may make three times the limit. They come on top of core's Management rate limit, which counts a principal across its clients, so a principal with several clients is still held to that. A client id that many users share, such as one registered for an IDE, is one client here. A client over a limit is logged once a minute (event id 9295).

### Sizes

- A request to `/mcp` whose body is over `MaxRequestBytes` is refused before it is read, with 413 and `FCMS3111`, the code of core's body cap. Core's cap (`FluentCms:Limits:MaxBodySize`) applies as well, so the lower of the two holds.
- `{type}_list`, `{type}_search` and `query` page by `page` and `pageSize` or by `cursor`. A page has the engine's default size and at most its largest (`FluentCms:Query:DefaultPageSize` and `MaxPageSize`, 20 and 100), which the input schema names.
- A list over `MaxResultBytes` as it is sent, its JSON as structured content and again as text, ends at an entry, never inside one, with `"truncated": true`, the number of entries it kept as `pageSize` and the `nextCursor` of the rest; the next call sends that cursor and goes on from there. An entry that is over the limit alone is answered alone.
- In a list, a text longer than `MaxListTextLength` is shortened and ends with a marker that says how long it is, such as `… [shortened: 4210 characters in all; post_get reads it whole]`. `{type}_get` answers it whole, and so does `query` for a type over `MaxExposedTypes`, which has no `{type}_get`.
- The media lists are pages of at most 100 assets and are not cut.

## Adding tools, resources and prompts

A plugin implements `IMcpToolProvider`, `IMcpResourceProvider` or `IMcpPromptProvider` and adds it in `ConfigureServices`:

```csharp
plugin.AddMcpTools<NoteTools>();
plugin.AddMcpResources<NoteResources>();
plugin.AddMcpPrompts<NotePrompts>();
```

A provider is a scoped service. Every call runs inside the operation of its request, with the `Mcp` origin, the client and the principal, which every version and activity row it writes records. The provider reaches content through the services, such as `IContentService`, which enforce what the caller may do. It lists only what the caller may use, asking `IPermissionChecker` where a tool needs a permission of the plugin's own. A tool of one content type sets `ContentType` on its descriptor.

- A tool has a name, a description, the JSON Schema of its arguments and hints: read-only, destructive, idempotent, open world. A tool that says nothing is listed as destructive.
- A call answers `McpToolResult.FromText`, `McpToolResult.FromJson` or `McpToolResult.Error(code, message)`, or `null` when the name is not the provider's, so that the server asks the next one.
- A resource with an expression in its URI, such as `sample://notes/{id}`, is listed as a resource template. The provider matches the URI of a read itself.
- A prompt has arguments, which arrive as text.

A failure is an error result that names its code first, such as `FCMS3103: ...`, and carries it under `_meta` as `fluentcms/code`. An exception a provider lets through is answered with the code the REST APIs give it, with each validation error on a line of its own. For a resource or a prompt it is a protocol error with the code in its message. A name no provider answers for is a protocol error too: `FCMS1600` for a tool, `FCMS1601` for a resource and `FCMS1602` for a prompt.

`ExposedTypes` limits the content tools of this plugin, not the tools of another, such as `workflow_state` and `workflow_transition` of the [workflows plugin](https://github.com/fluentcms/FluentCMS/blob/main/src/plugins/FluentCMS.Plugins.Workflows/README.md#agents).

The providers of a plugin that is disabled for the site of a request are not asked. When two providers list one name, the one of the earlier plugin is served.

## Documentation

The server serves the documentation of its own version as resources, so that an agent reads the guides that match the instance it works on, offline too. They are the pages of the [documentation site](https://fluentcms.github.io/FluentCMS/)'s tables of contents, carried in the plugin's assembly:

| URI | Holds |
| --- | --- |
| `fluentcms://docs/llms.txt` | The index, as the site's `llms.txt`: a section for each audience, with a line and a link for each page. |
| `fluentcms://docs/{path}` | One page as Markdown, at its path in the site, such as `fluentcms://docs/docker.md` or `fluentcms://docs/templates/README.md`. Its links to other pages are relative, so they resolve against its URI, and a link to anything else, such as a REST page, is to the documentation site of the version. |

Each is listed with its title and its first sentence as its description, as `text/markdown`, in the order of the tables of contents. They are the same for every caller the server answers, so they need no permission beyond what any request to `/mcp` needs. `FluentCms:Mcp:Documentation` set to `false` leaves them out of the list and answers a read of one as an unknown resource. The package carries about 260 KB of them, compressed. A build of the plugin from source carries them only when `dotnet run eng/docs-llms.cs -- mcp artifacts/docs/mcp` ran before it; without them the server lists none and logs so once, with event id 9290, when the host starts. The image of the reference host carries them as the package does.

## Schema, guidelines and instructions

The server offers these resources itself:

| URI | Holds |
| --- | --- |
| `fluentcms://schema` | The content types, components and blocks, as the Management API serves them at `/schema`. |
| `fluentcms://schema/{type}` | One content type. |
| `fluentcms://sites/{site}/guidelines` | The guidelines of the site, named by its id: how the site wants its content written. |
| `fluentcms://types/{type}/instructions` | The instructions of the site for one content type. |

The schema is what the caller may read: a type it may not read is left out and answers as an unknown resource (`FCMS1601`), and a field it may not read is left out. A caller without `schema.read` is refused the schema (`FCMS3103`) and is not listed it. The guidelines, the instructions and the stored prompts of a site are for its agents: a caller that may manage, with the `mcp` scope or a Management key, and holds some grant in that site. A principal whose grants are all in other sites gets none of them for a site it names, and neither does a Delivery or Preview key, even one of the instance. A request reads those of its own site only, and the instructions of a type are served to an agent that reads the type. The guidelines and the instructions that are saved are listed as resources, and the two forms with `{type}` as resource templates.

The guidelines are also the `instructions` of the server's answer to `initialize`. The instructions of a type also follow the description of each tool of that type in the tool list, such as `article_list` and `article_create_draft`, and of a plugin's tool whose descriptor names the type in `ContentType`; a tool that is not listed for a caller, a tool of another type and a shared tool such as `publish` carry none. The text is data shown to an agent and is never run.

An administrator with `mcp.manage` in the site keeps them through the Management API:

| Request | Does |
| --- | --- |
| `GET /api/management/v1/mcp/instructions` | Lists the guidelines (`type` is null) and the instructions by type, each with its `version`. `orphaned` marks a type that is no longer in the schema. |
| `PUT /api/management/v1/mcp/instructions` | Saves the guidelines, from `{ "text": "..." }`, based on the version read, as `If-Match`. |
| `PUT /api/management/v1/mcp/instructions/{type}` | Saves the instructions of a content type. |
| `DELETE` of either | Removes them, based on the version read when it sends `If-Match`. |

A text has at most 4000 characters, with no control characters other than line breaks and tabs (`FCMS1620`). A type that is not in the schema cannot be written to (`FCMS1621`), and a delete of what is not there is `FCMS1622`. Instructions of a type that has left the schema are served to no agent, stay in the list and can be deleted.

## Versions and If-Match

The guidelines, the instructions of a type and a stored prompt each have a `version`, 1 on their first save, that each save moves on by one. Every answer carries it, the lists' items included, and the read and the create of a prompt and each save give it as the `ETag`, `"7"`. A save replaces the whole text or prompt, so it requires the version read back as `If-Match`, as a save of an entry or of settings does: without the header it is refused with `FCMS3130` (428), and `*` with `FCMS3131` (400). A text that is not written yet is at version 0, as a setting that is not stored is, so its first save sends `If-Match: "0"`. When the text or the prompt is at another version than the one sent, a first save of a text that another save wrote meanwhile included, the save is refused with `412` and `FCMS3105` and changes nothing; read it again and retry. A delete takes `If-Match` optionally: with it, a text or a prompt at another version is refused with `412` and `FCMS3105` and stays, and `*` deletes whatever is stored; without it, the delete removes what is stored, as before. A text deleted and written again starts at version 1 again, so a save still holding the old text's `"1"` replaces the new one. An agent reads the guidelines, the instructions and the prompts through the protocol as before, with no version.

## Stored prompts

A site stores prompts for its agents, which `prompts/list` and `prompts/get` serve beside the prompts of the plugins' providers, to the agents of the site as the guidelines are.

```json
{
  "name": "summarize",
  "title": "Summarize an entry",
  "description": "Sums an entry up for a reader.",
  "arguments": [{ "name": "entry", "description": "The id of the entry.", "required": true }, { "name": "tone" }],
  "template": "Summarize the entry {{entry}} in a {{tone}} tone."
}
```

`GET` and `POST /api/management/v1/mcp/prompts` list and create, and `GET`, `PUT` and `DELETE /api/management/v1/mcp/prompts/{id}` read, replace and remove one, with `mcp.manage` in the site. The `PUT` requires `If-Match` and the `DELETE` takes it optionally, as [Versions and If-Match](#versions-and-if-match) says.

- A name is 1 to 64 lower case letters, digits, underscores, hyphens and dots. It is unique in its site (`FCMS1625`) and is not the name of a prompt that a provider of an enabled plugin lists (`FCMS1626`).
- A template names an argument as `{{name}}`, and that is all it can say: there are no expressions. An argument it names must be declared (`FCMS1627`), and `{{` that opens no argument is refused (`FCMS1623`).
- `prompts/get` puts each value in as it is, once, as one user message. A required argument that is missing or empty is refused (`FCMS1628`), an optional one is left empty, and an argument the prompt does not declare is ignored.
- A site has at most 100 stored prompts, a prompt at most 20 arguments and a template at most 16000 characters (`FCMS1623`). A prompt that is not there is `FCMS1624`.

Each change of the instructions or of a stored prompt writes an activity row: `mcp.instruction_saved`, `mcp.instruction_deleted`, `mcp.prompt_created`, `mcp.prompt_updated` or `mcp.prompt_deleted`. No row holds a text. The change is logged too, with event id 9291 for instructions and 9292 for a prompt, and 9293 warns of a stored prompt that is left out because its arguments cannot be read.

The tables `cms_mcp_instruction` and `cms_mcp_prompt` are in the plugin's migration stream, `cms_mcp__migrations`, with a set for SQLite, PostgreSQL and SQL Server ([plugin migrations](../../../docs/plugin-migrations.md)).

## Telemetry

A tool call is a span of the `FluentCMS` activity source named `mcp {tool}`, with `fluentcms.operation`, `fluentcms.site` and, for a failure, `fluentcms.code`. Requests count in `fluentcms.requests` with the surface `mcp`. Each tool call is logged with event id 9280: the tool, the principal, the client, the site, the outcome and the duration, never an argument or a result.
