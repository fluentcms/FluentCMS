# FluentCMS.Admin

The [FluentCMS](https://github.com/fluentcms/FluentCMS) admin for a Blazor WebAssembly app: the shell, sign-in, the Management API client, and the generated lists and forms. It reaches the server only over HTTP.

```csharp
var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<AdminApp>("#app");
await builder.AddFluentCmsAdmin();
await builder.Build().RunAsync();
```

A team's app names its content types in its own resources, read before the admin's for `ContentType.{name}` (such as `ContentType.article`), with `await builder.AddFluentCmsAdmin<AppResources>();` in place of the call above.

The app's project file must load all globalization data. The admin sets the interface culture at start, `en` for a browser in `en-US`, and with only the culture data of the browser's language the runtime then stops the app with a blank page:

```xml
<PropertyGroup>
  <BlazorWebAssemblyLoadAllGlobalizationData>true</BlazorWebAssemblyLoadAllGlobalizationData>
</PropertyGroup>
```

The app's `index.html` links the stylesheet of the component library, [FluentCMS.Components](https://github.com/fluentcms/FluentCMS.Components), then the admin's own, and its `<body>` carries the library's class `fl-root`:

```html
<link rel="stylesheet" href="_content/FluentCMS.Components/fluentcms-components.css" />
<link rel="stylesheet" href="_content/FluentCMS.Admin/fluentcms-admin.css" />
```

A plugin's admin half is in the app because the app references it, and it loads the first time one of its contributions is used; the app lists it as lazy, and the build stops when it does not:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Plugins.Media.Admin" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Plugins.Media.Admin.wasm" />
</ItemGroup>
```

The pages of administration (users, roles, keys, members, sites, settings, plugins, jobs and diagnostics) are in `FluentCMS.Admin.Administration`, which the app references and lists as lazy too, so that it is fetched on the first visit of one of them; the build stops when it is referenced and not lazy:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Admin.Administration" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Admin.Administration.wasm" />
</ItemGroup>
```

The entry form, with its version history, preview, schedule and field actions, is in `FluentCMS.Admin.Editor`, which the app references and lists as lazy in the same way, so that it is fetched the first time an entry is opened; without it each form shows an error state:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Admin.Editor" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Admin.Editor.wasm" />
</ItemGroup>
```

This preview holds the entry points only; section 2 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) has the design. The guides are the [admin overview](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin.md), [admin configuration](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-configuration.md), for `config.json`, and [translating the admin](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin-translating.md).
