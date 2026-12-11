using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace FluentCMS.Core.Commands;

public static class FluentCmsCommandExtensions
{
    // The command entry point, called between Build() and Run():
    //   if (await app.RunFluentCmsCommandAsync(args) is { } exitCode) return exitCode;
    // Null when the arguments do not start with "fluentcms". Otherwise the command runs, before any hosted service has
    // started, so nothing migrates, seeds, runs jobs or listens, and the result is the exit code of the process.
    public static Task<int?> RunFluentCmsCommandAsync(this IHost host, string[] args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(args);

        if (args is [CommandRunner.Prefix, ..])
        {
            AddMappedEndpoints(host);
        }

        return CommandRunner.RunAsync(host.Services, args, new ConsoleCommandInput(), Console.Out, Console.Error, CommandRegistry.Commands, cancellationToken);
    }

    // A WebApplication hands the endpoints it maps to routing only as it starts, so before that the OpenAPI document of
    // `openapi document` would have no paths. UseEndpoints after UseFluentCms's UseRouting hands them over now; routing takes
    // each source once, so a later start is unchanged. A host without UseRouting has nothing to hand over.
    private static void AddMappedEndpoints(IHost host)
    {
        if (host is not (IApplicationBuilder app and IEndpointRouteBuilder))
        {
            return;
        }

        try
        {
            app.UseEndpoints(_ => { });
        }
        catch (InvalidOperationException)
        {
        }
    }
}
