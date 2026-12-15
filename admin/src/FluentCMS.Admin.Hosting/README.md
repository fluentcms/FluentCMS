# FluentCMS.Admin.Hosting

Serves the [FluentCMS](https://github.com/fluentcms/FluentCMS) admin from an ASP.NET Core host at `/admin`: the app's files, its `index.html` with the base set, its `config.json` from the host's configuration, the registration of the admin client and the headers of the admin page.

```csharp
builder.Services.AddFluentCms(cms =>
{
    cms.UseSqlite(builder.Configuration.GetConnectionString("cms"));
    cms.AddAdmin();
});

var app = builder.Build();
app.UseFluentCms();
app.MapFluentCms();
app.MapFluentCmsAdmin();
```

The admin is on unless `FluentCms:Admin:Enabled` is false. Which app the host serves depends on its project file:

- **The package's first-party build.** A host that references this package and no admin app's project serves the build the package carries: `FluentCMS.Admin.App` with the first-party admin halves, the same files as `fluentcms-admin-{version}.zip` of the release. They become the host's static web assets, so its build serves them, as `dotnet run` does, and its publish copies them into `wwwroot` with their compressed copies.
- **An app project of the host's own.** A host that also references an admin app's project, such as one made with `dotnet new fluentcms-admin` to hold a team's own admin halves, serves that app, and the package's build stays out of the host. The package tells an admin app by `fluentcms-admin.plugins.json`, the manifest the app's build gathers from its halves, so the reference itself is the switch: remove it and the host serves the package's build again. A WebAssembly project that is no admin app, such as the `.Client` project of a Blazor Web App, is not taken for one.

The package's build is under a base path of its own, `_content/FluentCMS.Admin.Hosting/`, as static web assets of the host whether or not it calls `MapFluentCmsAdmin()`. A host's own files, such as a `wwwroot/index.html`, a `wwwroot/config.json`, or the `_content/` of the component library or `_framework/` of a WebAssembly project it references, do not conflict with it, and `/admin` serves none of them. A host that serves its web root itself, with `MapStaticAssets()` or `UseStaticFiles()`, serves its own files as before and the package's raw files only under `/_content/FluentCMS.Admin.Hosting/`, never at `/admin`. These are the framework's static files: all of them, the app's sample `config.json` among them, are public through `/admin` anyway, and the sample holds no setting of the instance. In Development with `ReloadStaticAssetsAtRuntime` on, as `dotnet watch` runs a host, the host's own `MapStaticAssets()` can answer a file there under `Content-Encoding: br` with a gzip body, since its reload takes the package's files, which a restore wrote later than its manifest says, for files changed while the host runs; `/admin` maps them without that reload and is not affected. Keep the host's own files out of `wwwroot/admin/`, whose paths are the admin's.

On Windows a restore leaves out a file of a package whose path passes 260 characters, and some paths of the build pass 200 under the package folder. With a NuGet cache on a long path, a host that serves the admin, with `MapFluentCmsAdmin()` and the admin on, stops at start with `FCMS1103`, which names a file left out, and a publish of the host fails with `MSB3030`, could not copy the file. Keep the cache on a short path, with `NUGET_PACKAGES` if needed.

[Host configuration](https://github.com/fluentcms/FluentCMS/blob/main/docs/host-configuration.md#admin) lists every key, [admin configuration](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-configuration.md) has `config.json`, an admin on another origin and the rate limits, and the [admin overview](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin.md) the first sign-in; section 6.1 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) has the design.

Serve nothing of other parties on the admin's origin: the admin keeps the refresh token and unsaved drafts in `sessionStorage`, which every page of the same origin in the same tab can read. A host's own pages, or files users upload, belong on another origin, or the admin on one of its own.
