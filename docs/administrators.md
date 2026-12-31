# Administrators

An administrator runs an instance: its host or image, its database, its admin and its users.

- [Run with Docker](docker.md) and [reverse proxy](reverse-proxy.md).
- [Host configuration](host-configuration.md): settings, sign-in, keys, rate limits and the OpenAPI document.
- [System migrations](system-migrations.md) and [backups](backups.md).
- The admin: [overview](admin.md), [configuration](admin-configuration.md), [hosting](admin-hosting.md), [translating](admin-translating.md) and [accessibility](admin-accessibility.md).
- [Content types in the admin](runtime-content-types.md): who may define them, what can change once there are entries, and moving them between hosts.
- [Approval workflows](workflows.md#run-it-administrators): turning a review on for a content type, who may take its steps, and its emails.
- [Multi-site](../src/plugins/FluentCMS.Plugins.MultiSite/README.md) and [media storage on S3](../src/plugins/FluentCMS.Plugins.Media.S3/README.md) or [Azure Blob](../src/plugins/FluentCMS.Plugins.Media.AzureBlob/README.md).

Still to be written: sign-in with an external identity provider, users, roles and API keys from the admin, and upgrading an instance.
