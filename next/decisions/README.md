# Decision records

This folder holds short architecture decision records (ADRs) for choices made while implementing FluentCMS.

Write an ADR only for a choice that is not already settled in the [decisions log](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/specification/12-decisions-log.md) or in section 10.1 of the [backend technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/backend-technical-spec.md). If the plan already answers the question, follow the plan; if you think it is wrong, open an issue instead of an ADR that contradicts it.

## Records

| Record | Status |
| --- | --- |
| [0001 Use property bags for content tables](0001-storage-spike-outcome.md) | Accepted |
| [0002 Give blocks stable ids assigned by the service](0002-stable-block-ids.md) | Accepted |
| [0003 Put the plugin contracts that need EF Core or ASP.NET Core in FluentCMS.Plugins.Abstractions](0003-plugin-contribution-contracts.md) | Accepted |
| [0004 Limit a grant to media folders with a resources constraint that the plugin evaluates](0004-folder-limited-media-grants.md) | Accepted |
| [0005 Turn on READ_COMMITTED_SNAPSHOT in SQL Server databases with a system migration](0005-sql-server-read-committed-snapshot.md) | Accepted |
| [0006 One GraphQL schema per instance, with permissions enforced at execution](0006-one-graphql-schema-per-instance.md) | Accepted |
| [0007 The admin's own code flow with PKCE, without the framework's authentication package](0007-admin-sign-in-flow.md) | Accepted |
| [0008 Rotate the token keys through dated states in `cms_signing_key`, with validation-only certificates and a separate revocation](0008-token-key-rotation.md) | Accepted |
| [0009 Give plugins a key-value store with compare-and-set in `cms_plugin_store`](0009-plugin-store.md) | Accepted |
| [0010 Build the admin on FluentCMS.Components, with no wrapper layer](0010-admin-on-fluentcms-components.md) | Accepted |
| [0011 Keep SQL Server's content text as nvarchar under a binary collation](0011-sql-server-keeps-utf16-text-order.md) | Accepted |
| [0012 Count a password failure before the check, and say when to retry a busy consent lock](0012-count-password-failures-first.md) | Accepted |
| [0013 Ship the rendering plugin as a frontend package on FluentCMS.Client](0013-rendering-plugin.md) | Accepted |
| [0014 Build approval workflows as a first-party plugin on a publish gate in core](0014-approval-workflows.md) | Accepted |
| [0015 Keep an autosave per user beside the entry](0015-autosave.md) | Accepted |
| [0016 Post the preview token to the site instead of putting it in the address](0016-preview-token-out-of-the-address.md) | Accepted |
| [0017 Let a plugin define content types at run time, kept as JSON documents in shared tables](0017-runtime-content-types.md) | Accepted |
| [0018 Let a plugin stage an event in the transaction of its own write](0018-stage-an-event-in-a-plugins-transaction.md) | Accepted |

## Proposing a decision

1. Open an issue labelled `type:adr` describing the choice and the options.
2. Once a maintainer has confirmed the direction, copy [`0000-template.md`](0000-template.md) to the next free number and fill it in.
3. Open a pull request that adds the record and says `Closes #<issue-number>`.

## File names

Records are named `NNNN-short-slug.md`, numbered from `0001` in the order they are proposed, for example `0001-storage-spike-outcome.md`. A number is never reused.

## Statuses

| Status | Meaning |
| --- | --- |
| Proposed | Under discussion in its issue and pull request. |
| Accepted | Agreed and in effect. |
| Superseded | Replaced by a later record, named in the status line. |

An accepted record is not edited to change its decision. Write a new record that supersedes it, and update the old record's status to point to the new one.
