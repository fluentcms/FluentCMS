using System.Globalization;
using System.Text;
using FluentCMS.Authorization;
using FluentCMS.Jobs;
using FluentCMS.Providers;
using FluentCMS.Schema;
using FluentCMS.Settings;
using FluentCMS.Sites;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FluentCMS.Plugins.Workflows;

internal sealed record WorkflowMailPayload(Guid NotificationId);

// Hands the email of notifications to its job, once they are committed. The move they tell of is made by then, so a queue
// that cannot be reached costs the email and nothing else: the notification is in the admin.
internal sealed class WorkflowMailer(IJobScheduler jobs, ILogger<WorkflowMailer> logger)
{
    public async Task EnqueueAsync(IReadOnlyList<WorkflowNotice> notices, SiteId site)
    {
        foreach (var notice in notices.Where(notice => notice.Kind != NotificationKind.Waiting))
        {
            try
            {
                await jobs.EnqueueAsync<WorkflowMailJob, WorkflowMailPayload>(new WorkflowMailPayload(notice.Id), new JobOptions { Queue = WorkflowMailJob.Queue, Site = site }, CancellationToken.None);
            }
            catch (Exception exception)
            {
                WorkflowLog.MailNotQueued(logger, notice.Id, exception);
            }
        }
    }
}

// Sends the email of one notification, if it is still due: the user is active and wants email, the site sends it, the user
// may read the entry now, and an assignment still holds. The row is claimed before the message goes to the sender and given
// back when that fails, so that another run sends what was not sent, and never twice.
internal sealed class WorkflowMailJob(
    WorkflowStore store,
    WorkflowAttachments attachments,
    WorkflowPeople people,
    WorkflowReader reader,
    WorkflowLinks links,
    IUserDirectory users,
    ISettings<WorkflowsSettings> settings,
    SchemaModel schema,
    IEmailSender email,
    ILogger<WorkflowMailJob> logger) : IJob<WorkflowMailPayload>
{
    public const string Type = "workflows.mail";

    // The queue of core's own mail, which has workers of its own.
    public const string Queue = "mail";

    // How core's sender begins when the host has none.
    private const string NoEmailSender = "FCMS3008";

    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(5);

    public async Task ExecuteAsync(WorkflowMailPayload payload, JobContext context)
    {
        var cancellationToken = context.CancellationToken;
        if (await store.NotificationAsync(payload.NotificationId, cancellationToken) is not { EmailedAt: null } notification)
        {
            return;
        }

        var site = notification.SiteId is { } own ? new SiteId(own) : context.Operation.Site;
        if (!await IsOnAsync(site, cancellationToken)
            || await users.FindAsync([notification.UserId], cancellationToken) is not [{ Email.Length: > 0 } user]
            || !await store.WantsEmailAsync(user.Id, cancellationToken))
        {
            return;
        }

        var subject = new WorkflowSubject(notification.Type, notification.DocumentId, notification.Locale, notification.SiteId is null ? null : site);
        // The link names one locale of the site for a type that is not localized. An assignee may have to update the entry, so
        // one in which the user may comes before one in which the user may only read it.
        var draft = notification.Kind == NotificationKind.Assigned && subject.Locale.Length == 0
            ? await reader.AsUserAsync(user, subject, site, update: true, cancellationToken)
            : null;
        draft ??= await reader.AsUserAsync(user, subject, site, update: false, cancellationToken);
        if (draft is null
            || (notification.Kind == NotificationKind.Assigned && !await IsAssignedAsync(user.Id, subject, draft.Version, site, cancellationToken)))
        {
            return;
        }

        var move = notification.TransitionId is { } moved ? (await store.MovesAsync([moved], cancellationToken)).FirstOrDefault() : null;
        var message = Compose(user.Email, notification, draft, move is null ? null : await StageNameAsync(subject, move, site, cancellationToken));
        if (!await store.ClaimEmailAsync(notification.Id, cancellationToken))
        {
            return;
        }

        try
        {
            await email.SendAsync(message, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The sender was cut off, and may have sent it: the claim stays, since a message too few is better than two.
            throw;
        }
        catch (Exception exception)
        {
            await store.ReleaseEmailAsync(notification.Id);
            if (exception is InvalidOperationException && exception.Message.StartsWith(NoEmailSender, StringComparison.Ordinal))
            {
                WorkflowLog.NoEmailSender(logger, notification.Id);
                return;
            }

            // The text of a sender may hold the address, and the log and the job would keep it.
            throw new InvalidOperationException($"The email of the notification {notification.Id} was not sent: {exception.GetType().Name}.");
        }
    }

    private async Task<bool> IsOnAsync(SiteId site, CancellationToken cancellationToken) =>
        (await settings.GetAsync(site, cancellationToken)).Email ?? (await settings.GetDefaultAsync(cancellationToken)).Email ?? true;

    private async Task<bool> IsAssignedAsync(Guid user, WorkflowSubject subject, int version, SiteId site, CancellationToken cancellationToken)
    {
        if ((await attachments.FindAsync(subject.Type, site, cancellationToken)).Workflow is not { } workflow)
        {
            return false;
        }

        var state = await store.FindAsync(subject.Id, subject.Locale, cancellationToken);
        var position = workflow.PositionOf(state, version);
        return workflow.IsAt(state, position) && (await people.AssigneesAsync(new StagedEntry(subject, workflow, position.Stage), site, cancellationToken)).Any(assignee => assignee.Id == user);
    }

    private async Task<string> StageNameAsync(WorkflowSubject subject, WorkflowMove move, SiteId site, CancellationToken cancellationToken)
    {
        var workflow = (await attachments.FindAsync(subject.Type, site, cancellationToken)).Workflow;
        return workflow?.Name == move.Workflow && workflow.Stages.FirstOrDefault(stage => stage.IsNamed(move.ToStage)) is { } stage ? stage.DisplayName : move.ToStage;
    }

    // The entry is named by its type, label and link, and nothing else of it is quoted, nor the comment of the move.
    private EmailMessage Compose(string to, WorkflowNotification notification, ReadableDraft draft, string? stage)
    {
        var type = MailText.Line(schema.FindContentType(notification.Type)?.DisplayName ?? notification.Type);
        var entry = $"{type} \"{MailText.Line(draft.Label)}\"{(notification.Locale.Length == 0 ? "" : $" ({notification.Locale})")}";
        var name = MailText.Line(stage ?? "");
        var (subject, text) = notification.Kind switch
        {
            NotificationKind.Assigned => ($"Assigned to you: {entry}", $"{entry} was assigned to you."),
            NotificationKind.Rejected => ($"Sent back: {entry}", $"{entry}, which you submitted, was sent back to the stage \"{name}\"."),
            _ => ($"Moved: {entry}", $"{entry} moved to the stage \"{name}\"."),
        };
        var link = links.ToEntry(notification.Type, notification.DocumentId, draft.Locale);
        return new EmailMessage(to, subject, $"{text}\n\n{(link is null ? "Open it in the admin." : $"Open it in the admin:\n\n{link}")}\n\nYou can turn these emails off in your preferences on the workflows page of the admin.");
    }
}

// Text that an author wrote, for one line of a message.
internal static class MailText
{
    public const int MaxLength = 120;

    // Line breaks and the other characters that show nothing, such as those that turn the direction of a text, become a
    // space, so that a label is one line of a header and of the text, and shows as what it is.
    public static string Line(string text)
    {
        var line = new StringBuilder();
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var shown = !Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) && rune != Rune.ReplacementChar;
            if (!shown && (line.Length == 0 || line[^1] == ' '))
            {
                continue;
            }

            if (++length > MaxLength)
            {
                return $"{line.ToString().TrimEnd()}...";
            }

            line.Append(shown ? rune.ToString() : " ");
        }

        return line.ToString().TrimEnd();
    }
}

// The address of an entry in the admin: AdminUrl, or the admin of FluentCms:PublicOrigin. Null when neither is set, since a
// job has no request to take a host from.
internal sealed class WorkflowLinks(IOptions<WorkflowsOptions> options, IConfiguration configuration)
{
    public string? ToEntry(string type, Guid id, string locale) =>
        Admin() is not { } admin ? null : $"{admin}/content/{Uri.EscapeDataString(type)}/{id:D}{(locale.Length == 0 ? "" : $"?locale={Uri.EscapeDataString(locale)}")}";

    private string? Admin()
    {
        if (options.Value.AdminUrl is { Length: > 0 } own)
        {
            return own.TrimEnd('/');
        }

        return Uri.TryCreate(configuration["FluentCms:PublicOrigin"]?.Trim(), UriKind.Absolute, out var origin)
            ? $"{origin.GetLeftPart(UriPartial.Authority)}{configuration["FluentCms:ReverseProxy:PathBase"]?.TrimEnd('/')}/admin"
            : null;
    }
}
