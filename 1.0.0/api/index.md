# .NET API

The public contract that plugins and hosts compile against, generated from the XML documentation of each package:

- `FluentCMS.Sdk`: attributes, services, hooks and events of content types, plugins and host code.
- `FluentCMS.Plugins.Abstractions`: `IPlugin`, `PluginDbContext<T>` and the migrations of a plugin.
- `FluentCMS.Admin.Abstractions`: the contract of an admin half.

From 1.0.0 these three packages follow semantic versioning ([releasing](../releasing.md)).
