# 0016 Post the preview token to the site instead of putting it in the address

## Status

Proposed. It settles [#4289](https://github.com/fluentcms/FluentCMS/issues/4289), for 1.4.0.

## Date

2026-12-30

## Context

The admin shows a draft in a frame of the site. The host fills the type's preview template with a preview token, and the frame opens that address with a GET, as `https://www.example.com/fluentcms/preview?type=article&id=…&locale=en&token=…`. The start endpoint of [`FluentCMS.Rendering`](0013-rendering-plugin.md) proves the token by reading the draft with it, keeps it in a cookie and redirects to the page.

So the token is in the address of one request, and whatever records request addresses records it: the access log of a CDN, a reverse proxy or a load balancer, and the site's own request log. The [rendering guide](../rendering.md#security) says so and asks the operator to look after the logs.

- **What a leak gives.** The token reads the draft of one entry, optionally in one locale, with the rights of the editor who opened the preview. It lasts ten minutes by default and at most a day, by the host's settings. It cannot be revoked by itself, and it writes nothing.
- **Who sees it.** Logs often reach more people and services than the CMS does, and are read while the token still lasts, as by a live log viewer.
- **What must stay.** A template with `{token}` is what the settings of every site with a preview hold today, and front ends that do not use the package read the token from the query. Admins are also hosted apart from the CMS, with a `Content-Security-Policy` that the operator wrote from the [admin hosting guide](../admin-hosting.md).

## Decision

We will let a preview template leave `{token}` out. The admin then **posts the token in a form into the preview frame**, and the address holds the type, the id and the locale only. A template with `{token}` works as it does today.

### 1. How the token reaches the site

| Option | For | Against |
| --- | --- | --- |
| A. As now, in the query | Nothing to build | The token is in every log of addresses on the way |
| B. A form post into the frame | The body is in no access log; no script on the site; the cookie, the redirect and the page stay as they are; the host stays stateless | The admin's `form-action` has to allow the site; the site needs a POST endpoint; a redirect in front of it can lose the body |
| C. The fragment, `#token=…` | A browser never sends it to a server; GET stays | A page of the site has to run a script that reads it and sends it on, and every other script of that page can read it too |
| D. A one-time code in the query, which the site exchanges at the host | A logged code is useless once used | The host has to store codes and share them between instances, where preview tokens are stateless by design; a new endpoint; every front end changes |
| E. A `postMessage` to the page | No server sees it on the way | The site needs a script and an endpoint that turns the message into a cookie; version 2 of the protocol says that no message carries a token |

**We take B.** It was tried with a throwaway page in Chromium, Firefox and WebKit, across sites and into a frame with the sandbox of the preview pane. In all three:

- The post reaches the site with the token in the body and `Sec-Fetch-Dest: iframe`, the header by which the start refuses a link that was opened outside a frame.
- After a 303 the page is read with a GET. A reload of the frame repeats that GET, and not the post.
- A policy whose `form-action` does not name the site blocks the post. The frame stays empty, and the admin's page gets a `securitypolicyviolation` event.
- A 307 or 308 repeats the post, token included, at the address it names. A 301 or 302 turns it into a GET without the token.

In Chromium and Firefox the partitioned cookie of the answer came back with the page. WebKit kept no `Secure` cookie over the plain HTTP of the test, whichever way the preview starts, so Safari is checked over HTTPS as part of the build.

### 2. The template and the host's answer

- **`{token}` becomes optional.** Where it stands, the rule is today's: once, as the whole value of one query parameter. A template without it is a valid one, such as `https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}`.
- **The answer of `POST …/preview-token` gains `postUrl`.** For a template without `{token}`, `postUrl` is its address for the draft and `url` is null. For one with it, `url` is as today and `postUrl` is null. `token` and `publishedUrl` do not change.
- **An older admin is never misled.** It reads `url` only, so for a template without `{token}` it says that the type has no preview page, rather than showing the published page as the draft. A newer admin with an older host finds no `postUrl` and works as today.
- An older host refuses a template without `{token}` with `FCMS3031`, also when it comes in a transfer package.

The choice is made for each type by editing its template, so a site changes when its front end is ready, and an upgrade changes nothing by itself.

### 3. The admin

- **Opening.** With `postUrl`, the pane adds the frame empty and a script of the admin sends a form with the one field `token` into it. The form is taken out of the page at once, and the token is never drawn in the page. The checks of the address stay: only an origin of `previewOrigins`, and never the admin's own.
- **The rest is as today:** a new token when the last one ended, the reload after a save, the `postMessage` protocol, and the switch to the published page, which stays a GET.
- **The policy.** `FluentCMS.Admin.Hosting` adds the preview origins to `form-action`, beside the `frame-src` that names them already. It opens nothing to a new party, since the page may already load those origins in a frame.
- **An admin hosted apart** needs the same change in the header its operator wrote, before a template leaves `{token}` out. Until then the browser blocks the post, and the pane says that the policy of the admin does not allow it and names the origin, instead of staying empty.

### 4. `FluentCMS.Rendering`

- `MapFluentCmsPreview()` also maps **POST** at the same path. It takes `type`, `id` and `locale` from the query and `token` from an `application/x-www-form-urlencoded` body of at most 16 KB, and then goes the way of the GET: the frame check, the read of the draft, the cookie and a 303 to the draft's route.
- A post without a token is a 400. A GET without one ends the preview, as today.
- The GET with a token stays, for templates that hold it. The first one an app answers logs, without the token, that the template can leave `{token}` out.
- No antiforgery token is asked for, since the preview token is what proves the request, and none could be had across sites. The `Origin` header is not checked: the admin sends `Referrer-Policy: no-referrer`, with which a browser sends `Origin: null`.
- No public API is added.

### 5. A front end of its own

The guide states the contract for a site without the package:

- Answer a POST at the template's address, with the form field `token`, and keep the token on the server or in an `HttpOnly` cookie.
- Redirect with **303**. A 307 would post the token to the page as well.
- Give the template its final address. A redirect in front of it, such as one that adds a slash, turns the post into a GET without the token.

`starter-nextjs` redirects with 307 today, so it moves to 303 with its POST handler. `starter-blazor` gets the post with the package.

### Left out

- Taking the token out of the preview cookie. Only the site reads it, and it ends with the token.
- Revoking a preview token, or making it usable once. Both need a store, which the token was designed without.
- Refusing templates with `{token}`. The guides stop recommending them, and removing them would be for a 2.0.
- The body of the post in a log that an operator turned on for bodies, such as `HttpLogging` with `RequestBody`. The guide names it.

## Consequences

- A site that updates its front end and its templates no longer has preview tokens in its access logs. One that does not is as it was, and the guides say what it can gain.
- There are two ways to start a preview, and both are tested, until a major version drops one.
- An operator who hosts the admin apart has one more origin list to keep. The pane names the cause when it is missing.
- The specifications (section 4.12 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md), section 4.7 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md)), the guides for rendering, the host's configuration and admin hosting, and the 1.4.0 notes change with the build.

## Questions for the maintainer

1. **Is the post the way to go, and as an option of each template?** Recommended: yes. Changing every template at once would break each site whose front end has no POST endpoint yet.
2. **Does `{token}` in a template stay supported?** Recommended: yes, through 1.x, with the guides showing the post only.
3. **Is it part of 1.4.0?** Recommended: yes. It is three small pull requests, and 1.4.0 already changes the rendering package.

## Build issues

In order; each is one pull request, with its documentation.

1. **Start a preview with a post in `FluentCMS.Rendering`.** The endpoint, its limits, the log line, tests, and the contract in the rendering guide. Depends on nothing.
2. **Let a preview template leave the token out.** The rule of the template, `postUrl` in the answer and in the OpenAPI document, tests, the host's configuration guide and the backend specification. Depends on nothing.
3. **Post the token from the preview pane.** The form, `form-action` in the hosting package, the notice for a policy that blocks it, component and end-to-end tests, the admin hosting guide, the admin specification and the 1.4.0 notes. The guides then show the template without `{token}`. Depends on 1 and 2.
4. **Move the starters** (in their repositories, after 1.4.0 is published): the POST handler and the 303 in `starter-nextjs`, and the templates of both. Depends on the release.
