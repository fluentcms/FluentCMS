using System.Text.Json.Nodes;
using FluentCMS.Content;
using FluentCMS.Plugins.Sample;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FluentCMS.Plugins.Tests;

// A second plugin with a stream, after the sample it depends on. Its model is empty, so its one hand-written migration
// needs no snapshot.
[FluentCmsPlugin("late", SdkRange = "[1.0.0,2.0.0)", DependsOn = ["sample"])]
public sealed class LatePlugin : IPlugin
{
    public const string Table = "cms_late_item";
    public const string MigrationId = "20261106000000_InitialLate";

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddMigrations(typeof(LatePlugin).Assembly);

    public void Configure(IPluginAppBuilder app)
    {
    }
}

[DbContext(typeof(PluginDbContext<LatePlugin>))]
[Migration(LatePlugin.MigrationId)]
public sealed class InitialLate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: LatePlugin.Table,
            columns: table => new { id = table.Column<Guid>(nullable: false) },
            constraints: table => table.PrimaryKey("PK_cms_late_item", item => item.id));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(LatePlugin.Table);
}

[FluentCmsPlugin("stray", SdkRange = "[1.0.0,2.0.0)")]
public sealed class StrayTablePlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<StrayModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class StrayModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder) => modelBuilder.Entity<SampleNote>().ToTable("cms_other_item");
}

[FluentCmsPlugin("history", SdkRange = "[1.0.0,2.0.0)")]
public sealed class HistoryTablePlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<HistoryModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class HistoryModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder) => modelBuilder.Entity<SampleNote>().ToTable("cms_history__migrations");
}

[FluentCmsPlugin("twice", SdkRange = "[1.0.0,2.0.0)")]
public sealed class TwiceMigratedPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin
        .AddMigrations(typeof(TwiceMigratedPlugin).Assembly)
        .AddMigrations(typeof(SamplePlugin).Assembly);

    public void Configure(IPluginAppBuilder app)
    {
    }
}

[FluentCmsPlugin("coded", SdkRange = "[1.0.0,2.0.0)")]
public sealed class CodedPlugin : IPlugin
{
    public string Code { get; set; } = "FCMS9902";

    public int Status { get; set; } = 409;

    public string Title { get; set; } = "Coded";

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddErrorCode(Code, Status, Title);

    public void Configure(IPluginAppBuilder app)
    {
    }
}

[FluentCmsPlugin("typed", SdkRange = "[1.0.0,2.0.0)")]
public sealed class TextImpostorPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddFieldType<TextImpostorFieldType>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

[FluentCmsPlugin("named", SdkRange = "[1.0.0,2.0.0)")]
public sealed class NamedFieldTypePlugin : IPlugin
{
    public Action<IPluginServiceBuilder> AddFieldType { get; set; } = static _ => { };

    public void ConfigureServices(IPluginServiceBuilder plugin) => AddFieldType(plugin);

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class ColonFieldType() : ImpostorFieldType("acme:geo");

public sealed class DigitFirstFieldType() : ImpostorFieldType("3d");

public sealed class CommentFieldType() : ImpostorFieldType("geo*/");

public sealed class RetiredSettingFieldType() : ImpostorFieldType("geo")
{
    public override IReadOnlyList<FieldSettingDescriptor> Settings { get; } = [new FieldSettingDescriptor { Key = "retired", Kind = FieldSettingKind.Boolean }];
}

public sealed class HeldLongTextSettingFieldType() : ImpostorFieldType("geo")
{
    public override IReadOnlyList<FieldSettingDescriptor> Settings { get; } = [new FieldSettingDescriptor { Key = "heldLongText", Kind = FieldSettingKind.Boolean }];
}

public sealed class DottedFieldType() : ImpostorFieldType("acme.geo-point_2");

[FluentCmsPlugin("excerpt", SdkRange = "[1.0.0,2.0.0)")]
public sealed class ExcerptImpostorPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddFieldType<ExcerptImpostorFieldType>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public abstract class ImpostorFieldType(string name) : IFieldType
{
    public string Name => name;

    public IReadOnlyList<Type> ClrTypes { get; } = [typeof(string)];

    public IReadOnlySet<FilterOperator> FilterOperators { get; } = new HashSet<FilterOperator>();

    public virtual IReadOnlyList<FieldSettingDescriptor> Settings { get; } = [];

    public bool Sortable(SchemaField field) => false;

    public bool Indexable(SchemaField field) => false;

    public FieldStorageKind StorageKind(SchemaField field) => FieldStorageKind.Column;

    public bool TryCoerce(object? value, SchemaField field, out object? result, out string? message)
    {
        result = value;
        message = null;
        return true;
    }

    public JsonObject OpenApiSchema(SchemaField field) => new() { ["type"] = "string" };
}

public sealed class TextImpostorFieldType() : ImpostorFieldType("text");

public sealed class ExcerptImpostorFieldType() : ImpostorFieldType(ExcerptFieldType.TypeName);

[FluentCmsPlugin("routed", SdkRange = "[1.0.0,2.0.0)")]
public sealed class RoutedPlugin : IPlugin
{
    public string Prefix { get; set; } = "/routed";

    public bool Management { get; set; }

    public bool Delivery { get; set; }

    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
    }

    public void Configure(IPluginAppBuilder app)
    {
        var group = Management ? app.MapManagement(Prefix) : Delivery ? app.MapDelivery(Prefix) : app.MapGroup(Prefix);
        group.MapGet("/ping", () => "pong");

        // Each way an endpoint ends up a plain RequestDelegate: cast, bound by overload resolution, and given to Map.
        group.MapGet("/raw", (RequestDelegate)(context => context.Response.WriteAsync("raw")));
        group.MapGet("/context", (HttpContext context) => context.Response.WriteAsync("context"));
        group.Map("/mapped", context => context.Response.WriteAsync("mapped"));
        group.MapGet("/open", (HttpContext context) => context.Response.WriteAsync("open")).AllowAnonymous();
    }
}

// Maps a group that is an OAuth protected resource, and a second one when a test names it. Its endpoint says it allows
// anonymous callers, which a protected resource does not take.
[FluentCmsPlugin("guarded", SdkRange = "[1.0.0,2.0.0)")]
public sealed class GuardedPlugin : IPlugin
{
    public string Prefix { get; set; } = "/guarded";

    public string? Second { get; set; }

    public string Scope { get; set; } = "mcp";

    public Origin Origin { get; set; } = Origin.Api;

    public void ConfigureServices(IPluginServiceBuilder plugin)
    {
    }

    public void Configure(IPluginAppBuilder app)
    {
        Map(app, Prefix);
        if (Second is not null)
        {
            Map(app, Second);
        }
    }

    private void Map(IPluginAppBuilder app, string prefix) =>
        app.MapProtectedResource(prefix, new ProtectedResourceOptions { Scope = Scope, Origin = Origin, Name = "Guarded" })
            .MapGet("/origin", (IOperationContextAccessor operations) => operations.Current!.Origin.ToString())
            .AllowAnonymous();
}

public sealed class FakeServiceBuilder : IPluginServiceBuilder
{
    public string Name => "fake";

    public Microsoft.Extensions.DependencyInjection.IServiceCollection Services { get; } = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

    public FluentCMS.Providers.IProviderSlots Providers => throw new NotSupportedException();

    public IPluginServiceBuilder AddFieldType<TFieldType>()
        where TFieldType : class, IFieldType, new() => this;

    public IPluginServiceBuilder AddPermissions<TProvider>()
        where TProvider : class, FluentCMS.Authorization.IPermissionProvider => this;

    public IPluginServiceBuilder AddSettings<TSettings>()
        where TSettings : class, new() => this;

    public IPluginServiceBuilder AddProviderSlot<TSlot, TDefault>()
        where TSlot : class
        where TDefault : class, TSlot => this;

    public IPluginServiceBuilder AddJob<TJob, TPayload>(string type, TimeSpan? attemptTimeout)
        where TJob : class, FluentCMS.Jobs.IJob<TPayload> => this;

    public IPluginServiceBuilder AddJobQueue(string name, Func<IServiceProvider, int> workers) => this;

    public IPluginServiceBuilder AddEventHandler<TEvent, THandler>()
        where TEvent : FluentCMS.Events.CmsEvent
        where THandler : class, FluentCMS.Events.IEventHandler<TEvent> => this;

    public IPluginServiceBuilder AddOutboxHandler<TEvent, THandler>(string name)
        where TEvent : FluentCMS.Events.CmsEvent
        where THandler : class, FluentCMS.Events.IOutboxEventHandler<TEvent> => this;

    public IPluginServiceBuilder AddActivity<TEvent>(string name, Func<TEvent, FluentCMS.Activity.ActivityEntry> describe)
        where TEvent : FluentCMS.Events.CmsEvent => this;

    public IPluginServiceBuilder AddErrorCode(string code, int status, string title) => this;

    public IPluginServiceBuilder AddMcpTools<TProvider>()
        where TProvider : class, FluentCMS.Agents.IMcpToolProvider => this;

    public IPluginServiceBuilder AddMcpResources<TProvider>()
        where TProvider : class, FluentCMS.Agents.IMcpResourceProvider => this;

    public IPluginServiceBuilder AddMcpPrompts<TProvider>()
        where TProvider : class, FluentCMS.Agents.IMcpPromptProvider => this;

    public IPluginServiceBuilder AddTransferContributor<TContributor>()
        where TContributor : class, FluentCMS.Transfer.ITransferContributor => this;
}


// A plugin's prefix can hold another plugin's tables or a system table, which the prefix check alone would let through.
[FluentCmsPlugin("ai", SdkRange = "[1.0.0,2.0.0)")]
public sealed class AiPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<AssistUsageModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

[FluentCmsPlugin("ai-assist", SdkRange = "[1.0.0,2.0.0)")]
public sealed class AiAssistPlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<AssistUsageModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class AssistUsageModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder) => modelBuilder.Entity<SampleNote>().ToTable("cms_ai_assist_usage");
}

[FluentCmsPlugin("site", SdkRange = "[1.0.0,2.0.0)")]
public sealed class SiteTablePlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<SiteLocaleModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class SiteLocaleModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder) => modelBuilder.Entity<SampleNote>().ToTable("cms_site_locale");
}

// Its model gives the name the test sets to what the test names, on the test's own flow, and its own names to the rest.
[FluentCmsPlugin("long", SdkRange = "[1.0.0,2.0.0)")]
public sealed class LongNamePlugin : IPlugin
{
    public static readonly AsyncLocal<(string Named, string Name)> Naming = new();

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<LongNameModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class LongNamedNote
{
    public Guid Id { get; set; }

    public Guid? ParentId { get; set; }
}

public sealed class LongNameModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder)
    {
        var (named, given) = LongNamePlugin.Naming.Value;
        string Name(string what, string otherwise) => named == what ? given : otherwise;

        // A "derived" key or foreign key gets no name, and its table the one the test sets, which EF's name is built from.
        var derived = named is "derived key" or "derived foreign key";

        modelBuilder.Entity<LongNamedNote>(note =>
        {
            note.ToTable(derived ? given : Name("table", "cms_long_note"), table =>
            {
                table.HasCheckConstraint(Name("check constraint", "ck_cms_long_note_parent"), "parent_id <> id");
                if (named == "table column")
                {
                    table.Property(item => item.ParentId).HasColumnName(given);
                }
            });
            if (named == "view")
            {
                note.ToView(given);
            }

            var key = note.HasKey(item => item.Id);
            if (named != "derived key")
            {
                key.HasName(Name("key", "pk_cms_long_note"));
            }

            note.Property(item => item.Id).HasColumnName("id");
            note.Property(item => item.ParentId).HasColumnName(Name("column", "parent_id"));
            var parent = note.HasOne<LongNamedNote>().WithMany().HasForeignKey(item => item.ParentId);
            if (named != "derived foreign key")
            {
                parent.HasConstraintName(Name("foreign key", "fk_cms_long_note_parent"));
            }

            note.HasIndex(item => item.ParentId).HasDatabaseName(Name("index", "ix_cms_long_note_parent"));
            note.HasIndex(item => new { item.Id, item.ParentId }, Name("named index", "ix_cms_long_note_id_parent"));

            // Named by EF: IX_cms_long_note_parent_id_id, or after the table and the column the test names. Left out where
            // the test measures the foreign key's name, which comes after it.
            if (named != "derived foreign key")
            {
                note.HasIndex(item => new { item.ParentId, item.Id });
            }
        });
    }
}

// Its model maps an order and a second type in the shape the test sets, with the test's name on the table the shape names.
[FluentCmsPlugin("shared", SdkRange = "[1.0.0,2.0.0)")]
public sealed class SharedTablePlugin : IPlugin
{
    public const string Order = "cms_shared_order";

    public static readonly AsyncLocal<(string Shape, string Table)> Shaping = new();

    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddModel<SharedTableModel>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class SharedOrder
{
    public Guid Id { get; set; }

    public SharedAddress Address { get; set; } = new();
}

public sealed class SharedAddress
{
    public string Street { get; set; } = string.Empty;
}

public sealed class SharedDetail
{
    public Guid Id { get; set; }

    public string Note { get; set; } = string.Empty;
}

public sealed class SharedLine
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }
}

public sealed class SharedTableModel : IPluginModelContributor
{
    public void Configure(ModelBuilder modelBuilder)
    {
        var (shape, table) = SharedTablePlugin.Shaping.Value;

        modelBuilder.Entity<SharedOrder>(order =>
        {
            order.ToTable(shape is "owned" or "split" ? table : SharedTablePlugin.Order);
            order.HasKey(item => item.Id).HasName("pk_cms_shared_order");
            order.Property(item => item.Id).HasColumnName("id");
            switch (shape)
            {
                case "owned":
                    order.OwnsOne(item => item.Address, address => address.Property(item => item.Street).HasColumnName("street"));
                    break;
                case "owned table":
                    order.OwnsOne(item => item.Address, address =>
                    {
                        address.ToTable(table);
                        address.Property(item => item.Street).HasColumnName("street");
                    });
                    break;
                default:
                    order.Ignore(item => item.Address);
                    break;
            }
        });

        if (shape == "split")
        {
            modelBuilder.Entity<SharedDetail>(detail =>
            {
                detail.ToTable(table);
                detail.HasKey(item => item.Id).HasName("pk_cms_shared_order");
                detail.Property(item => item.Id).HasColumnName("id");
                detail.Property(item => item.Note).HasColumnName("note");
                detail.HasOne<SharedOrder>().WithOne().HasForeignKey<SharedDetail>(item => item.Id);
            });
        }

        if (shape == "two tables")
        {
            modelBuilder.Entity<SharedLine>(line =>
            {
                line.ToTable(table);
                line.HasKey(item => item.Id).HasName("pk_cms_shared_line");
                line.Property(item => item.Id).HasColumnName("id");
                line.Property(item => item.OrderId).HasColumnName("order_id");
                line.HasOne<SharedOrder>().WithMany().HasForeignKey(item => item.OrderId);
            });
        }
    }
}

[FluentCmsPlugin("required", SdkRange = "[1.0.0,2.0.0)")]
public sealed class RequiredReferencePlugin : IPlugin
{
    public void ConfigureServices(IPluginServiceBuilder plugin) => plugin.AddFieldType<RequiredReferenceFieldType>();

    public void Configure(IPluginAppBuilder app)
    {
    }
}

public sealed class RequiredReferenceFieldType() : ImpostorFieldType("requiredExcerpt")
{
    public override IReadOnlyList<FieldSettingDescriptor> Settings { get; } = [new FieldSettingDescriptor { Key = "of", Kind = FieldSettingKind.FieldReference, Required = true }];
}
