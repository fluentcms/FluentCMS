# FluentCMS.Plugins.Workflows.Admin

The admin half of the [FluentCMS](https://github.com/fluentcms/FluentCMS) workflows plugin, for an admin app built on `FluentCMS.Admin`. The app references it and loads it lazily, the first time one of its contributions is used:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Plugins.Workflows.Admin" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Plugins.Workflows.Admin.wasm" />
</ItemGroup>
```

It adds, in a site where the workflows plugin is enabled:

- the panel "Review" beside the form of an entry whose type uses a workflow: its stage, what it waits for, the steps the user may take, who it is assigned to and its history;
- the page `/workflows`, the review queue: the entries that wait for a step the user may take, and the user's notifications with their choice to get them by email;
- the widget "My reviews" on the home page, the entries assigned to the user;
- the settings page of the plugin, for a user who holds `settings.workflows.manage`: the workflow of each type, in the site or as the defaults of the instance, and the workflows the code of the host defines.

Section 5.8 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) has the design.
