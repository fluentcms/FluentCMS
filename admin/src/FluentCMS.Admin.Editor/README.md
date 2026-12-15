# FluentCMS.Admin.Editor

The entry form of the [FluentCMS](https://github.com/fluentcms/FluentCMS) admin: the page of an entry and of a singleton, and the side panel of an entry, with the version history, the preview, the schedule, the status actions and the field actions. An app built on `FluentCMS.Admin` references it and lists it as lazy, so that it is fetched the first time an entry is opened and not with the first download; the build stops when it is referenced and not lazy:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Admin" />
  <PackageReference Include="FluentCMS.Admin.Editor" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Admin.Editor.wasm" />
</ItemGroup>
```

The routes of the entries, the content lists and the side panel are in `FluentCMS.Admin`, which loads this assembly where it draws a form and finds the form by name; an app that leaves this package out shows the error state with a retry in place of each form. The form's own texts are in `EditorResources.resx` of this package, so they come with it and not with the first download; the editors of the field types, their texts, and the texts the form shares with the rest of the admin stay in `FluentCMS.Admin`. Sections 2.6, 4.5 and 7 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) have the design, and the [admin overview](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin.md) the guides.
