using System.Globalization;
using FluentCMS.Activity;
using FluentCMS.Content;
using FluentCMS.Core.Settings;
using FluentCMS.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Commands;

// Removes the stored rows of a settings area no class of the host registers, the rows settings reprotect names and leaves
// (#3587). A plugin that is only not loaded in this run looks the same as a removed one, so nothing goes without --yes, and
// the listing names each row by its scope, never a value.
internal sealed class SettingsRemoveAreaCommand : HostCommand
{
    public const string Yes = "--yes";

    public const string Action = "settings.area_removed";

    public override string Name => "settings remove-area";

    public override string Description => $"Lists the stored rows of a settings area that no settings class of this host registers, such as one a removed plugin left, by scope and never a value, and removes them with {Yes}; settings reprotect then no longer names them.";

    public override IReadOnlyList<string> Arguments { get; } = ["area"];

    public override IReadOnlyList<CommandOption> Options { get; } =
    [
        new(Yes, "Removes the rows listed. Without it the command removes nothing."),
    ];

    public override async Task<int> RunAsync(CommandContext context, CancellationToken cancellationToken)
    {
        var area = context.Arguments.Positional[0];
        if (!SettingsRegistry.IsArea(area))
        {
            throw new CommandException(
                CommandErrorCodes.InvalidValue,
                $"<area> is the name of a settings area: lower case letters and digits joined by single hyphens, up to {SettingsRegistry.AreaMaxLength} characters",
                CommandExitCodes.BadUsage);
        }

        var removal = context.Services.GetRequiredService<SettingsAreaRemoval>();
        if (removal.Registered(area) is { } registered)
        {
            throw new CommandException(
                CommandErrorCodes.SettingsAreaRegistered,
                $"a settings class of this host registers the area '{registered}', so its rows are not removed; remove them only once no plugin of the instance has the area",
                CommandExitCodes.BadUsage);
        }

        var rows = await removal.ListAsync(area, cancellationToken);
        if (rows.Count == 0)
        {
            await context.Output.WriteLineAsync($"The settings area '{area}' has no stored rows; nothing to remove.");
            return CommandExitCodes.Success;
        }

        await context.Output.WriteLineAsync($"The settings area '{area}' has {rows.Count} stored rows, which no settings class of this host registers:");
        foreach (var site in rows.Order())
        {
            await context.Output.WriteLineAsync(site is { } id ? $"  site {id:D}" : "  the instance");
        }

        if (!context.Arguments.Has(Yes))
        {
            throw new CommandException(
                CommandErrorCodes.SettingsAreaRemovalNotConfirmed,
                $"nothing was removed. A plugin that is only not loaded in this run looks the same as one that was removed: check that no plugin of the instance has the area '{area}', then run 'fluentcms settings remove-area {area} {Yes}' to remove these {rows.Count} rows");
        }

        var removed = await removal.RemoveAsync(area, rows.Count, cancellationToken);
        if (removed != rows.Count)
        {
            throw new CommandException(
                CommandErrorCodes.SettingsAreaChanged,
                $"the removal matched {removed} rows of the area '{area}' where {rows.Count} were listed, so it was rolled back and nothing was removed; run the command again");
        }

        var logger = context.Services.GetRequiredService<ILogger<SettingsRemoveAreaCommand>>();
        SettingsLog.AreaRemoved(logger, area, removed);

        // One row for the instance, as the rows removed may be of several sites.
        var operation = context.Services.GetRequiredService<IOperationContextAccessor>().Current;
        var source = (operation is null ? EventSource.FromSystem(context.Services.GetRequiredService<TimeProvider>().GetUtcNow()) : EventSource.From(operation)) with { SiteId = Guid.Empty };
        await context.Services.GetRequiredService<IActivityLog>().WriteAsync(
            new ActivityEntry(Action)
            {
                TargetType = "settings",
                TargetId = area,
                TargetLabel = area,
                Details = new Dictionary<string, string?>
                {
                    ["removed"] = removed.ToString(CultureInfo.InvariantCulture),
                },
            },
            source,
            cancellationToken);

        await context.Output.WriteLineAsync($"Removed the {removed} stored rows of the settings area '{area}'.");
        return CommandExitCodes.Success;
    }
}
