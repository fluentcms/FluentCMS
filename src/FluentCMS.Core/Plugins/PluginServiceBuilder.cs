using System.Reflection;
using System.Text.RegularExpressions;
using FluentCMS.Activity;
using FluentCMS.Agents;
using FluentCMS.Authorization;
using FluentCMS.Core.Api.Common;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Events;
using FluentCMS.Jobs;
using FluentCMS.Plugins;
using FluentCMS.Providers;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace FluentCMS.Core.Plugins;

// What every plugin of the host contributed that core reads after the plugins have run: field type names and error codes,
// which must be unique across core and the plugins, the tables of each plugin in plugin order, and the permission providers,
// jobs and outbox handlers of each plugin, which the plugin list shows and per-site enablement gates, the settings classes of
// each plugin, which the list of settings areas shows, and the MCP providers, which the MCP plugin serves.
internal sealed class PluginContributions : IMcpProviders
{
    private static readonly Regex CodePattern = new("^[A-Z]{2,}[0-9]{4}\\z", RegexOptions.CultureInvariant);

    private readonly Dictionary<string, string> _fieldTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ErrorCodeInfo Info, string Plugin)> _errorCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _tables = new(StringComparer.Ordinal);
    private readonly List<PluginStorage> _storage = [];
    private readonly List<(Type Provider, string Plugin)> _permissions = [];
    private readonly Dictionary<string, string> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _outboxHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, string> _settings = [];
    private readonly List<McpProviderRegistration> _mcpTools = [];
    private readonly List<McpProviderRegistration> _mcpResources = [];
    private readonly List<McpProviderRegistration> _mcpPrompts = [];
    private readonly List<McpProviderRegistration> _transferContributors = [];

    public IReadOnlyList<McpProviderRegistration> Tools => _mcpTools;

    // The contributors of transfer packages, by the plugin that added each, in plugin order.
    public IReadOnlyList<McpProviderRegistration> TransferContributors => _transferContributors;

    public IReadOnlyList<McpProviderRegistration> Resources => _mcpResources;

    public IReadOnlyList<McpProviderRegistration> Prompts => _mcpPrompts;

    public IReadOnlyDictionary<string, ErrorCodeInfo> ErrorCodes => _errorCodes.ToDictionary(item => item.Key, item => item.Value.Info, StringComparer.Ordinal);

    public IReadOnlyList<PluginStorage> Storage => _storage;

    public PluginModels Models => PluginModels.Of(_storage.SelectMany(storage => storage.Contributors));

    public IReadOnlyList<string> FieldTypesOf(string plugin) => Of(_fieldTypes, plugin);

    public IReadOnlyList<Type> PermissionProvidersOf(string plugin) => [.. _permissions.Where(item => item.Plugin == plugin).Select(item => item.Provider)];

    public IReadOnlyList<string> JobsOf(string plugin) => Of(_jobs, plugin);

    // The plugin that added the job type or the outbox handler; null for core's and the host's.
    public string? JobOwner(string type) => _jobs.GetValueOrDefault(type);

    public string? OutboxHandlerOwner(string name) => _outboxHandlers.GetValueOrDefault(name);

    // The plugin that added the settings class; null for core's and the host's.
    public string? SettingsOwner(Type settings) => _settings.GetValueOrDefault(settings);

    public void AddPermissions(RegisteredPlugin plugin, Type provider) => _permissions.Add((provider, plugin.Name));

    public void AddJob(RegisteredPlugin plugin, string type) => _jobs[type] = plugin.Name;

    public void AddSettings(RegisteredPlugin plugin, Type settings) => _settings[settings] = plugin.Name;

    public void AddOutboxHandler(RegisteredPlugin plugin, string name) => _outboxHandlers[name] = plugin.Name;

    public void AddMcpTools(RegisteredPlugin plugin, Type provider) => AddMcp(_mcpTools, plugin, provider);

    public void AddMcpResources(RegisteredPlugin plugin, Type provider) => AddMcp(_mcpResources, plugin, provider);

    public void AddMcpPrompts(RegisteredPlugin plugin, Type provider) => AddMcp(_mcpPrompts, plugin, provider);

    public void AddTransferContributor(RegisteredPlugin plugin, Type contributor) => AddMcp(_transferContributors, plugin, contributor);

    public void AddFieldType(RegisteredPlugin plugin, IFieldType fieldType)
    {
        if (!FieldTypeNames.IsValid(fieldType.Name))
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.InvalidFieldTypeName,
                $"The plugin '{plugin.Name}' ({plugin.Type.FullName}) adds the field type {fieldType.GetType().FullName}, whose name '{fieldType.Name}' is not an ASCII letter followed by ASCII letters, digits, '.', '-' or '_'.");
        }

        var owner = FieldTypeRegistry.Core.Find(fieldType.Name) is not null ? "core" : _fieldTypes.GetValueOrDefault(fieldType.Name) is { } other ? $"the plugin '{other}'" : null;
        if (owner is not null)
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.DuplicateFieldType,
                $"The plugin '{plugin.Name}' ({plugin.Type.FullName}) adds the field type '{fieldType.Name}' ({fieldType.GetType().FullName}), which {owner} already has.");
        }

        // Introspection leaves a reference out for a caller who cannot read its field, and a schema without a required setting
        // would not load again.
        if (fieldType.Settings.FirstOrDefault(setting => setting is { Kind: FieldSettingKind.FieldReference, Required: true }) is { } required)
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.RequiredFieldReference,
                $"The plugin '{plugin.Name}' ({plugin.Type.FullName}) adds the field type '{fieldType.Name}', whose field reference '{required.Key}' is required; a field reference is optional, as a slug's source is.");
        }

        // The JSON of a field defined at run time has these beside its settings, so a setting of the name would be lost.
        if (fieldType.Settings.FirstOrDefault(setting => setting.Key is "id" or "retired" or SchemaJsonWriter.HeldLongText) is { } reserved)
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.ReservedSetting,
                $"The plugin '{plugin.Name}' ({plugin.Type.FullName}) adds the field type '{fieldType.Name}' with the setting '{reserved.Key}'; 'id', 'retired' and '{SchemaJsonWriter.HeldLongText}' are keys of a field defined at run time, so use another key.");
        }

        _fieldTypes[fieldType.Name] = plugin.Name;
    }

    public void AddErrorCode(RegisteredPlugin plugin, string code, int status, string title)
    {
        var problem = code is null || !CodePattern.IsMatch(code) ? "is not upper case letters followed by four digits, such as ACME0001"
            : ErrorCodeRegistry.Find(code) is not null ? "is a code of core"
            : _errorCodes.TryGetValue(code, out var taken) ? $"is a code of the plugin '{taken.Plugin}'"
            : status is < 400 or > 599 ? $"has the status {status}, and a code has one from 400 to 599"
            : string.IsNullOrWhiteSpace(title) ? "has no title"
            : null;
        if (problem is not null)
        {
            throw new FluentCmsConfigurationException(
                PluginErrorCodes.InvalidErrorCode,
                $"The plugin '{plugin.Name}' ({plugin.Type.FullName}) adds the error code '{code}', which {problem}.");
        }

        _errorCodes[code!] = (new ErrorCodeInfo(code!, status, title), plugin.Name);
    }

    public void AddModel(RegisteredPlugin plugin, IPluginModelContributor contributor)
    {
        var names = StorageOf(plugin).AddModel(contributor, name =>
            StorageNames.CoreTables.Contains(name) ? "core"
            : _tables.GetValueOrDefault(name) is { } other && other != plugin.Name ? $"the plugin '{other}'"
            : null);
        foreach (var name in names)
        {
            _tables.TryAdd(name, plugin.Name);
        }
    }

    // Schema validation reserves the system tables but cannot know the plugins'.
    public void CheckContentTables(SchemaModel schema)
    {
        foreach (var type in TableTypes.Of(schema).ContentTypes)
        {
            var table = StorageNames.Table(type);
            var locale = StorageNames.LocaleTable(type);
            if ((_tables.GetValueOrDefault(table) ?? (type.Localized ? _tables.GetValueOrDefault(locale) : null)) is { } plugin)
            {
                throw new FluentCmsConfigurationException(
                    SchemaErrorCodes.ReservedName,
                    $"The content type '{type.Name}' needs a table that the plugin '{plugin}' maps, {(_tables.ContainsKey(table) ? table : locale)}.");
            }
        }
    }

    public PluginStorage StorageOf(RegisteredPlugin plugin)
    {
        var storage = _storage.Find(item => item.Plugin == plugin);
        if (storage is null)
        {
            storage = new PluginStorage(plugin);
            _storage.Add(storage);
        }

        return storage;
    }

    // A provider added twice is served once, as the plugin that added it first.
    private static void AddMcp(List<McpProviderRegistration> providers, RegisteredPlugin plugin, Type provider)
    {
        if (!providers.Exists(item => item.Provider == provider))
        {
            providers.Add(new McpProviderRegistration(plugin.Name, provider));
        }
    }

    private static List<string> Of(Dictionary<string, string> owners, string plugin) =>
        [.. owners.Where(item => item.Value == plugin).Select(item => item.Key).Order(StringComparer.Ordinal)];
}

internal sealed class PluginServiceBuilder(FluentCmsBuilder cms, RegisteredPlugin plugin, PluginContributions contributions)
    : IPluginServiceBuilder, IPluginStorageBuilder
{
    public string Name => plugin.Name;

    public IServiceCollection Services => cms.Services;

    public IProviderSlots Providers { get; } = cms.Providers.For(plugin.Name);

    public IPluginServiceBuilder AddFieldType<TFieldType>()
        where TFieldType : class, IFieldType, new()
    {
        var fieldType = new TFieldType();
        contributions.AddFieldType(plugin, fieldType);
        cms.Services.AddSingleton<IFieldType>(fieldType);
        return this;
    }

    public IPluginServiceBuilder AddPermissions<TProvider>()
        where TProvider : class, IPermissionProvider
    {
        cms.Services.AddSingleton<IPermissionProvider, TProvider>();
        contributions.AddPermissions(plugin, typeof(TProvider));
        return this;
    }

    public IPluginServiceBuilder AddSettings<TSettings>()
        where TSettings : class, new()
    {
        cms.Settings.Add<TSettings>();
        contributions.AddSettings(plugin, typeof(TSettings));
        return this;
    }

    public IPluginServiceBuilder AddProviderSlot<TSlot, TDefault>()
        where TSlot : class
        where TDefault : class, TSlot
    {
        cms.Providers.DefaultOf(plugin.Name, ServiceDescriptor.Singleton<TSlot, TDefault>());
        return this;
    }

    public IPluginServiceBuilder AddJob<TJob, TPayload>(string type, TimeSpan? attemptTimeout)
        where TJob : class, IJob<TPayload> => AddJob<TJob, TPayload>(type, attemptTimeout, resumable: false);

    public IPluginServiceBuilder AddJob<TJob, TPayload>(string type, TimeSpan? attemptTimeout, bool resumable)
        where TJob : class, IJob<TPayload>
    {
        cms.Jobs.AddJob<TJob, TPayload>(type, attemptTimeout, resumable);
        contributions.AddJob(plugin, type);
        return this;
    }

    // Registered before core binds FluentCms:Jobs, so that the configuration, and the host's own Queues, win.
    public IPluginServiceBuilder AddJobQueue(string name, Func<IServiceProvider, int> workers)
    {
        JobFactory.CheckedQueue(name);
        ArgumentNullException.ThrowIfNull(workers);
        cms.Services.AddSingleton<IConfigureOptions<JobRunnerOptions>>(services =>
            new ConfigureOptions<JobRunnerOptions>(options => options.Queues.TryAdd(name, workers(services))));
        return this;
    }

    public IPluginServiceBuilder AddEventHandler<TEvent, THandler>()
        where TEvent : CmsEvent
        where THandler : class, IEventHandler<TEvent>
    {
        cms.Events.AddHandler<TEvent, THandler>();
        return this;
    }

    public IPluginServiceBuilder AddOutboxHandler<TEvent, THandler>(string name)
        where TEvent : CmsEvent
        where THandler : class, IOutboxEventHandler<TEvent>
    {
        cms.Events.AddOutboxHandler<TEvent, THandler>(name);
        contributions.AddOutboxHandler(plugin, name);
        return this;
    }

    public IPluginServiceBuilder AddActivity<TEvent>(string name, Func<TEvent, ActivityEntry> describe)
        where TEvent : CmsEvent
    {
        cms.Events.AddActivity(name, describe);
        return this;
    }

    public IPluginServiceBuilder AddErrorCode(string code, int status, string title)
    {
        contributions.AddErrorCode(plugin, code, status, title);
        return this;
    }

    public IPluginServiceBuilder AddMcpTools<TProvider>()
        where TProvider : class, IMcpToolProvider
    {
        cms.Services.TryAddScoped<TProvider>();
        contributions.AddMcpTools(plugin, typeof(TProvider));
        return this;
    }

    public IPluginServiceBuilder AddMcpResources<TProvider>()
        where TProvider : class, IMcpResourceProvider
    {
        cms.Services.TryAddScoped<TProvider>();
        contributions.AddMcpResources(plugin, typeof(TProvider));
        return this;
    }

    public IPluginServiceBuilder AddMcpPrompts<TProvider>()
        where TProvider : class, IMcpPromptProvider
    {
        cms.Services.TryAddScoped<TProvider>();
        contributions.AddMcpPrompts(plugin, typeof(TProvider));
        return this;
    }

    public IPluginServiceBuilder AddTransferContributor<TContributor>()
        where TContributor : class, FluentCMS.Transfer.ITransferContributor
    {
        cms.Services.TryAddScoped<TContributor>();
        contributions.AddTransferContributor(plugin, typeof(TContributor));
        return this;
    }

    public void AddModel(IPluginModelContributor contributor) => contributions.AddModel(plugin, contributor);

    public void AddMigrations(Assembly assembly) => contributions.StorageOf(plugin).AddMigrations(assembly);
}

internal sealed class PluginAppBuilder(RegisteredPlugin plugin, IServiceProvider services, RouteGroupBuilder cms)
    : IPluginAppBuilder, IPluginEndpointBuilder
{
    public string Name => plugin.Name;

    public IServiceProvider Services => services;

    public RouteGroupBuilder MapGroup(string prefix) => FluentCmsEndpointRouteBuilderExtensions.MapPluginGroup(cms, plugin, prefix);

    public RouteGroupBuilder MapManagement(string prefix) => FluentCmsEndpointRouteBuilderExtensions.MapPluginManagement(cms, plugin, prefix);

    public RouteGroupBuilder MapDelivery(string prefix) =>
        FluentCmsEndpointRouteBuilderExtensions.MapPluginDelivery(cms, plugin, prefix, services.GetRequiredService<SchemaModel>(), services.GetRequiredService<PluginDeliveryNames>());

    public RouteGroupBuilder MapProtectedResource(string prefix, ProtectedResourceOptions resource) =>
        FluentCmsEndpointRouteBuilderExtensions.MapPluginProtectedResource(cms, plugin, prefix, resource, services.GetRequiredService<ProtectedResources>());
}
