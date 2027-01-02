using FluentCMS.Authorization;
using FluentCMS.Content;
using FluentCMS.Events;
using FluentCMS.Schema;
using FluentCMS.Sites;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FluentCMS.Plugins.Mcp;

public sealed record McpInstructionRequest(string? Text);

// Type is null for the guidelines of the site. Orphaned says that the type is no longer in the schema, so the row is
// served to no agent and is listed to be removed. Version is what a save sends back as If-Match.
public sealed record McpInstructionInfo(string? Type, string Text, bool Orphaned, DateTimeOffset UpdatedAt, Guid UpdatedBy, int Version);

// The guidelines and the type instructions of the site of the current operation. Every call needs mcp.manage in that
// site. The text is data that an agent is shown, and is never run.
internal sealed class McpInstructionService(
    PluginDbContext<McpPlugin> database,
    IPermissionChecker permissions,
    IOperationContextAccessor operations,
    SchemaModel schema,
    TimeProvider time,
    ILogger<McpInstructionService> logger)
{
    // The guidelines go into the handshake and the instructions of a type into the descriptions of its tools, so both
    // are kept short enough to leave a model its context.
    public const int TextMaxLength = 4000;

    public async Task<IReadOnlyList<McpInstructionInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var rows = await database.Set<McpInstruction>().AsNoTracking().Where(instruction => instruction.SiteId == site.Value).ToListAsync(cancellationToken);
        return [.. rows.OrderBy(row => row.Type, StringComparer.Ordinal).Select(Info)];
    }

    // The whole text, for the guidelines when the type is null. A type must be in the schema to be written to. It is based on
    // the version the caller read, 0 for a text that is not written yet, as a setting that is not stored is, so that a
    // change made meanwhile, a first save included, is refused rather than written over.
    public async Task<McpInstructionInfo> SaveAsync(string? type, McpInstructionRequest request, int expectedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var site = await RequireAsync(cancellationToken);
        if (type is not null && schema.FindContentType(type) is null)
        {
            throw new PluginException(McpErrorCodes.InstructionTypeNotFound, $"The schema has no content type '{type}'.");
        }

        var text = TextOf(request.Text);
        var now = time.GetUtcNow();
        var actor = Operation().AuditPrincipal.Id;
        var row = await Rows(site, type).FirstOrDefaultAsync(cancellationToken);
        if ((row?.Version ?? 0) != expectedVersion)
        {
            throw Conflict(type, expectedVersion, row?.Version ?? 0);
        }

        var added = row is null;
        if (row is null)
        {
            row = new McpInstruction { Id = Guid.CreateVersion7(), SiteId = site.Value, Type = type };
            database.Add(row);
        }
        else
        {
            row.Version++;
        }

        row.Text = text;
        row.UpdatedAt = now;
        row.UpdatedBy = actor;

        try
        {
            // The event commits with the text, so a stop right after loses neither (ADR 0018).
            await using var transaction = await database.BeginWriteAsync(cancellationToken);
            if (added)
            {
                // A new row holds its site to its commit, so that the site's deletion waits for it and it goes with
                // DeletedSiteMcpData, or it finds the site gone and is refused with FCMS2301 (#3586).
                await database.HoldSiteAsync(site, cancellationToken);
            }

            await database.SaveChangesAsync(cancellationToken);
            await database.StageEventAsync(new McpInstructionSavedEvent(type), cancellationToken);
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (DbUpdateException exception) when ((added || exception is DbUpdateConcurrencyException) && exception.Entries.Any(entry => entry.Entity == row))
        {
            // Another write committed between the read and this save: two first saves meet at the unique index, and a
            // change finds the row at another version or gone. A first save whose rival was deleted since finds none, and
            // is refused the same way, since the text it was based on is not what was stored meanwhile.
            database.Entry(row).State = EntityState.Detached;
            var current = await Rows(site, type).AsNoTracking().Select(item => (int?)item.Version).FirstOrDefaultAsync(CancellationToken.None);
            throw Conflict(type, expectedVersion, current ?? 0);
        }

        McpLog.InstructionChanged(logger, "saved", type, site.Value);
        return Info(row);
    }

    // A row of a type that is no longer in the schema is deleted like any other. With the version the caller read, a text
    // changed meanwhile is refused as a save is; without it, whatever is stored is deleted.
    public async Task DeleteAsync(string? type, int? expectedVersion, CancellationToken cancellationToken)
    {
        var site = await RequireAsync(cancellationToken);
        var rows = Rows(site, type);
        await using var transaction = await database.BeginWriteAsync(cancellationToken);
        if (await (expectedVersion is { } expected ? rows.Where(row => row.Version == expected) : rows).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            if (expectedVersion is { } based && await rows.Select(row => (int?)row.Version).FirstOrDefaultAsync(CancellationToken.None) is { } current)
            {
                throw Conflict(type, based, current);
            }

            throw new PluginException(McpErrorCodes.InstructionNotFound, type is null ? "The site has no guidelines." : $"The site has no instructions for the type '{type}'.");
        }

        await database.StageEventAsync(new McpInstructionDeletedEvent(type), cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        McpLog.InstructionChanged(logger, "deleted", type, site.Value);
    }

    // The guidelines and instructions of a deleted site, for the system rather than a caller, so nothing is checked and no
    // event is raised. A second run finds nothing.
    public Task<int> RemoveAllAsync(Guid siteId, CancellationToken cancellationToken) =>
        database.Set<McpInstruction>().Where(instruction => instruction.SiteId == siteId).ExecuteDeleteAsync(cancellationToken);

    private static string TextOf(string? given)
    {
        var text = given?.Trim();
        var problem = string.IsNullOrEmpty(text) ? "A text is required; delete the instructions to have none."
            : text.Length > TextMaxLength ? $"The text has at most {TextMaxLength} characters."
            : text.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t')) ? "The text holds a control character other than a line break or a tab."
            : null;
        return problem is null ? text! : throw new ValidationException([new ValidationError("text", McpErrorCodes.InvalidInstruction, problem)]);
    }

    // A 412 as an entry's, with core's code of a version conflict, worded for the text.
    private static PluginException Conflict(string? type, int expected, int current) =>
        new(McpErrorCodes.VersionConflict, $"The write was based on version {expected}, but the {(type is null ? "guidelines are" : $"instructions for the type '{type}' are")} at version {current}.");

    private IQueryable<McpInstruction> Rows(SiteId site, string? type) =>
        database.Set<McpInstruction>().Where(instruction => instruction.SiteId == site.Value && instruction.Type == type);

    private OperationContext Operation() =>
        operations.Current ?? throw new InvalidOperationException("The agent instructions of a site are managed inside an operation, which names the site.");

    private async Task<SiteId> RequireAsync(CancellationToken cancellationToken)
    {
        var site = Operation().Site;
        await permissions.RequireAsync(McpPermissions.Manage, site, cancellationToken);
        return site;
    }

    private McpInstructionInfo Info(McpInstruction row) =>
        new(row.Type, row.Text, row.Type is not null && schema.FindContentType(row.Type) is null, row.UpdatedAt, row.UpdatedBy, row.Version);
}
