using System.Diagnostics;
using FluentCMS.Content;
using FluentCMS.Hooks;
using FluentCMS.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.IntegrationTests.Management;

// #4260: writes that wait for SQLite's write lock hold no pool thread, so the write that has the lock gets one for its hook.
// The pool belongs to the process, so the case runs in a process of its own whose pool cannot grow past a few threads.
public sealed class WriterWaitTests
{
    private const int PoolThreads = 4;
    private const int Writers = 3 * PoolThreads;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(nameof(OnAFile))]
    [InlineData(nameof(InMemory))]
    public async Task AWriteWhoseHookNeedsAPoolThreadEndsWhileMoreWritersWaitThanThePoolHasThreads(string scenario)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "exec", typeof(WriterWaitTests).Assembly.Location, "-explicit", "only", "-method", $"{typeof(WriterWaitTests).FullName}.{scenario}" })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_ThreadPool_ForceMinWorkerThreads"] = $"{PoolThreads:x}";
        start.Environment["DOTNET_ThreadPool_ForceMaxWorkerThreads"] = $"{PoolThreads:x}";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        using var process = Process.Start(start)!;
        try
        {
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);

            process.ExitCode.ShouldBe(0, output + await error);
            output.ShouldContain("Total: 1,");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact(Explicit = true)]
    public Task OnAFile() => RunAsync(new FluentCmsTestHost().UseSqlite((string?)null));

    [Fact(Explicit = true)]
    public Task InMemory() => RunAsync(new FluentCmsTestHost().UseSqlite());

    private static async Task RunAsync(FluentCmsTestHost host)
    {
        ThreadPool.GetMaxThreads(out var threads, out _);
        threads.ShouldBe(PoolThreads);

        var waiting = new Waiting();
        await using var disposing = host
            .WithContentTypes<Page, Person>()
            .WithServices(services =>
            {
                services.AddSingleton(waiting);
                services.AddScoped<IBeforePublishHook<ContentDocument>, HoldingHook>();
            });
        var editor = host.As(await host.CreateUserAsync("Editor", cancellationToken: Token));
        var page = await editor.Content<Page>().CreateAsync(new Page { Title = "Hello" }, Token);

        var publish = editor.Content<Page>().PublishAsync(page.Id, cancellationToken: Token);
        await waiting.Held.Task.WaitAsync(Token);
        var writes = Enumerable.Range(0, Writers).Select(number => Task.Run(
            () =>
            {
                waiting.Started.Release();
                return editor.Content<Page>().CreateAsync(new Page { Title = $"Page {number}" }, Token);
            },
            Token)).ToList();

        await publish;
        (await Task.WhenAll(writes)).Length.ShouldBe(Writers);
    }

    private sealed class Waiting
    {
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SemaphoreSlim Started { get; } = new(0);
    }

    // Once as many writers began as the pool has threads, it waits a second for them to reach the lock, and then needs a
    // thread itself to go on.
    private sealed class HoldingHook(Waiting waiting) : IBeforePublishHook<ContentDocument>
    {
        public async ValueTask BeforePublishAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            waiting.Held.TrySetResult();
            for (var started = 0; started < PoolThreads; started++)
            {
                await waiting.Started.WaitAsync(cancellationToken);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }
}
