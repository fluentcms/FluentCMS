using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Hooks;
using FluentCMS.Plugins;
using FluentCMS.Publishing;
using FluentCMS.Plugins.Sample;
using Microsoft.Extensions.DependencyInjection;

[assembly: FluentCmsPlugin(typeof(SamplePlugin))]

namespace FluentCMS.Plugins.Sample;

// Discovered by every host of the plugin tests, with a contribution of each kind. It records its calls only when the test
// registered a PluginCalls.
[FluentCmsPlugin("sample", Version = "1.2.0", SdkRange = "[1.0.0,2.0.0)")]
public sealed class SamplePlugin : IPlugin
{
    public const string NoteExists = "FCMS9901";

    public string Greeting { get; set; } = "discovered";

    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
        plugin.Services.AddSingleton(new SampleGreeting(Greeting));
        plugin
            .AddFieldType<ExcerptFieldType>()
            .AddPermissions<SamplePermissions>()
            .AddSettings<SampleSettings>()
            .AddModel<SampleModel>()
            .AddMigrations(typeof(SamplePlugin).Assembly)
            .AddJob<SampleNoteJob, SampleNotePayload>(SampleNoteJob.Type)
            .AddJobQueue(SampleNoteJob.Queue, _ => 1)
            .AddEventHandler<SampleNoteAdded, SampleNoteSeenHandler>()
            .AddOutboxHandler<SampleNoteAdded, SampleNoteHandler>("sample.note-added")
            .AddActivity<SampleNoteAdded>("sample.note_added", added => new ActivityEntry("sample.note_added")
            {
                TargetType = "sample-note",
                TargetId = added.NoteId.ToString(),
                TargetLabel = added.Text,
            })
            .AddErrorCode(NoteExists, 409, "Note exists")
            .AddMcpTools<SampleTools>()
            .AddMcpResources<SampleResources>()
            .AddMcpPrompts<SamplePrompts>()
            .AddTransferContributor<SampleTransfer>();

        if (PluginCalls.In(plugin.Services) is { } calls)
        {
            calls.Add($"{plugin.Name}.services");
            plugin.Services.AddScoped<IBeforeCreateHook<ContentDocument>>(_ => new SampleHook(calls));
            plugin.Services.AddScoped<IPublishGate>(_ => new SampleGate(calls));
        }
    }

    public void Configure(IPluginAppBuilder app)
    {
        app.Services.GetRequiredService<SampleGreeting>().Configured = true;
        app.Services.GetService<PluginCalls>()?.Add($"{app.Name}.configure");

        app.MapGroup("/sample").MapSampleEndpoints();
        app.MapManagement("/sample").MapSampleManagementEndpoints();
        app.MapDelivery("/sample").MapSampleDeliveryEndpoints();
    }
}

public sealed class SampleGreeting(string text)
{
    private int _served;

    public string Text => text;

    public bool Configured { get; set; }

    public int Serve() => Interlocked.Increment(ref _served);
}

[HookOrder(5)]
public sealed class SampleHook(PluginCalls calls) : IBeforeCreateHook<ContentDocument>
{
    public ValueTask BeforeCreateAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
    {
        calls.Add("sample.hook");
        return ValueTask.CompletedTask;
    }
}

public sealed class SampleGate(PluginCalls calls) : IPublishGate
{
    public ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken)
    {
        calls.Add("sample.gate");
        return ValueTask.FromResult(PublishGateResult.Open);
    }
}
