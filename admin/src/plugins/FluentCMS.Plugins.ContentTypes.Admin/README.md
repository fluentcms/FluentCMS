# FluentCMS.Plugins.ContentTypes.Admin

The admin half of the [FluentCMS](https://github.com/fluentcms/FluentCMS) content types plugin, for an admin app built on `FluentCMS.Admin`. The app references it and loads it lazily, the first time one of its contributions is used:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Plugins.ContentTypes.Admin" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Plugins.ContentTypes.Admin.wasm" />
</ItemGroup>
```

It adds the pages under `/types`, for a user who holds `types.read` in the instance: the list of the content types, components and blocks, a new type, one type with its fields and settings, and the import of an export. A type is changed with `types.manage`, deleted for good with `types.delete` and imported with `types.import`; a type of the host's code is only shown.

Section 5.9 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) has the design.
