using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace FluentCMS.Host.Tests;

// The links of a password reset and an invitation carry their token in the query string, which the request log of ASP.NET
// Core writes at Information. The image's settings file keeps that category at Warning (#4061).
public sealed class RequestLogTests : IAsyncDisposable
{
    private const string Marker = "marker-token-4061-do-not-log";

    private static readonly string[] AccountLinks =
    [
        $"/account/reset-password?user=ada&token={Marker}",
        $"/account/accept-invitation?user=ada&token={Marker}",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly HostUnderTest _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task TheImageSettingsKeepTheTokenOfAnAccountLinkOutOfTheLog()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "appsettings.Production.json"), Path.Combine(_host.Root, "appsettings.Production.json"));

        var logs = await RequestAccountLinksAsync();

        logs.Lines.ShouldNotBeEmpty();
        logs.Lines.ShouldNotContain(line => line.Contains(Marker, StringComparison.Ordinal));
    }

    // Without the file the request log writes the URL with its query, which is what the file prevents.
    [Fact]
    public async Task WithoutTheImageSettingsTheRequestLogWritesTheToken()
    {
        var logs = await RequestAccountLinksAsync();

        logs.Lines.Count(line => line.Contains(Marker, StringComparison.Ordinal)).ShouldBeGreaterThanOrEqualTo(AccountLinks.Length);
    }

    private async Task<LogLines> RequestAccountLinksAsync()
    {
        var logs = new LogLines();
        await _host.StartAsync(services: services => services.AddSingleton<ILoggerProvider>(logs));
        using var client = _host.Client();
        foreach (var link in AccountLinks)
        {
            using var response = await client.GetAsync(new Uri(link, UriKind.Relative), Token);
            response.IsSuccessStatusCode.ShouldBeTrue(link);
        }

        return logs;
    }

    private sealed class LogLines : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines => [.. _lines];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _lines);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{category} {formatter(state, exception)} {exception}");
        }
    }
}
