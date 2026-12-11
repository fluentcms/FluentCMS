# Getting started

With the .NET 10 SDK, install the templates and make a host with the Blog sample:

```bash
dotnet new install FluentCMS.Templates
dotnet new fluentcms -n MyCms --sample blog
cd MyCms
dotnet run
```

The host runs on SQLite and serves the admin at `/admin/`. The rest of the way:

- [The templates](../templates/README.md): `fluentcms`, `fluentcms-admin` and `fluentcms-plugin`, and their options.
- [The host template](../templates/fluentcms/README.md): PostgreSQL and SQL Server, migrations, the first administrator and an API key.
- [The first sign-in to the admin](admin.md#the-first-sign-in).
- [Run with Docker](docker.md): the reference image and its compose file, without a project of your own.
- [The `fluentcms` tool](../src/FluentCMS.Cli/README.md): schema snapshots, generated types, export and import, keys and users.

A step-by-step tutorial, from an empty folder to a page that reads published content, is still to be written.
