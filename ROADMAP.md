# Roadmap

What the project's own planning documents say comes next. It gives no dates. The [feature specification](docs/planning/specification/README.md) sorts every feature into four tiers: Must, in the first public release; Should, planned for the minor releases after it; Could, built when time or contributions allow; and Won't, out of scope ([the tiers](docs/planning/specification/00-scope-tiers-locked-decisions.md#tiers-moscow)). The [change log](CHANGELOG.md) lists what has shipped.

## Now

- **After 1.4.0.** `1.4.0` is out, with autosave, a webhook receiver in `FluentCMS.Rendering` and a preview token that stays out of the address ([notes](docs/releases/1.4.0.md)). What is left of the follow-ups of the reviews, which no release blocks on, is on the lists for the admin ([#3986](https://github.com/fluentcms/FluentCMS/issues/3986)), tests and test fixtures ([#3992](https://github.com/fluentcms/FluentCMS/issues/3992)), identity and access ([#3997](https://github.com/fluentcms/FluentCMS/issues/3997)), workflows ([#4261](https://github.com/fluentcms/FluentCMS/issues/4261)) and rendering and media ([#4262](https://github.com/fluentcms/FluentCMS/issues/4262)); then comes what "After 1.0.0" lists below.

## Before 1.0.0

- [x] **Verify AI assist on a real Azure OpenAI deployment.** Run on 10 Dec 2026 against deployments of `gpt-5.4-mini` and `gpt-4o`; the [record](docs/ai-assist-verification.md#azure-openai-10-dec-2026) holds the results for plain and streamed responses, usage, timeout, cancellation and log privacy.
- [x] **Finish member sign-in verification with Entra ID** ([#3160](https://github.com/fluentcms/FluentCMS/issues/3160)). Run on 11 Dec 2026: a generic OIDC sign-in of a user with a mail attribute that completed, a denied Microsoft consent, and an unregistered redirect URI; the [record](docs/member-sign-in-verification.md#entra-id-11-dec-2026) holds the outcomes. Apple sign-in was removed and needs no run.
- [x] **Assign a release to each outstanding developer-experience Must** ([specification, row 11.10](docs/planning/specification/11-developer-experience-tooling.md)): the Next.js, Astro and Blazor starters. Row 11.7, the versioned documentation site, is delivered by [#3979](https://github.com/fluentcms/FluentCMS/issues/3979), row 11.8, `llms.txt`, `llms-full.txt` and the MCP docs resource, by [#3980](https://github.com/fluentcms/FluentCMS/issues/3980), and row 11.9, the agent instructions of the repository and the templates and the scaffolding guides, by [#3969](https://github.com/fluentcms/FluentCMS/issues/3969). Row 11.10, the Next.js, Astro and Blazor starters, is deferred to 1.1 by the maintainer on 11 Dec 2026 ([#3981](https://github.com/fluentcms/FluentCMS/issues/3981)): the starters build on the clients and the Delivery API as 1.0.0 freezes them, and are not part of the contract. On 13 Dec 2026 the row was narrowed to one starter, for Next.js, in a template repository of its own; no Astro starter is planned. The Blazor starter, a Could, followed on 14 Dec 2026 in a template repository of its own, `fluentcms/starter-blazor` ([#4091](https://github.com/fluentcms/FluentCMS/issues/4091)).
- [x] **Freeze the public contract at 1.0.0, not in a preview.** The public API entries of the four packages `FluentCMS.Sdk`, `FluentCMS.Plugins.Abstractions`, `FluentCMS.Client` and `FluentCMS.Admin.Abstractions` moved to shipped in the release ([#4000](https://github.com/fluentcms/FluentCMS/issues/4000)). After it is published, a follow-up sets the package-validation baselines of the three packages that have package validation, all but `FluentCMS.Client` ([releasing](docs/releasing.md#cutting-a-release), steps 2 and 7).

## After 1.0.0

- **The rendering plugin**, shipped in 1.2.0: `FluentCMS.Rendering`, Blazor components and Razor tag helpers for a frontend app on `FluentCMS.Client`, for rich text, image URLs, the SEO head, draft preview, a sitemap and robots ([ADR 0013](docs/decisions/0013-rendering-plugin.md), [locked decisions](docs/planning/specification/00-scope-tiers-locked-decisions.md#locked-decisions), and the sequencing note of the [decisions log](docs/planning/specification/12-decisions-log.md)).
- **Approval workflows**, shipped in 1.3.0: stages per content type, transitions per role and a required stage before publishing (row 6.12 of the [specification](docs/planning/specification/06-publishing-workflow-versioning.md), and the [decisions log](docs/planning/specification/12-decisions-log.md)). `FluentCMS.Plugins.Workflows` is a first-party plugin on a publish gate in core ([ADR 0014](docs/decisions/0014-approval-workflows.md)).
- **Autosave of drafts**, shipped in 1.4.0: what an editor types is kept on the server for that user, without a version, until an explicit save (rows 3.20 and 6.15) ([ADR 0015](docs/decisions/0015-autosave.md), [notes](docs/releases/1.4.0.md)).
- **Content types defined at run time**, in 1.5.0: collections, singletons, components and blocks made in the admin, with no build or deployment (row 1.27 of the [specification](docs/planning/specification/01-content-modeling.md)). `FluentCMS.Plugins.ContentTypes` is a first-party plugin on a replaceable schema model and a document storage in core ([ADR 0017](docs/decisions/0017-runtime-content-types.md), [guide](docs/runtime-content-types.md)).
- **Task types for workflows**, such as approval by a group, an external check or a timed wait, that plugins add (row 6.13), in 1.5.0 or later, with a decision record of its own first.
- **Live updates over SignalR**, such as document locks and job progress, where the first release polls (decision 16 of the [decisions log](docs/planning/specification/12-decisions-log.md)).
- **Row rules written as JSON**, beside the C# predicates of the first release (decision 32 of the [decisions log](docs/planning/specification/12-decisions-log.md)).
- **Plugin data in transfer packages** for the first-party plugins other than media, in a minor release (P11 of the [backend technical specification](docs/planning/backend-technical-spec.md)).
- **The `fluentcms` tool as standalone binaries, with an interactive login** (P3 and P12 of the [backend technical specification](docs/planning/backend-technical-spec.md)).
- **The other Should rows of the specification**, such as saved views, passkeys, SAML 2.0 and semantic search ([admin UI](docs/planning/specification/03-admin-ui.md), [identity](docs/planning/specification/04-identity-permissions.md), [AI and agents](docs/planning/specification/09-ai-agents.md)). Their order is not decided.

## Not planned

Among the Won't rows of the specification, stated so that no one proposes them:

- A hosted SaaS or managed cloud ([infrastructure](docs/planning/specification/10-infrastructure-operations.md)).
- Usage telemetry sent to the project ([infrastructure](docs/planning/specification/10-infrastructure-operations.md)).
- A document or NoSQL database; storage stays relational through EF Core, and the entries of types defined at run time are JSON documents in relational tables ([content modeling](docs/planning/specification/01-content-modeling.md)).
- Templates, themes, layouts or a page builder chosen in the admin ([content modeling](docs/planning/specification/01-content-modeling.md)).
- Plugins loaded at run time, sandboxed or sold in a marketplace ([plugins](docs/planning/specification/08-plugin-system-extensibility.md)).
- An admin on Blazor Server, or field editors in an iframe or JavaScript ([admin UI](docs/planning/specification/03-admin-ui.md)).
- Realtime co-editing ([admin UI](docs/planning/specification/03-admin-ui.md)).
- Agents that publish by default or run without a person's request, and a bundled model or AI credits ([AI and agents](docs/planning/specification/09-ai-agents.md)).
- Paid or gated SSO, audit or two-factor ([identity](docs/planning/specification/04-identity-permissions.md)).
