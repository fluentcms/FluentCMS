# AGENTS.md

Instructions for a coding agent working in this project, the FluentCMS admin as a Blazor WebAssembly app of its own, made with `dotnet new fluentcms-admin`. [README.md](README.md) has the same ground in more detail.

The app is a client of the Management API of a FluentCMS host. It holds no server code: what it shows and what a user may do come from the host.

## Layout

| Path | Holds |
| --- | --- |
| `FluentCms-AdminApp.csproj` | the package of the admin, the administration pages, the editor and the seven first-party admin halves, each half with its `BlazorWebAssemblyLazyLoad` line, and the trimmed publish |
| `Program.cs` | `AddFluentCmsAdmin`, which reads `config.json` and the halves, and the root component `AdminApp` |
| `wwwroot/index.html` | the page, with its `<base href>` |
| `wwwroot/config.json` | where the API is and which client signs in: a host of `dotnet new fluentcms` at `https://localhost:5443` |
| `Properties/launchSettings.json` | `dotnet run` and `dotnet watch` at `https://localhost:5201` |

## Run

```bash
dotnet watch
```

The app runs at `https://localhost:5201` and calls the host named in `wwwroot/config.json`. That host must allow this origin under CORS and list this app's addresses for the client `fluentcms-admin`; the two settings for its `appsettings.Development.json` are in [README.md](README.md#run-it-against-a-local-host). Sign in with a user of the host, such as one that `dotnet fluentcms user create` made there.

## Add an admin half

A half is the admin part of a plugin, such as the `.Admin` project of `dotnet new fluentcms-plugin`. Reference its project or package, and list its assembly as lazy in the same item group:

```xml
<ItemGroup>
  <ProjectReference Include="../Acme.Reviews/src/Acme.Reviews.Admin/Acme.Reviews.Admin.csproj" />
  <BlazorWebAssemblyLazyLoad Include="Acme.Reviews.Admin.wasm" />
</ItemGroup>
```

Then `dotnet build`. The build gathers the `fluentcms-admin.json` of every half into `fluentcms-admin.plugins.json`, and stops when a half has no lazy line, naming the line to add. The app needs no code for a half. A half shows only in a site where its server plugin is enabled, so the host must run the plugin too. To leave out a first-party half, remove both of its lines.

## Build and publish

```bash
dotnet build
dotnet publish -c Release
```

The publish is trimmed, and a trim warning of this app or of a half it references as a project fails it. The published app is the `wwwroot` folder of the publish output.

## Host it

- From a host of `dotnet new fluentcms`: reference this project from the host (`dotnet add ../MyCms/MyCms.csproj reference FluentCms-AdminApp.csproj`). The host then serves this app at `/admin` in place of its prebuilt build, and writes `index.html` and `config.json` itself, so neither file here is edited for it.
- As static files: edit `config.json` and the `<base href>` of `index.html` in the published output for where it is served, as the [hosting guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-hosting.md) says.

## Tests

The template makes no test project. A half is tested in its own solution, as `dotnet new fluentcms-plugin` sets up with bUnit; the build of this app checks that each half is lazy and that its manifest can be gathered.

## Do not edit by hand

- `fluentcms-admin.plugins.json` and the rest of `obj/` and `bin/`: the build writes them.
- The versions of the FluentCMS packages: they move together, to one version, and a half of your own is built against the same version.
- `LICENSE` and `THIRD-PARTY-NOTICES.md` of the published app, copied from the `FluentCMS.Admin` package: keep them with every copy.

## More

- [Writing an admin half](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-plugins.md) and the [plugin guide](https://github.com/fluentcms/FluentCMS/blob/main/docs/agents/plugin.md)
- [Admin configuration](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-configuration.md): every member of `config.json`
- [Admin overview](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin.md) and [hosting the admin](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-hosting.md)
