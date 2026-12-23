using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Plugins.Workflows;

// An admin user an entry is assigned to while it is at its stage. An assigned entry always has a state row.
internal sealed class WorkflowAssignment
{
    public Guid DocumentId { get; set; }

    public string Locale { get; set; } = "";

    public Guid UserId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    public Guid AssignedById { get; set; }
}

// Why a user is told of an entry. All but Waiting are sent by email too.
internal enum NotificationKind
{
    // The entry was assigned to the user.
    Assigned,

    // An entry the user is assigned to, or submitted, took a transition.
    Moved,

    // An entry the user submitted went back to an earlier stage.
    Rejected,

    // An entry assigned to nobody waits for a transition the user may take.
    Waiting,
}

internal sealed class WorkflowNotification
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    // Null for an entry of a global type, whose notification shows in every site.
    public Guid? SiteId { get; set; }

    public NotificationKind Kind { get; set; }

    public string Type { get; set; } = "";

    public Guid DocumentId { get; set; }

    public string Locale { get; set; } = "";

    // The move it tells of. Null for an assignment without one.
    public Guid? TransitionId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    // Set before the email is handed to the sender, so that a second run of the job sends none.
    public DateTimeOffset? EmailedAt { get; set; }
}

// A user without a row has the defaults.
internal sealed class WorkflowPreference
{
    public Guid UserId { get; set; }

    public bool Email { get; set; } = true;
}

internal static class WorkflowPeopleModel
{
    public const string AssigneeTable = "cms_workflows_assignee";
    public const string NotificationTable = "cms_workflows_notification";
    public const string PreferenceTable = "cms_workflows_preference";

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkflowAssignment>(assignee =>
        {
            assignee.ToTable(AssigneeTable);
            assignee.HasKey(item => new { item.DocumentId, item.Locale, item.UserId });
            assignee.Property(item => item.DocumentId).HasColumnName("document_id");
            assignee.Property(item => item.Locale).HasColumnName("locale").HasMaxLength(WorkflowModel.LocaleMaxLength);
            assignee.Property(item => item.UserId).HasColumnName("user_id");
            assignee.Property(item => item.AssignedAt).HasColumnName("assigned_at");
            assignee.Property(item => item.AssignedById).HasColumnName("assigned_by_id");
            assignee.HasIndex(item => item.UserId).HasDatabaseName("ix_cms_workflows_assignee_user");
        });

        modelBuilder.Entity<WorkflowNotification>(notification =>
        {
            notification.ToTable(NotificationTable);
            notification.HasKey(item => item.Id);
            notification.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            notification.Property(item => item.UserId).HasColumnName("user_id");
            notification.Property(item => item.SiteId).HasColumnName("site_id");
            notification.Property(item => item.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(WorkflowModel.KindMaxLength);
            notification.Property(item => item.Type).HasColumnName("type").HasMaxLength(WorkflowModel.TypeMaxLength).IsRequired();
            notification.Property(item => item.DocumentId).HasColumnName("document_id");
            notification.Property(item => item.Locale).HasColumnName("locale").HasMaxLength(WorkflowModel.LocaleMaxLength).IsRequired();
            notification.Property(item => item.TransitionId).HasColumnName("transition_id");
            notification.Property(item => item.CreatedAt).HasColumnName("created_at");
            notification.Property(item => item.ReadAt).HasColumnName("read_at");
            notification.Property(item => item.EmailedAt).HasColumnName("emailed_at");
            notification.HasIndex(item => new { item.UserId, item.CreatedAt, item.Id }).HasDatabaseName("ix_cms_workflows_notification_user");
            notification.HasIndex(item => item.DocumentId).HasDatabaseName("ix_cms_workflows_notification_document");
            notification.HasIndex(item => item.SiteId).HasDatabaseName("ix_cms_workflows_notification_site");
            notification.HasIndex(item => item.CreatedAt).HasDatabaseName("ix_cms_workflows_notification_created");
        });

        modelBuilder.Entity<WorkflowPreference>(preference =>
        {
            preference.ToTable(PreferenceTable);
            preference.HasKey(item => item.UserId);
            preference.Property(item => item.UserId).HasColumnName("user_id").ValueGeneratedNever();
            preference.Property(item => item.Email).HasColumnName("email").ValueGeneratedNever();
        });
    }
}
