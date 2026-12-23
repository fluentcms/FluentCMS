using FluentCMS.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FluentCMS.Plugins.Workflows;

// The stage of a document in a locale and the version of the draft that entered it. An entry with no row is at the first
// stage of its workflow.
internal sealed class WorkflowState
{
    // The version of a state that an assignment made of an entry that never moved. It stays at the first stage however often
    // its draft is saved.
    public const int NeverMoved = 0;

    public Guid DocumentId { get; set; }

    // Empty for a type that is not localized.
    public string Locale { get; set; } = "";

    // Null for a global type, whose entries outlive a site.
    public Guid? SiteId { get; set; }

    public string Type { get; set; } = "";

    public string Workflow { get; set; } = "";

    public string Stage { get; set; } = "";

    public int Version { get; set; }

    public DateTimeOffset EnteredAt { get; set; }

    public PrincipalKind EnteredByKind { get; set; }

    public Guid EnteredById { get; set; }

    public string EnteredByName { get; set; } = "";

    // Goes up by one with every write. It is a concurrency token, so of two moves of one entry only the first is written.
    public int Revision { get; set; } = 1;
}

// A task of the stage an entry is at. The one type is the approval, which the transition out of the stage is itself.
internal sealed class WorkflowTask
{
    public Guid DocumentId { get; set; }

    public string Locale { get; set; } = "";

    public string Task { get; set; } = "";

    public string Type { get; set; } = "";

    public string Status { get; set; } = "";

    public string Data { get; set; } = "{}";

    public DateTimeOffset UpdatedAt { get; set; }
}

// A move of an entry, kept until the entry is purged. Transition is null where the plugin moved it itself.
internal sealed class WorkflowMove
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public string Locale { get; set; } = "";

    public Guid? SiteId { get; set; }

    public string Workflow { get; set; } = "";

    public string? Transition { get; set; }

    public string FromStage { get; set; } = "";

    public string ToStage { get; set; } = "";

    public int Version { get; set; }

    public PrincipalKind ActorKind { get; set; }

    public Guid ActorId { get; set; }

    public string ActorName { get; set; } = "";

    public Origin Origin { get; set; }

    public string? ClientId { get; set; }

    public string? Comment { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

internal static class WorkflowTasks
{
    public const string Approval = "approval";

    public const string Open = "open";
}

internal sealed class WorkflowModel : IPluginModelContributor
{
    public const string StateTable = "cms_workflows_state";
    public const string TaskTable = "cms_workflows_task";
    public const string TransitionTable = "cms_workflows_transition";

    public const int TypeMaxLength = 64;
    public const int LocaleMaxLength = 16;
    public const int KindMaxLength = 16;
    public const int ActorNameMaxLength = 256;
    public const int ClientIdMaxLength = 256;
    public const int CommentMaxLength = 2000;

    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkflowState>(state =>
        {
            state.ToTable(StateTable);
            state.HasKey(item => new { item.DocumentId, item.Locale });
            state.Property(item => item.DocumentId).HasColumnName("document_id");
            state.Property(item => item.Locale).HasColumnName("locale").HasMaxLength(LocaleMaxLength);
            state.Property(item => item.SiteId).HasColumnName("site_id");
            state.Property(item => item.Type).HasColumnName("type").HasMaxLength(TypeMaxLength).IsRequired();
            Name(state.Property(item => item.Workflow), "workflow");
            Name(state.Property(item => item.Stage), "stage");
            state.Property(item => item.Version).HasColumnName("version");
            state.Property(item => item.EnteredAt).HasColumnName("entered_at");
            state.Property(item => item.EnteredByKind).HasColumnName("entered_by_kind").HasConversion<string>().HasMaxLength(KindMaxLength);
            state.Property(item => item.EnteredById).HasColumnName("entered_by_id");
            state.Property(item => item.EnteredByName).HasColumnName("entered_by_name").HasMaxLength(ActorNameMaxLength).IsRequired();
            state.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
            state.HasIndex(item => new { item.SiteId, item.Type, item.Workflow, item.Stage }).HasDatabaseName("ix_cms_workflows_state_site_type");
            // The order of the queue.
            state.HasIndex(item => new { item.SiteId, item.EnteredAt, item.DocumentId, item.Locale }).HasDatabaseName("ix_cms_workflows_state_site_entered");
        });

        modelBuilder.Entity<WorkflowTask>(task =>
        {
            task.ToTable(TaskTable);
            task.HasKey(item => new { item.DocumentId, item.Locale, item.Task });
            task.Property(item => item.DocumentId).HasColumnName("document_id");
            task.Property(item => item.Locale).HasColumnName("locale").HasMaxLength(LocaleMaxLength);
            Name(task.Property(item => item.Task), "task");
            Name(task.Property(item => item.Type), "type");
            task.Property(item => item.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            task.Property(item => item.Data).HasColumnName("data").IsRequired();
            task.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<WorkflowMove>(move =>
        {
            move.ToTable(TransitionTable);
            move.HasKey(item => item.Id);
            move.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            move.Property(item => item.DocumentId).HasColumnName("document_id");
            move.Property(item => item.Locale).HasColumnName("locale").HasMaxLength(LocaleMaxLength).IsRequired();
            move.Property(item => item.SiteId).HasColumnName("site_id");
            Name(move.Property(item => item.Workflow), "workflow");
            move.Property(item => item.Transition).HasColumnName("transition").HasMaxLength(WorkflowRules.NameMaxLength);
            Name(move.Property(item => item.FromStage), "from_stage");
            Name(move.Property(item => item.ToStage), "to_stage");
            move.Property(item => item.Version).HasColumnName("version");
            move.Property(item => item.ActorKind).HasColumnName("actor_kind").HasConversion<string>().HasMaxLength(KindMaxLength);
            move.Property(item => item.ActorId).HasColumnName("actor_id");
            move.Property(item => item.ActorName).HasColumnName("actor_name").HasMaxLength(ActorNameMaxLength).IsRequired();
            move.Property(item => item.Origin).HasColumnName("origin").HasConversion<string>().HasMaxLength(KindMaxLength);
            move.Property(item => item.ClientId).HasColumnName("client_id").HasMaxLength(ClientIdMaxLength);
            move.Property(item => item.Comment).HasColumnName("comment").HasMaxLength(CommentMaxLength);
            move.Property(item => item.OccurredAt).HasColumnName("occurred_at");
            move.HasIndex(item => new { item.DocumentId, item.Locale, item.OccurredAt }).HasDatabaseName("ix_cms_workflows_transition_document");
            move.HasIndex(item => item.SiteId).HasDatabaseName("ix_cms_workflows_transition_site");
        });

        WorkflowPeopleModel.Configure(modelBuilder);
    }

    private static void Name(PropertyBuilder<string> property, string column) =>
        property.HasColumnName(column).HasMaxLength(WorkflowRules.NameMaxLength).IsRequired();
}
