# 0016 Post the preview token to the site instead of putting it in the address

## Status

Proposed. It settles [#4289](https://github.com/fluentcms/FluentCMS/issues/4289), for 1.4.0.

## Date

2026-12-29

## Context

The admin shows a draft in a frame of the site. The host fills the type's preview template with a preview token, and the frame opens that address with a GET, as `https://www.example.com/fluentcms/preview?type=article&id=…&locale=en&token=…`. The start endpoint of [`FluentCMS.Rendering`](0013-rendering-plugin.md) proves the token by reading the draft with it, keeps it in a cookie and redirects to the page.

So the token is in the address of one request, and whatever records request addresses records it: the access log of a CDN, a reverse proxy or a load balancer, and the site's own request log. The [rendering guide](../rendering.md#security) says so and asks the operator to look after the logs.

- **What a leak gives.** The token reads the draft of one entry, optionally in one locale, and the published entries it refers to, as far as the editor who opened the preview may read them. It lasts ten minutes by default and at most a day, by the host's settings. It cannot be revoked by itself, and it writes nothing.
- **Who sees it.** Logs often reach more people and services than the CMS does, and are read while the token still lasts, as by a live log viewer.
- **What must stay.** A template with `{token}` is what the settings of every site with a preview hold today, and front ends that do not use the package read the token from the query. Admins are also hosted apart from the CMS, with a `Content-Security-Policy` that the operator wrote from the [admin hosting guide](../admin-hosting.md).

## Decision

We will let a preview template say `{token:post}` where it says `{token}` today. The admin then **posts the token in a form into the preview frame**, and the address holds only the word `posted` in its place. A template with `{token}` works as it does today.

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

In Chromium and Firefox the partitioned cookie of the answer came back with the page. WebKit kept no `Secure` cookie over the plain HTTP of the test, whichever way the preview starts, so the build checks Safari over HTTPS. It also checks an admin on HTTPS that posts to a site on `http://localhost`, which is how the starters are developed.

### 2. The template and the host's answer

- **`{token:post}` stands where `{token}` may**: once, as the whole value of one query parameter, and never beside `{token}`. For the package the template becomes `https://www.example.com/fluentcms/preview?type=article&id={id}&locale={locale}&token={token:post}`.
- **The draft's address** has `token=posted` there, and the token goes into a form field of the parameter's name, here `token`. The address of the published page leaves the parameter out, as today.
- **The answer of `POST …/preview-token` gains `post`**, `{ "url", "field" }`. It is null for a template with `{token}`. For one with `{token:post}`, `url` is null instead, so a client that opens `url` has to learn to post. `token` and `publishedUrl` do not change.

| Option | For | Against |
| --- | --- | --- |
| A. Leave `{token}` out | The shortest template | A forgotten `{token}`, which is an error today, silently means a post. The draft and the published page have one address, so when something in front of the site turns the post into a GET, the pane shows the published page as if it were the draft |
| B. `{token:post}` | Says what it does; a forgotten token stays an error; a post that lost its body is a GET with `token=posted`, which the site refuses with a 400, as the package does already | One more placeholder to learn |
| C. A setting beside the templates | The template stays as it is | Two values to keep in step for each type |

**We take B.** The choice is made in the template, so a site changes when its front end is ready. A template in the instance's defaults changes every site that uses the defaults.

**Versions side by side.** Update every admin and instance of the host first, then the site, then the template.

- An older admin reads `url` only, so it says that the type has no preview page. It never shows the wrong one. A newer admin with an older host works as today.
- An older host refuses the template with `FCMS3031`, also in a transfer package. One that is rolled back, or not updated yet, reads the stored template as none, and does not save the `preview` area until the template is changed back.
- A site whose package is older has no POST endpoint, so the frame shows an error and not the published page.

### 3. The admin

- **Opening.** With `post`, the pane adds the frame empty and a script of the admin sends a form with the one field into it. The form is taken out of the page at once, and the token is never drawn in the page. The checks of the address stay: only an origin of `previewOrigins`, and never the admin's own. When the script cannot send the form, the pane says that the preview failed and offers "Reload".
- **The rest is as today:** a new token when the last one ended, the reload after a save, the `postMessage` protocol, and the switch to the published page, which stays a GET.
- **The policy.** `FluentCMS.Admin.Hosting` adds the preview origins to `form-action`, which is `'self'` today. This applies to every host that lists a preview origin, from the upgrade on. It names no new party, since `frame-src` lists those origins already, but it allows more: markup injected into the admin could send a form there. The origins are the operator's own sites and `script-src` stays as it is, so we accept it.
- **An admin hosted apart** needs the same change in the header its operator wrote, before a template says `{token:post}`. Until then the browser blocks the post, and the pane says that the policy of the admin does not allow it and names the origin, instead of staying empty.

### 4. `FluentCMS.Rendering`

- `MapFluentCmsPreview()` also maps **POST** at the same path. It takes `type`, `id` and `locale` from the query and `token` from an `application/x-www-form-urlencoded` body of at most 16 KB, and then goes the way of the GET: the frame check, the read of the draft, the cookie and a 303 to the draft's route.
- A post without a token is a 400. A GET without the parameter ends the preview, as today. A GET with `token=posted` is a 400 that says that something in front of the site dropped the post.
- The GET with a token stays, for templates that hold it. The first one an app answers logs, without the token, that the template can say `{token:post}`.
- No antiforgery token is asked for, since the preview token is what proves the request, and none could be had across sites. The `Origin` header is not checked: the admin sends `Referrer-Policy: no-referrer`, with which a browser sends `Origin: null`.
- Another site can post a token it holds, as it can open one today. The frame check, the partitioned cookie and `frame-ancestors` hold for the post as they do for the GET.
- No public API is added.

### 5. A front end of its own

The guide states the contract for a site without the package:

- Use an address of its own for the start, not the page's address: many frameworks do not take a POST at a page.
- Answer a POST with the token in the form field. Refuse a request whose `Sec-Fetch-Dest` is not `iframe` or `frame`, and read the draft with the token before setting a cookie.
- Set the cookie `HttpOnly`, `Secure`, `SameSite=None` and `Partitioned`, and redirect with **303**. A 307 would post the token to the page as well.
- Answer a GET without the parameter by ending the preview and going to the published page.
- Exempt the address from the framework's check of cross-site posts, and let a CDN in front pass POST to it. A redirect in front of it, such as one that adds a slash, drops the token.

A front end that reads drafts with a preview key and ignores the token keeps `{token}`.

`starter-nextjs` redirects with 307 today and has no frame check, so it gets both with its POST handler. `starter-blazor` gets the post with the package.

### Left out

- Taking the token out of the preview cookie. Only the site reads it, and it ends with the token.
- Revoking a preview token, or making it usable once. Both need a store, which the token was designed without.
- Refusing templates with `{token}`. The guides stop recommending them, and removing them would be for a 2.0.
- The body of the post in a log that an operator turned on for bodies, such as `HttpLogging` with `RequestBody`. The guide names it.

## Consequences

- A site that updates its front end and its templates no longer has preview tokens in its access logs. One that does not is as it was, and the guides say what it can gain.
- There are two ways to start a preview, and both are tested, until a major version drops one.
- A redirect in front of the site that keeps the query does no harm to `{token}`, but stops `{token:post}`. The frame then says why.
- An operator who hosts the admin apart has one more origin list to keep. The pane names the cause when it is missing.
- The specifications (section 4.12 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md), section 4.7 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md)), the guides for rendering, the host's configuration, the admin's configuration and admin hosting, the README of `FluentCMS.Rendering` and the 1.4.0 notes change with the build.

## Questions for the maintainer

1. **Is the post the way to go, chosen in each template with `{token:post}`?** Recommended: yes. Changing every template at once would break each site whose front end has no POST endpoint yet.
2. **Does `{token}` in a template stay supported?** Recommended: yes, through 1.x, with the guides showing the post only.
3. **Is it part of 1.4.0?** Recommended: yes. It is three small pull requests, and 1.4.0 already changes the rendering package.

## Build issues

In order; each is one pull request, with its documentation.

1. **Start a preview with a post in `FluentCMS.Rendering`.** The endpoint, its limits, the log line, tests, and the contract in the rendering guide. Depends on nothing.
2. **Let a preview template say `{token:post}`.** The rule of the template, `post` in the answer and in the OpenAPI document, tests, the host's configuration guide and the backend specification. Depends on nothing.
3. **Post the token from the preview pane.** The form, `form-action` in the hosting package, the notice for a policy that blocks it, component and end-to-end tests, the admin hosting guide, the admin specification and the 1.4.0 notes. The guides then show the template with `{token:post}`. Depends on 1 and 2.
4. **Move the starters** (in their repositories, after 1.4.0 is published): the POST handler and the 303 in `starter-nextjs`, and the templates of both. Depends on the release.
