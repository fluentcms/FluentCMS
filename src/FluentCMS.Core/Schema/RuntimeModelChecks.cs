using System.Collections.Immutable;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Schema;

namespace FluentCMS.Core.Schema;

// The first segments of the Delivery routes of plugins, which no content type may be named after. A plugin's routes are mapped
// once, so a type that comes later is held to them.
internal sealed class PluginDeliveryNames
{
    private ImmutableDictionary<string, string> _names = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    public void Add(string name, string plugin) => ImmutableInterlocked.TryAdd(ref _names, name, plugin);

    public string? PluginOf(string name) => Volatile.Read(ref _names).GetValueOrDefault(name);
}

// Builds what is kept with a model before the model is put in force, so that one which the permission catalogue or the row
// rules refuse is refused as a whole, and no request finds a model without them.
internal sealed class RuntimeModelChecks(
    PerSchema<PermissionCatalogue> permissions,
    PerSchema<RowRuleRegistry> rowRules,
    PerSchema<EntryCanonicalizer> canonicalizers,
    PerSchema<EntryComposer> composers,
    PerSchema<ContentEntryMapper> mappers,
    PerSchema<ResponseRichText> richTexts,
    PluginDeliveryNames pluginNames)
{
    public void ThrowIfRefused(SchemaModel model)
    {
        foreach (var type in model.ContentTypes.Where(type => type.Origin == SchemaOrigin.Runtime))
        {
            if (pluginNames.PluginOf(type.Name) is { } plugin)
            {
                throw new FluentCmsConfigurationException(
                    SchemaErrorCodes.NameOfPluginRoute,
                    $"the content type '{type.Name}' has the name of a Delivery route of the plugin '{plugin}', which would take its requests; use another name");
            }
        }

        permissions.Of(model);
        rowRules.Of(model);
        canonicalizers.Of(model);
        composers.Of(model);
        mappers.Of(model);
        richTexts.Of(model);
    }
}
