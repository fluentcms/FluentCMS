using FluentCMS.Content;
using FluentCMS.Core.Commands;
using FluentCMS.Core.Content;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Data.Tests.Jobs;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace FluentCMS.Data.Tests.Content;

// A command of the tool works in a process whose host is built and never started, beside an instance that changes the types
// defined at run time (#4331).
public sealed class RuntimeTypesCommandTests : IDisposable
{
    private static readonly string[] Names = ["first", "second"];

    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2027, 3, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly TestDatabase _database = TestDatabase.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluentcms-runtime-commands-");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _database.Dispose();
        _directory.Delete(recursive: true);
    }

    // The change falls between the entries of the first type and those of the second, which come after the time that the
    // definitions of before may still be used.
    [Fact]
    public async Task ALongImportFollowsAChangeThatAnInstanceMakesMeanwhile()
    {
        var package = Path.Combine(_directory.FullName, "package.zip");
        using var instance = Host(TimeProvider.System);
        await RunAsync(instance, ["migrate"]);
        await ApplyAsync(instance, """{ "name": "code", "type": "text" }""");
        List<(string Type, Guid Id)> entries = [];
        foreach (var type in Names)
        {
            entries.Add((type, ServiceDatabase.IdOf(await ContentAsync(instance, content => content.CreateAsync(type, new ContentDocument { ["code"] = "a" }, Token)))));
        }

        await RunAsync(instance, ["export", "--output", package]);
        foreach (var (type, id) in entries)
        {
            await ContentAsync(instance, async content =>
            {
                await content.DeleteAsync(type, id, Token);
                await content.PurgeAsync(type, id, Token);
                return id;
            });
        }

        using var process = Host(_clock);
        var followed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listening = process.Services.GetRequiredService<ISchemaAccessor>().OnChange(_ => followed.TrySetResult());
        var timers = _clock.Timers;
        await RunAsync(process, ["import", package], async line =>
        {
            if (line.StartsWith("first: ", StringComparison.Ordinal))
            {
                await ApplyAsync(instance, """{ "name": "code", "type": "text" }, { "name": "more", "type": "text" }""");
                await _clock.WhenTimersAsync(timers + 1).WaitAsync(TimeSpan.FromSeconds(30), Token);
                _clock.Advance(process.Services.GetRequiredService<RuntimeSchemaTimes>().Behind);
                await followed.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            }
        });

        _clock.Timers.ShouldBe(timers);
        using var scope = instance.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<CmsDbContext>().Documents.Select(row => row.DocumentId).ToListAsync(Token);
        stored.ShouldBe(entries.Select(entry => entry.Id), ignoreOrder: true);
    }

    private IHost Host(TimeProvider time) => _database.CreateHost(
        new SchemaBuilder().Build(),
        "Production",
        settings: new() { ["FluentCms:Database:MigrateOnStartup"] = "false" },
        configure: cms => cms.Services.AddSingleton(time));

    private static Task<RuntimeSchemaResult> ApplyAsync(IHost host, string fields) => AsSystemAsync(host, async services =>
    {
        await services.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(Token);
        var runtime = services.GetRequiredService<IRuntimeSchema>();
        var definitions = $$"""{ "collections": [{{string.Join(", ", Names.Select(name => $$"""{ "name": "{{name}}", "fields": [{{fields}}] }"""))}}] }""";
        return await runtime.ApplyAsync(definitions, (await runtime.ReadAsync(Token)).Version, cancellationToken: Token);
    });

    private static Task<T> ContentAsync<T>(IHost host, Func<IContentService, Task<T>> work) => AsSystemAsync(host, services => work(services.GetRequiredService<IContentService>()));

    private static Task<T> AsSystemAsync<T>(IHost host, Func<IServiceProvider, Task<T>> work) =>
        ServiceDatabase.AsAsync(host.Services.CreateScope(), Principal.System, work, "en", new SiteId(DefaultSite.Id), Origin.Job);

    private static async Task RunAsync(IHost host, string[] args, Func<string, Task>? onError = null)
    {
        await using var output = new StringWriter();
        await using var error = new Lines(onError);
        var exitCode = await CommandRunner.RunAsync(host.Services, [CommandRunner.Prefix, .. args], output, error, Token);
        exitCode.ShouldBe(0, $"{output}{error}");
    }

    // The progress of a command, as it is written.
    private sealed class Lines(Func<string, Task>? onLine) : StringWriter
    {
        public override async Task WriteLineAsync(string? value)
        {
            await base.WriteLineAsync(value);
            await (onLine?.Invoke(value ?? "") ?? Task.CompletedTask);
        }
    }
}
