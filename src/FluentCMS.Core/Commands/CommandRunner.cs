using FluentCMS.Content;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Events;
using FluentCMS.Core.Sites;
using FluentCMS.Core.Storage;
using FluentCMS.Sites;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Commands;

internal static class CommandRunner
{
    public const string Prefix = "fluentcms";

    // Null when the arguments name no command; otherwise the exit code: 0, 1 for a failure, 2 for bad usage.
    public static Task<int?> RunAsync(IServiceProvider services, IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RunAsync(services, args, output, error, CommandRegistry.Commands, cancellationToken);

    // With the commands given, which a test names.
    internal static Task<int?> RunAsync(IServiceProvider services, IReadOnlyList<string> args, TextWriter output, TextWriter error, IReadOnlyList<HostCommand> commands, CancellationToken cancellationToken) =>
        RunAsync(services, args, CommandInput.None, output, error, commands, cancellationToken);

    internal static async Task<int?> RunAsync(IServiceProvider services, IReadOnlyList<string> args, CommandInput input, TextWriter output, TextWriter error, IReadOnlyList<HostCommand> commands, CancellationToken cancellationToken)
    {
        if (args is not [Prefix, ..])
        {
            return null;
        }

        var rest = args.Skip(1).ToList();

        var parsed = CommandParser.Parse(commands, rest);
        if (parsed.Help)
        {
            await output.WriteLineAsync(parsed.Command?.Usage ?? CommandRegistry.UsageOf(commands));
            return CommandExitCodes.Success;
        }

        if (parsed is not { Command: { } command, Arguments: { } arguments })
        {
            await error.WriteLineAsync($"{CommandErrorCodes.BadUsage}: {parsed.Error}.");
            await error.WriteLineAsync();
            await error.WriteLineAsync(parsed.Command?.Usage ?? CommandRegistry.UsageOf(commands));
            return CommandExitCodes.BadUsage;
        }

        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CommandRunner).FullName!);
        CommandLog.Running(logger, command.Name);

        int exitCode;
        if (command.ReadsContent && await LoadTypesAsync(services, command, logger, error, cancellationToken) is { } failed)
        {
            return failed;
        }

        // The host of a command does not start, so nothing else follows a change of the types while the command works.
        using var follows = command.ReadsContent ? ActivatorUtilities.CreateInstance<RuntimeSchemaRefreshService>(services) : null;
        await (follows?.StartAsync(cancellationToken) ?? Task.CompletedTask);

        await using (var scope = services.CreateAsyncScope())
        {
            var accessor = scope.ServiceProvider.GetRequiredService<IOperationContextAccessor>();
            using var operation = SystemOperation.Begin(accessor, scope.ServiceProvider.GetRequiredService<TimeProvider>(), Origin.Cli, new SiteId(DefaultSite.Id));
            try
            {
                exitCode = await command.RunAsync(new CommandContext(scope.ServiceProvider, arguments, output, error, input), cancellationToken);
            }
            catch (CommandException exception)
            {
                await error.WriteLineAsync(exception.Message);
                if (exception.ExitCode == CommandExitCodes.BadUsage)
                {
                    await error.WriteLineAsync();
                    await error.WriteLineAsync(command.Usage);
                }

                exitCode = exception.ExitCode;
            }
            catch (ValidationException exception)
            {
                await WriteRefusalAsync(error, exception);
                exitCode = CommandExitCodes.Failure;
            }
            catch (FluentCmsConfigurationException exception)
            {
                await error.WriteLineAsync(exception.Message);
                exitCode = CommandExitCodes.Failure;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A cancellation too, so that the process still ends with 1 and a message rather than a crash. The log keeps
                // the stack, and both leave out what looks like a secret.
                CommandLog.Failed(logger, command.Name, exception.GetType().Name, SecretScrubber.Of(exception.ToString()));
                await error.WriteLineAsync($"{CommandErrorCodes.CommandFailed}: 'fluentcms {command.Name}' failed: {exception.GetType().Name}: {SecretScrubber.Of(exception.Message)}");
                exitCode = CommandExitCodes.Failure;
            }
        }

        await (follows?.StopAsync(CancellationToken.None) ?? Task.CompletedTask);
        CommandLog.Ended(logger, command.Name, exitCode);
        return exitCode;
    }

    private static async Task<int?> LoadTypesAsync(IServiceProvider services, HostCommand command, ILogger logger, TextWriter error, CancellationToken cancellationToken)
    {
        try
        {
            // A command runs before any start, so a new database has no table to load them from until it is migrated.
            var pending = await services.GetRequiredService<MigrationRunner>().GetPendingSystemAndPluginMigrationsAsync(cancellationToken);
            if (pending.Count > 0)
            {
                await error.WriteLineAsync($"{CommandErrorCodes.MigrationsPending}: {MigrateCommand.Count(pending.Count)} pending; run 'fluentcms migrate' to apply them, then {command.Name}");
                return CommandExitCodes.Failure;
            }

            await services.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(cancellationToken);
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            CommandLog.Failed(logger, command.Name, exception.GetType().Name, SecretScrubber.Of(exception.ToString()));
            await error.WriteLineAsync($"{CommandErrorCodes.CommandFailed}: 'fluentcms {command.Name}' could not load the content types defined at run time: {exception.GetType().Name}: {SecretScrubber.Of(exception.Message)}");
            return CommandExitCodes.Failure;
        }
    }

    // The refusal of a service, with the codes the Management API answers with.
    internal static async Task WriteRefusalAsync(TextWriter error, ValidationException exception)
    {
        foreach (var refusal in exception.Errors)
        {
            await error.WriteLineAsync(refusal.Path.Length == 0 ? $"{refusal.Code}: {refusal.Message}" : $"{refusal.Code}: {refusal.Path}: {refusal.Message}");
        }
    }
}
