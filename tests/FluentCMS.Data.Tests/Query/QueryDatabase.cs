using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Core.Tests.Schema;
using FluentCMS.Data.Tests.Content;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Providers;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FluentCMS.Data.Tests.Query;

// A database of the real provider with a schema that has every kind of field, and helpers that write rows the way
// the content service will.
internal sealed class QueryDatabase : IDisposable
{
    public static readonly Guid SiteA = Guid.CreateVersion7();
    public static readonly Guid SiteB = Guid.CreateVersion7();

    public static readonly SchemaModel Schema = SampleSchema.NewBuilder()
        .AddComponent("seo", component => component
            .Field("metaTitle", "text")
            .Field("metaDescription", "text")
            .Field("internal", "text", field => field.Hidden()))
        .AddBlock("hero", block => block
            .Field("heading", "text")
            .Field("level", "integer")
            .Field("score", "decimal")
            .Field("featured", "boolean")
            .Field("on", "date")
            .Field("kinds", "select", field => field.Multiple().Setting(FieldSettings.Options, new[] { "wide", "tall" }))
            .Field("at", "dateTime")
            .Field("note", "richText")
            .Field("internal", "text", field => field.Hidden()))
        .AddBlock("quote", block => block.Field("text", "text"))
        .AddCollection("company", type => type
            .Field("name", "text")
            .Field("owner", "relation", field => field.Relation("author")))
        .AddCollection("author", type => type
            .Field("name", "text", field => field.Required())
            .Field("secret", "text", field => field.Hidden())
            .Field("age", "integer")
            .Field("company", "relation", field => field.Relation("company"))
            .Field("latest", "relation", field => field.Relation("article")))
        .AddCollection("tag", type => type
            .Scope(ContentScope.Global)
            .Field("name", "text"))
        .AddCollection("article", type => type
            .Localized()
            .Field("title", "text", field => field.Required().Localizable().Searchable())
            .Field("slug", "slug", field => field.Localizable())
            .Field("subtitle", "text", field => field.Localizable().Searchable())
            .Field("body", "richText", field => field.Localizable())
            .Field("views", "integer")
            .Field("price", "decimal")
            .Field("featured", "boolean")
            .Field("publishedOn", "dateTime", field => field.Indexed())
            .Field("issued", "date")
            .Field("category", "select", field => field.Setting(FieldSettings.Options, new[] { "news", "opinion" }))
            .Field("labels", "select", field => field.Multiple().Setting(FieldSettings.Options, new[] { "net", "sql", "web" }))
            .Field("contact", "email")
            .Field("link", "url")
            .Field("summary", "longText")
            .Field("region", "text")
            .Field("author", "relation", field => field.Relation("author", "articles", false))
            .Field("tags", "relation", field => field.Multiple().Relation("tag", null, true))
            .Field("related", "relation", field => field.Multiple().Relation("article"))
            .Field("sponsor", "relation", field => field.Localizable().Relation("author"))
            .Field("hero", "media")
            .Field("sections", "blocks", field => field.Setting(FieldSettings.Blocks, new[] { "hero", "quote" }))
            .Field("seo", "component", field => field.Setting(FieldSettings.Component, "seo"))
            .Field("faq", "component", field => field.Multiple().Setting(FieldSettings.Component, "seo"))
            .Field("metadata", "json")
            .Field("secret", "text", field => field.Hidden()))
        .Build();

    private readonly TestDatabase _database = TestDatabase.Create(forSystemTables: true);
    private readonly SchemaModel _schema;
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;

    public QueryDatabase(Action<FluentCmsBuilder>? configure = null, SchemaModel? schema = null)
    {
        // A ServiceDatabase has made its types those of the run already.
        _schema = schema ?? (DocumentTypes.AreOn ? DocumentTypes.Of(Schema) : Schema);
        try
        {
            _services = _database.CreateServices(_schema, configure);
            _scope = _services.CreateScope();
            Context = _scope.ServiceProvider.GetRequiredService<CmsDbContext>();

            // Creating the tables of CmsDbContext would skip the system tables, because they are excluded from its migrations.
            _database.CreateSystemTables(Services.GetRequiredService<SystemDbContext>());
            Context.GetService<IRelationalDatabaseCreator>().CreateTables();
            Services.GetRequiredService<EntryIndexes>().Use(DocumentTypes.Whole(_schema));
        }
        catch
        {
            // xunit disposes no test class whose constructor throws, and the database would outlive the test.
            Dispose();
            throw;
        }
    }

    public CmsDbContext Context { get; }

    public string ConnectionString => _database.ConnectionString;

    public IServiceProvider Services => _scope.ServiceProvider;

    public IServiceScope NewScope() => _services.CreateScope();

    // Another process on the same database file, with its own container.
    public ServiceProvider NewInstance(Action<FluentCmsBuilder>? configure = null) => _database.CreateServices(_schema, configure);

    // The same database read by another schema, as after a change of the schema that changes no table.
    public ServiceProvider NewInstance(SchemaModel schema) => _database.CreateServices(schema);

    public ContentQueryEngine Engine(IContentQueryAccess? access = null, ContentQueryOptions? options = null, ISearchIndex? search = null) => new(
        Context,
        _schema,
        Services.GetRequiredService<IJsonSqlDialect>(),
        access ?? new OpenContentQueryAccess(),
        options ?? new ContentQueryOptions(),
        search ?? Services.GetRequiredService<ISearchIndex>(),
        Services.GetRequiredService<ReferenceResolvers>(),
        Services.GetRequiredService<ManagementShape>(),
        Services.GetRequiredService<TargetTypes>(),
        Services.GetRequiredService<FluentCMS.Core.ProseMirror.RichTextOptions>(),
        Services.GetRequiredService<EntryIndexes>());

    public Guid AddArticle(string title, Dictionary<string, object?>? values = null, string locale = "en", short state = ContentState.Published, Guid? id = null, Guid? site = null, Guid? createdBy = null)
    {
        var documentId = id ?? Guid.CreateVersion7();
        var shared = new[] { "views", "price", "featured", "published_on", "issued", "category", "labels", "contact", "link", "summary", "region", "sections", "seo_meta_title", "seo_meta_description", "seo_internal", "metadata", "secret", "faq" };

        if (id is null)
        {
            AddDocument("article", documentId, locale, state, site ?? SiteA, createdBy);
            var row = new Dictionary<string, object>
            {
                ["document_id"] = documentId,
                ["site_id"] = site ?? SiteA,
                ["state"] = state,
                ["labels"] = "[]",
                ["sections"] = "[]",
                ["faq"] = "[]",
            };
            CopyValues(values, row, shared);
            AddRow("article", row);
        }
        else
        {
            AddDocument("article", documentId, locale, state, site ?? SiteA, createdBy);
        }

        var localized = new Dictionary<string, object>
        {
            ["document_id"] = documentId,
            ["site_id"] = site ?? SiteA,
            ["locale"] = locale,
            ["state"] = state,
            ["title"] = title,
            ["slug"] = title.ToLowerInvariant(),
            ["body"] = RichText.Empty.Json,
        };
        CopyValues(values, localized, ["subtitle", "body"]);
        AddRow("article", localized, isLocalized: true);

        Context.SaveChanges();
        return documentId;
    }

    public Guid AddAuthor(string name, string? secret = null, short state = ContentState.Published, long? age = null, Guid? createdBy = null)
    {
        var id = Guid.CreateVersion7();
        AddDocument("author", id, "", state, SiteA, createdBy);
        var row = new Dictionary<string, object> { ["document_id"] = id, ["site_id"] = SiteA, ["state"] = state, ["name"] = name };
        if (secret is not null)
        {
            row["secret"] = secret;
        }

        if (age is not null)
        {
            row["age"] = age;
        }

        AddRow("author", row);
        Context.SaveChanges();
        return id;
    }

    public Guid AddCompany(string name)
    {
        var id = Guid.CreateVersion7();
        AddDocument("company", id, "", ContentState.Published, SiteA);
        AddRow("company", new Dictionary<string, object> { ["document_id"] = id, ["site_id"] = SiteA, ["state"] = ContentState.Published, ["name"] = name });
        Context.SaveChanges();
        return id;
    }

    public Guid AddTag(string name)
    {
        var id = Guid.CreateVersion7();
        AddDocument("tag", id, "", ContentState.Published, null);
        AddRow("tag", new Dictionary<string, object> { ["document_id"] = id, ["state"] = ContentState.Published, ["name"] = name });
        Context.SaveChanges();
        return id;
    }

    public void Relate(string sourceType, Guid source, string field, string targetType, Guid target, int position = 0, short state = ContentState.Published, string locale = "")
    {
        Context.References.Add(new Reference
        {
            SourceType = sourceType,
            SourceDocumentId = source,
            State = state,
            Locale = locale,
            Field = FieldStorage.ByPath(_schema, _schema.FindContentType(sourceType)!)[field].ReferencePath,
            Position = position,
            TargetType = targetType,
            TargetId = target,
        });
        Context.SaveChanges();
    }

    public void Trash(Guid id)
    {
        foreach (var document in Context.Documents.Where(document => document.DocumentId == id).ToList())
        {
            document.DeletedAt = DateTimeOffset.UtcNow;
        }

        Context.SaveChanges();
    }

    public void Delete(Guid id)
    {
        Context.Documents.Where(document => document.DocumentId == id).ExecuteDelete();
        var article = _schema.FindContentType("article")!;
        Context.Rows(StorageNames.Table(article)).Where(row => EF.Property<Guid>(row, "document_id") == id).ExecuteDelete();
        Context.Rows(StorageNames.LocaleTable(article)).Where(row => EF.Property<Guid>(row, "document_id") == id).ExecuteDelete();
    }

    public Guid AddRoleForTest(string name, params (string Permission, PermissionConstraints? Constraints)[] grants) =>
        AddRoleForTest(name, null, grants);

    public Guid AddRoleForTest(string name, Guid? site, params (string Permission, PermissionConstraints? Constraints)[] grants)
    {
        using var scope = NewScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        var role = new Role { Name = name, SiteId = site };
        context.Add(role);
        context.SaveChanges();

        foreach (var (permission, constraints) in grants)
        {
            context.Add(new RoleGrant { RoleId = role.Id, Permission = permission, Constraints = constraints?.ToJson() });
        }

        context.SaveChanges();
        return role.Id;
    }

    public void GrantForTest(Guid role, string permission)
    {
        using var scope = NewScope();
        var context = scope.ServiceProvider.GetRequiredService<CmsDbContext>();
        context.Add(new RoleGrant { RoleId = role, Permission = permission });
        context.SaveChanges();
    }

    public Task<ContentQueryResult> RunAsync(string queryString, IContentQueryAccess? access = null, ContentQueryOptions? options = null, string type = "article", ISearchIndex? search = null) =>
        Engine(access, options, search).ExecuteAsync(type, BracketQueryParser.Parse(queryString), TestContext.Current.CancellationToken);

    public void Dispose()
    {
        _scope?.Dispose();
        _services?.Dispose();
        _database.Dispose();
    }

    private void AddDocument(string type, Guid id, string locale, short state, Guid? site, Guid? createdBy = null)
    {
        var now = DateTimeOffset.UtcNow;
        Context.Documents.Add(new Document
        {
            DocumentId = id,
            Locale = locale,
            Type = type,
            SiteId = site,
            Status = state == ContentState.Published ? EntryStatus.Published : EntryStatus.Draft,
            DraftVersion = 3,
            PublishedVersion = state == ContentState.Published ? 2 : null,
            PublishedAt = state == ContentState.Published ? now : null,
            CreatedAt = now,
            CreatedBy = createdBy ?? Guid.Empty,
            UpdatedAt = now,
            UpdatedBy = Guid.Empty,
        });
    }

    // A row by the columns of the table of its type, which for a document type is written as the data it would have.
    private void AddRow(string typeName, Dictionary<string, object> row, bool isLocalized = false)
    {
        var type = _schema.FindContentType(typeName)!;
        if (type.Storage == SchemaStorage.Document)
        {
            var fields = FieldStorage.Of(_schema, type).Where(stored => stored.Localized == isLocalized && stored.Kind != FieldStorageKind.Reference).ToList();
            var data = new DocumentCodec(_schema).Write(type, null, [], fields, stored => row.GetValueOrDefault(stored.Column));
            row = row.Where(pair => fields.TrueForAll(stored => stored.Column != pair.Key)).ToDictionary();
            row[StorageNames.Type] = typeName;
            row[StorageNames.Data] = data;
            var stored = DocumentCodec.Parse(data);
            Context.AddRange(IndexedValues.IndexRows(
                type,
                IndexedFields.Of(_schema, type),
                (Guid)row["document_id"],
                (Guid?)row.GetValueOrDefault("site_id"),
                (short)row["state"],
                (string?)row.GetValueOrDefault("locale"),
                field => new DocumentCodec(_schema).Read(stored, field)));
        }

        Context.Rows(isLocalized ? StorageNames.LocaleTable(type) : StorageNames.Table(type)).Add(row);
    }

    private static void CopyValues(Dictionary<string, object?>? values, Dictionary<string, object> row, string[] columns)
    {
        foreach (var column in columns)
        {
            if (values is not null && values.TryGetValue(column, out var value))
            {
                row[column] = value!;
            }
        }
    }
}

// Reads everything but drafts, for tests of the query itself.
internal sealed class OpenContentQueryAccess : IContentQueryAccess
{
    public bool CanReadType(SchemaType type) => true;

    public bool CanReadDraft(SchemaType type) => false;

    public bool CanReadField(SchemaType type, string field) => true;

    public ContentFilter? RowRule(SchemaType type) => null;
}

internal sealed class QueryAccess : IContentQueryAccess
{
    public HashSet<string> DeniedTypes { get; } = [];

    public HashSet<string> DeniedDrafts { get; } = [];

    public HashSet<string> DeniedFields { get; } = [];

    public Dictionary<string, ContentFilter> RowRules { get; } = [];

    public IContentQueryAccess? PublishedTargets { get; init; }

    public bool CanReadType(SchemaType type) => !DeniedTypes.Contains(type.Name);

    public bool CanReadDraft(SchemaType type) => !DeniedDrafts.Contains(type.Name);

    public bool CanReadField(SchemaType type, string field) => !DeniedFields.Contains($"{type.Name}.{field}");

    public ContentFilter? RowRule(SchemaType type) => RowRules.GetValueOrDefault(type.Name);
}
