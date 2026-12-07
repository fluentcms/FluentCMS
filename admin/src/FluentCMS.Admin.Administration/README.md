# FluentCMS.Admin.Administration

The administration pages of the [FluentCMS](https://github.com/fluentcms/FluentCMS) admin: users, roles, API keys, members, sites and locales, settings, plugins, jobs and diagnostics, with the component gallery and the account page. An app built on `FluentCMS.Admin` references it and lists it as lazy, so that it is fetched on the first visit of one of these pages and not with the first download; the build stops when it is referenced and not lazy:

```xml
<ItemGroup>
  <PackageReference Include="FluentCMS.Admin" />
  <PackageReference Include="FluentCMS.Admin.Administration" />
  <BlazorWebAssemblyLazyLoad Include="FluentCMS.Admin.Administration.wasm" />
</ItemGroup>
```

The shell of `FluentCMS.Admin` knows the areas before this assembly is loaded: their sidebar entries, and the permission each needs, for the instance where every call of the area is instance-only. A route the user may not open answers the no-access state, and the assembly is not fetched for it.

This preview holds each page with its heading only, the read of the roles with a role select, and the frame of a list of records. Sections 2.6, 4.15 and 4.16 of the [admin technical specification](https://github.com/fluentcms/FluentCMS/blob/main/docs/planning/admin-technical-spec.md) have the design, and the [admin overview](https://github.com/fluentcms/FluentCMS/blob/main/docs/admin.md) the guides.

## Where an area's files go

Each area is a folder of its own: `Users/`, `Roles/`, `ApiKeys/`, `Members/`, `Sites/`, `Settings/`, `Plugins/`, `Jobs/` and `Diagnostics/`. Everything of an area stays in its folder, so that two areas share no file:

- its pages, each at the area's route or below it, such as `/users/{Id:guid}`: the shell gates a page by the one area all its routes are in, and a page with a route outside every area, or with routes in two areas, is not shown. The `h1` of the area's first page is `{Area}.Page.Heading` of its resources, which the end-to-end tests know the page by; a page below it names the last item of its breadcrumbs by placing `<PageCrumb Text="..." />` with what it read;
- its typed calls over `IManagementApi`, its records and their source-generated `JsonSerializerContext`;
- its resource file, `{Area}Resources.resx`, read through `IStringLocalizer<{Area}Resources>`, with keys `{Area}.{View}.{Text}`;
- a `_Imports.razor` of its own for the namespaces only it needs.

`Gallery/` holds the component gallery at `/system/components`, and `Account/` the account page of the signed-in user at `/account`, which are in no area: any signed-in user may open them, they have no sidebar entry, and they are here only so that they are not in the first download. Their routes are `OpenRoutes` of `AdministrationAreas`, and their texts are in `GalleryResources.resx` and `AccountResources.resx`. The account page's QR code encoder stays in `FluentCMS.Admin`, whose package carries its third-party notice. The user menu of `FluentCMS.Admin` links to the account page, so an app that leaves this package out has a link to a page it does not have: an app built on `FluentCMS.Admin` references this package too.

`Common/` holds what several areas use: `RoleReads` and `RoleSelect`, and `RecordList`, the frame of a list of records. A list with filters of its own names their query parameters in `Filters` (any but `q` and `page`), draws their controls in `FilterContent`, sets one with `SetFilter` and reads them from the `RecordQuery` its `Read` is given. A list whose API answers every record at once searches and pages them in the browser with `BrowserPages`.

The page of one record draws its loading, not found, forbidden and failed states with `RecordPageState`, from a `RecordState`, and its facts with `FactRow`, each with the action that changes it. `LinkTabs` and `LinkTab` are the tabs of a page with two or three lists, each a link with its count; `AddMenu` adds to a short list from the header of its card; `ConfirmDialog` asks before an action that cannot be undone; `RoleCombobox` picks several roles and `RoleNames` names a role with its site; `ItemLabels` gives an item of a sortable list a label that is never blank. The sessions and the external logins of a user, a member or the signed-in user are `SessionsCard` and `LoginsCard`, on the records of `AccountItems`; each card takes its texts from the page's resources, under a prefix the page gives it.

The area's sidebar entry, its permission and its breadcrumb are declared once, in `AdministrationAreas` of `FluentCMS.Admin`. Its component tests go in a folder of its own under `admin/tests/FluentCMS.Admin.Tests/Administration/`, on `AdministrationTestContext`; `{Area}LocalizationTests` there is the area's own check that no text of its pages is hard-coded, to which its issue adds each route with the answers the page reads (`LoadLocalized`).
