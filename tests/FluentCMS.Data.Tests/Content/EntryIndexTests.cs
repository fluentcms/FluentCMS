using System.Data.Common;
using System.Data.SqlTypes;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentCMS.Content;
using FluentCMS.Core.Authorization;
using FluentCMS.Core.Content;
using FluentCMS.Core.Content.Query;
using FluentCMS.Core.Jobs;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Providers;
using FluentCMS.Data.Tests.Storage;
using FluentCMS.Hooks;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Content.RuntimeSchemaDatabase;

namespace FluentCMS.Data.Tests.Content;

// The rows of cms__entry_index and cms__entry_unique through the life of an entry and of a definition. That a query gives the
// same by them as by data is in DocumentQueryTests and the Indexed classes of DocumentStorageTests.
public sealed class EntryIndexTests : IDisposable
{
    private const string Item = """
        {
          "collections": [
            { "name": "item", "localized": true, "fields": [
              { "name": "title", "type": "text", "localizable": true, "indexed": true },
              { "name": "code", "type": "text", "unique": true },
              { "name": "rank", "type": "integer", "indexed": true },
              { "name": "plain", "type": "text" },
              { "name": "part", "type": "component", "component": "part" }
            ] },
            { "name": "bare", "fields": [ { "name": "code", "type": "text" }, { "name": "part", "type": "component", "component": "part" } ] }
          ],
          "components": [ { "name": "part", "fields": [ { "name": "size", "type": "integer" } ] } ]
        }
        """;

    // A required text, which "null" compares with the empty one.
    private const string Note = """
        { "collections": [ { "name": "note", "fields": [
          { "name": "title", "type": "text", "required": true, "indexed": true },
          { "name": "rank", "type": "integer", "indexed": true }
        ] } ] }
        """;

    private readonly RoundTrips _trips = new();
    private readonly Interruption _interruption = new();
    private readonly RuntimeSchemaDatabase _database;

    public EntryIndexTests() => _database = new(cms => cms.Services.ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(_trips, _interruption)));

    public void Dispose() => _database.Dispose();

    private EntryIndexes Indexes => _database.Database.Database.Services.GetRequiredService<EntryIndexes>();

    private List<string> IndexRows(Guid id) => _database.Database.Read(context => context.Set<EntryIndexRow>().AsNoTracking().Where(row => row.DocumentId == id).ToList())
        .Select(row => $"{(row.State == ContentState.Draft ? "draft" : "published")} {row.Locale} {NameOf(row.Field)} {row.HasValue} {row.TextValue ?? row.NumberValue?.ToString(System.Globalization.CultureInfo.InvariantCulture)}")
        .Order(StringComparer.Ordinal).ToList();

    private List<string> UniqueRows(Guid id) => _database.Database.Read(context => context.Set<EntryUniqueRow>().AsNoTracking().Where(row => row.DocumentId == id).ToList())
        .Select(row => $"{row.Locale} {NameOf(row.Field)} {row.Value}").Order(StringComparer.Ordinal).ToList();

    private string NameOf(string path) => string.Join('.', path.Split('.').Select(id =>
        _database.InForce.ContentTypes.Concat(_database.InForce.Components).SelectMany(type => type.Fields).FirstOrDefault(field => field.Id == id)?.Name ?? id));

    private async Task<Guid> AddAsync(string json, string type = "item") => ServiceDatabase.IdOf(await _database.CreateAsync(type, json));

    private async Task<List<Guid>> FindAsync(string query, string type = "item") =>
        [.. (await _database.ContentAsync(content => content.QueryAsync(type, BracketQueryParser.Parse(query), Token))).Items.Select(ServiceDatabase.IdOf)];

    private bool GoesByIndex(string field, string type = "item")
    {
        var model = _database.InForce;
        var owner = model.FindContentType(type)!;
        return Indexes.Current.Holds(owner, IndexedFields.Find(model, owner, FieldStorage.ByPath(model, owner)[field])?.IndexForm);
    }

    // The look of the unique check into the data of the published and the draft rows.
    private const string OfTheCheck = @"\bcms__entry\b.*document_id[""\]]? <>";

    private const string OfAPage = @"\bcms__entry\b.*ORDER BY";

    private Task<RuntimeSchemaResult> Mark(string type, string field, string property, bool value = true) => _database.ChangeAsync(type, one => Field(one, field)[property] = value);

    [Fact]
    public async Task EveryWriteKeepsTheRowsInStepWithTheEntry()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "title": "One", "code": "c1" }""");
        string[] draft = ["draft  code 1 c1", "draft  rank 0 0", "draft en title 1 One"];
        IndexRows(id).ShouldBe(draft);
        UniqueRows(id).ShouldBeEmpty();

        await _database.PublishAsync("item", id);
        string[] published = ["published  code 1 c1", "published  rank 0 0", "published en title 1 One"];
        IndexRows(id).ShouldBe([.. draft, .. published]);
        UniqueRows(id).ShouldBe([" code c1"]);

        await _database.PatchAsync("item", id, """{ "title": "Two", "code": "c2", "rank": 7 }""");
        IndexRows(id).ShouldBe(["draft  code 1 c2", "draft  rank 1 7", "draft en title 1 Two", .. published]);
        UniqueRows(id).ShouldBe([" code c1"]);

        await _database.ContentAsync(content => content.DiscardDraftAsync("item", id, cancellationToken: Token));
        IndexRows(id).ShouldBe([.. draft, .. published]);

        await _database.ContentAsync(content => content.PatchAsync("item", id, new() { ["title"] = "Un" }, 0, Token), "fr");
        IndexRows(id).ShouldBe(["draft  code 1 c1", "draft  rank 0 0", "draft en title 1 One", "draft fr title 1 Un", .. published]);

        await _database.ContentAsync(async content =>
        {
            await content.DeleteAsync("item", id, cancellationToken: Token);
            return true;
        });
        UniqueRows(id).ShouldBe([" code c1"]);
        await _database.ContentAsync(content => content.RestoreAsync("item", id, cancellationToken: Token));
        IndexRows(id).Count.ShouldBeGreaterThanOrEqualTo(4);

        await _database.ContentAsync(async content =>
        {
            await content.UnpublishAsync("item", id, cancellationToken: Token);
            return true;
        });
        IndexRows(id).ShouldBe(["draft  code 1 c1", "draft  rank 0 0", "draft en title 1 One", "draft fr title 1 Un"]);
        UniqueRows(id).ShouldBeEmpty();

        await _database.PublishAsync("item", id);
        await _database.ContentAsync(async content =>
        {
            await content.DeleteAsync("item", id, cancellationToken: Token);
            await content.PurgeAsync("item", id, Token);
            return true;
        });
        IndexRows(id).ShouldBeEmpty();
        UniqueRows(id).ShouldBeEmpty();
    }

    [Fact]
    public async Task ATypeWithNothingToIndexHasNoRows()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "code": "c1" }""", "bare");
        await _database.PublishAsync("bare", id);

        IndexRows(id).ShouldBeEmpty();
        UniqueRows(id).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIndexIsFilledByAJobAndUsedOnlyWhenItIsWhole()
    {
        await _database.ApplyAsync(Item);
        var first = await AddAsync("""{ "code": "a", "part": { "size": 3 } }""", "bare");
        var second = await AddAsync("""{ "code": "b", "part": { "size": 5 } }""", "bare");
        await _database.PublishAsync("bare", first);

        await Mark("part", "size", "indexed");
        (await _database.ReadAsync()).Building.ShouldBe([_database.IdOf("part", "size")]);
        GoesByIndex("part.size", "bare").ShouldBeFalse();
        IndexRows(first).ShouldBeEmpty();

        // While it is filled a save writes the rows of its entry, and a query reads data.
        var third = await AddAsync("""{ "code": "c", "part": { "size": 9 } }""", "bare");
        IndexRows(third).ShouldBe(["draft  part.size 1 9"]);
        (await FindAsync("filter[part.size][gte]=5&sort=-part.size&status=draft", "bare")).ShouldBe([third, second]);

        await _database.RunJobsAsync();
        (await _database.ReadAsync()).Building.ShouldBeEmpty();
        GoesByIndex("part.size", "bare").ShouldBeTrue();
        IndexRows(first).ShouldBe(["draft  part.size 1 3", "published  part.size 1 3"]);
        (await FindAsync("filter[part.size][gte]=5&sort=-part.size&status=draft", "bare")).ShouldBe([third, second]);

        await Mark("part", "size", "indexed", value: false);
        GoesByIndex("part.size", "bare").ShouldBeFalse();
        (await FindAsync("filter[part.size][gte]=5&sort=-part.size&status=draft", "bare")).ShouldBe([third, second]);
        await _database.RunJobsAsync();
        IndexRows(first).ShouldBeEmpty();
        IndexRows(third).ShouldBeEmpty();
    }

    // As another instance does until its timer fires, which knows neither the new model nor that the rows are kept no more.
    [Theory]
    [InlineData("indexed", false)]
    [InlineData("retired", true)]
    public async Task AnInstanceThatHasNotFollowedYetFindsWhatIsWrittenWithoutTheIndex(string property, bool value)
    {
        await _database.ApplyAsync(Item);
        var first = await AddAsync("""{ "rank": 1 }""");
        var (model, state) = (_database.InForce, Indexes.Current);
        await Mark("item", "rank", property, value);
        var second = await AddAsync("""{ "title": "Two" }""");
        IndexRows(second).ShouldNotContain(row => row.Contains(" rank ", StringComparison.Ordinal));

        Indexes.Use(state);
        async Task<List<Guid>> Find(string query) => [.. (await _database.AsSystemAsync(services =>
        {
            services.GetRequiredService<ScopeSchema>().Use(model);
            return services.GetRequiredService<IContentService>().QueryAsync("item", BracketQueryParser.Parse(query + "&status=draft"), Token);
        })).Items.Select(ServiceDatabase.IdOf)];

        (await Find("sort=rank")).ShouldBe([second, first]);
        (await Find("filter[rank][null]=true")).ShouldBe([second]);
        (await Find("filter[rank][ne]=5")).ShouldBe([first, second], ignoreOrder: true);
        (await _database.AsSystemAsync(services =>
        {
            services.GetRequiredService<ScopeSchema>().Use(model);
            return services.GetRequiredService<IContentService>().CountAsync("item", new CountOptions { Status = QueryStatus.Draft, Filter = new FieldFilter("rank", FilterOperator.IsNull, null) }, Token);
        })).ShouldBe(1);
    }

    // The rule of a target is compiled while the page is read, whose own query goes by no index row.
    [Theory]
    [InlineData("not secret")]
    [InlineData("public")]
    public async Task AnInstanceThatHasNotFollowedYetHidesATargetByItsRowRule(string rule)
    {
        using var database = new RuntimeSchemaDatabase(cms => cms.Authorization
            .AddRowRule<ItemRow>("not secret", ctx => item => item.Secret != true)
            .AddRowRule<ItemRow>("public", ctx => item => item.Secret == false));
        await database.ApplyAsync("""
            { "collections": [
              { "name": "item", "fields": [ { "name": "title", "type": "text" }, { "name": "secret", "type": "boolean", "indexed": true } ] },
              { "name": "page", "fields": [ { "name": "item", "type": "relation", "target": "item" } ] }
            ] }
            """);

        async Task<(Guid Page, Guid Item)> Pair(bool secret)
        {
            var item = ServiceDatabase.IdOf(await database.CreateAsync("item", $$"""{ "title": "Text", "secret": {{(secret ? "true" : "false")}} }"""));
            await database.PublishAsync("item", item);
            var page = ServiceDatabase.IdOf(await database.ContentAsync(content => content.CreateAsync("page", new() { ["item"] = item }, Token)));
            await database.PublishAsync("page", page);
            return (page, item);
        }

        var shown = await Pair(secret: false);
        var changed = await Pair(secret: false);
        var indexes = database.Database.Database.Services.GetRequiredService<EntryIndexes>();
        var (model, state) = (database.InForce, indexes.Current);
        await database.ChangeAsync("item", one => Field(one, "secret")["indexed"] = false);
        var added = await Pair(secret: true);
        await database.PatchAsync("item", changed.Item, """{ "secret": true }""");
        await database.PublishAsync("item", changed.Item);
        indexes.Use(state);

        var role = database.Database.Database.AddRoleForTest("Reader", ("content.page.read", null), ("content.item.read", new PermissionConstraints { RowRule = rule }));
        async Task ShouldHide(params string[] populate)
        {
            var query = new ContentQuery { Status = QueryStatus.Published, Populate = populate };
            var pages = (await database.Database.AsAsync(ServiceDatabase.WithRole(role), services =>
            {
                services.GetRequiredService<ScopeSchema>().Use(model);
                return services.GetRequiredService<IContentService>().QueryAsync("page", query, Token);
            })).Items.ToDictionary(ServiceDatabase.IdOf, page => page["item"] as ContentDocument);

            pages.Count.ShouldBe(3);
            pages[shown.Page].ShouldNotBeNull().ContainsKey("title").ShouldBe(populate.Length > 0);
            pages[added.Page].ShouldBeNull();
            pages[changed.Page].ShouldBeNull();
        }

        await ShouldHide();
        await ShouldHide("item");
    }

    // An instance whose build has no such rule can retire the field all the same. This one then keeps the model it has.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATargetStaysHiddenWhenTheFieldOfItsRowRuleIsRetired(bool indexed)
    {
        using var database = new RuntimeSchemaDatabase(cms => cms.Authorization.AddRowRule<ItemRow>("public", ctx => item => item.Secret == false));
        await database.ApplyAsync($$"""
            { "collections": [
              { "name": "item", "fields": [ { "name": "title", "type": "text" }, { "name": "secret", "type": "boolean", "indexed": {{(indexed ? "true" : "false")}} } ] },
              { "name": "page", "fields": [ { "name": "item", "type": "relation", "target": "item" } ] }
            ] }
            """);
        Dictionary<bool, Guid> pages = [];
        foreach (var secret in new[] { true, false })
        {
            var item = ServiceDatabase.IdOf(await database.ContentAsync(content => content.CreateAsync("item", new() { ["title"] = "Text", ["secret"] = secret }, Token)));
            await database.PublishAsync("item", item);
            pages[secret] = ServiceDatabase.IdOf(await database.ContentAsync(content => content.CreateAsync("page", new() { ["item"] = item }, Token)));
            await database.PublishAsync("page", pages[secret]);
        }

        var role = database.Database.Database.AddRoleForTest("Reader", ("content.page.read", null), ("content.item.read", new PermissionConstraints { RowRule = "public" }));
        async Task ShouldHide()
        {
            foreach (var populate in new string[][] { [], ["item"] })
            {
                var found = (await database.Database.QueryAsync(ServiceDatabase.WithRole(role), new ContentQuery { Status = QueryStatus.Published, Populate = populate }, "page")).Items.ToDictionary(ServiceDatabase.IdOf, page => page["item"]);
                found[pages[true]].ShouldBeNull();
                found[pages[false]].ShouldNotBeNull();
            }
        }

        await RefusedAsync(() => database.RetireFieldAsync("item", "secret"), AuthorizationErrorCodes.InvalidRowRule);
        await ShouldHide();

        var retired = await database.ChangedAsync("item", one => Field(one, "secret")["retired"] = true);
        await using (var other = database.Database.Database.NewInstance(ServiceDatabase.Schema))
        {
            await other.GetRequiredService<RuntimeSchemaKeeper>().BeginAsync(Token);
            await ServiceDatabase.AsAsync<object?>(other.CreateScope(), Principal.System, async services =>
            {
                var schema = services.GetRequiredService<IRuntimeSchema>();
                await schema.ApplyAsync(retired, (await schema.ReadAsync(Token)).Version, cancellationToken: Token);
                return null;
            }, "en", null, Origin.Job);
        }

        await database.Database.Database.Services.GetRequiredService<RuntimeSchemaKeeper>().RefreshAsync(Token);
        database.InForce.FindContentType("item")!.FindField("secret").ShouldNotBeNull();
        await ShouldHide();
    }

    [FluentCMS.Schema.Collection("item")]
    private sealed class ItemRow : ContentItem
    {
        public bool? Secret { get; set; }
    }

    [Fact]
    public async Task AnInstanceThatHasNotFollowedYetRefusesAValueWrittenWithoutTheIndex()
    {
        await _database.ApplyAsync(Item);
        var (model, state) = (_database.InForce, Indexes.Current);
        await Mark("item", "code", "unique", false);
        IndexRows(await AddAsync("""{ "code": "same" }""")).ShouldNotContain(row => row.Contains(" code ", StringComparison.Ordinal));
        await Mark("item", "code", "unique");

        Indexes.Use(state);
        (await Should.ThrowAsync<ValidationException>(() => _database.AsSystemAsync(services =>
        {
            services.GetRequiredService<ScopeSchema>().Use(model);
            return services.GetRequiredService<IContentService>().CreateAsync("item", new() { ["code"] = "same" }, Token);
        }))).Errors.ShouldHaveSingleItem().Code.ShouldBe(ValidationErrorCodes.NotUnique);
    }

    [Fact]
    public async Task AFieldOfANewTypeIsIndexedFromTheStart()
    {
        var state = (await _database.ApplyAsync(Item)).State;

        state.Building.ShouldBeEmpty();
        GoesByIndex("title").ShouldBeTrue();
        _database.Waiting().ShouldBeEmpty();
    }

    [Fact]
    public async Task AJobThatStopsHandsTheRestToTheNext()
    {
        using var database = new RuntimeSchemaDatabase(pass: TimeSpan.Zero);
        await database.ApplyAsync(Item);
        for (var i = 0; i < 5; i++)
        {
            await database.CreateAsync("bare", $$"""{ "code": "c{{i}}" }""");
        }

        await database.ChangeAsync("bare", one => Field(one, "code")["indexed"] = true);
        (await database.RunJobsAsync()).ShouldBeGreaterThan(2);

        (await database.ReadAsync()).Building.ShouldBeEmpty();
        database.Database.Read(context => context.Set<EntryIndexRow>().Count()).ShouldBe(5);
    }

    [Fact]
    public async Task AJobOfAnEarlierChangeDoesNotEndALaterOne()
    {
        await _database.ApplyAsync(Item);
        await AddAsync("""{ "code": "a" }""", "bare");
        await Mark("bare", "code", "indexed");
        await Mark("bare", "code", "indexed", value: false);
        await Mark("bare", "code", "indexed");

        foreach (var job in _database.Waiting().OrderBy(job => job.Id).SkipLast(1))
        {
            await _database.RunOneAsync(job);
        }

        GoesByIndex("code", "bare").ShouldBeFalse();
        await _database.RunJobsAsync();
        GoesByIndex("code", "bare").ShouldBeTrue();
    }

    [Fact]
    public async Task ALostJobIsMadeAgainByTheNextChange()
    {
        await _database.ApplyAsync(Item);
        await AddAsync("""{ "code": "a" }""", "bare");
        await Mark("bare", "code", "indexed");
        _database.LoseJob(_database.Waiting().ShouldHaveSingleItem().Id);

        await Mark("item", "plain", "indexed");
        await _database.RunJobsAsync();

        GoesByIndex("code", "bare").ShouldBeTrue();
        (await _database.ReadAsync()).Building.ShouldBeEmpty();
    }

    [Fact]
    public async Task SavingTheSameDefinitionsStartsAFillThatFailedAgain()
    {
        await _database.ApplyAsync(Item);
        await AddAsync("""{ "code": "a" }""", "bare");
        await Mark("bare", "code", "indexed");
        var job = _database.Waiting().ShouldHaveSingleItem().Id;
        var state = await _database.ReadAsync();

        // One that waits is left as it is.
        (await _database.ApplyAsync(state.Definitions)).State.ShouldBe(state);
        _database.Waiting().ShouldHaveSingleItem().Id.ShouldBe(job);

        _database.Database.Read(context => context.Set<Job>().Where(row => row.Id == job).ExecuteUpdate(set => set.SetProperty(row => row.Status, JobStatus.DeadLettered)));
        (await _database.ReadAsync()).Building.ShouldNotBeEmpty();
        (await _database.ApplyAsync(state.Definitions)).State.Version.ShouldBe(state.Version);
        _database.Waiting().Count.ShouldBe(2);
        _database.LoseJob(job);
        await _database.RunJobsAsync();

        GoesByIndex("code", "bare").ShouldBeTrue();
        (await _database.ReadAsync()).Building.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARetiredFieldHasNoRowsAndARestoredOneHasThemAgain()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "title": "One", "rank": 4 }""");
        await _database.RetireFieldAsync("item", "rank");
        await _database.RunJobsAsync();
        IndexRows(id).ShouldBe(["draft  code 0 ", "draft en title 1 One"]);

        await _database.RetireFieldAsync("item", "rank", retired: false);
        GoesByIndex("rank").ShouldBeFalse();
        (await FindAsync("filter[rank][eq]=4&status=draft")).ShouldBe([id]);
        await _database.RunJobsAsync();
        GoesByIndex("rank").ShouldBeTrue();
        (await FindAsync("filter[rank][eq]=4&status=draft")).ShouldBe([id]);
    }

    [Fact]
    public async Task AUniqueValueIsHeldForEntriesWrittenBeforeTheFieldWasUnique()
    {
        await _database.ApplyAsync(Item);
        var held = await AddAsync("""{ "code": "a" }""", "bare");
        await _database.PublishAsync("bare", held);
        await Mark("bare", "code", "unique");

        await ShouldClashAsync(() => _database.CreateAsync("bare", """{ "code": "a" }"""), "Another entry");
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code a"]);
        await ShouldClashAsync(() => _database.CreateAsync("bare", """{ "code": "a" }"""), "Another entry");

        // Not unique, changed, and unique again before a job ran: the row that is left holds nothing.
        await Mark("bare", "code", "unique", value: false);
        await _database.PatchAsync("bare", held, """{ "code": "b" }""");
        await _database.PublishAsync("bare", held);
        await Mark("bare", "code", "unique");
        var other = await AddAsync("""{ "code": "a" }""", "bare");
        await _database.PublishAsync("bare", other);
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code b"]);
        UniqueRows(other).ShouldBe([" code a"]);
    }

    // Many spaces are held by their hash, and as an empty text on SQL Server, which takes them for one.
    [Fact]
    public async Task ARowLeftOfManySpacesHoldsNothing()
    {
        await _database.ApplyAsync(Item);
        var spaces = new string(' ', 500);
        var ofSpaces = " code " + IndexedValues.Unique(spaces, TestProvider.IsSqlServer);
        await Mark("bare", "code", "unique");
        await _database.RunJobsAsync();
        var held = await AddAsync($$"""{ "code": "{{spaces}}" }""", "bare");
        await _database.PublishAsync("bare", held);

        await Mark("bare", "code", "unique", value: false);
        await _database.PatchAsync("bare", held, """{ "code": "b" }""");
        await _database.PublishAsync("bare", held);
        UniqueRows(held).ShouldBe([ofSpaces]);
        await Mark("bare", "code", "unique");

        var other = await AddAsync($$"""{ "code": "{{spaces}}" }""", "bare");
        await _database.PublishAsync("bare", other);
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code b"]);
        UniqueRows(other).ShouldBe([ofSpaces]);
    }

    private static async Task ShouldClashAsync(Func<Task> write, string message)
    {
        var error = (await Should.ThrowAsync<ValidationException>(write)).Errors.ShouldHaveSingleItem();
        error.Code.ShouldBe(ValidationErrorCodes.NotUnique);
        error.Message.ShouldStartWith(message);
    }

    [Fact]
    public async Task ARefusalSaysThatTheTrashHoldsTheValue()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "code": "a" }""");
        await _database.ContentAsync(async content =>
        {
            await content.DeleteAsync("item", id, cancellationToken: Token);
            return true;
        });

        await ShouldClashAsync(() => _database.CreateAsync("item", """{ "code": "a" }"""), "An entry in the trash");
    }

    [Fact]
    public async Task LongUniqueValuesAreToldApartByAllOfTheirText()
    {
        await _database.ApplyAsync(Item);
        var start = new string('x', 600);
        var first = await AddAsync($$"""{ "code": "{{start}}a" }""");
        await _database.PublishAsync("item", first);

        var second = await AddAsync($$"""{ "code": "{{start}}b" }""");
        await _database.PublishAsync("item", second);
        await ShouldClashAsync(() => _database.CreateAsync("item", $$"""{ "code": "{{start}}a" }"""), "Another entry");
        UniqueRows(first).ShouldHaveSingleItem().Length.ShouldBe(" code ".Length + EntryUniqueRow.ValueLength);
    }

    [Fact]
    public async Task OfTwoEntriesPublishedAtOnceWithOneValueOneIsRefused()
    {
        await _database.ApplyAsync(Item);
        List<Guid> ids = [];
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await AddAsync($$"""{ "code": "c{{i}}" }"""));
        }

        SetDrafts(ids, "same");

        await ShouldPublishOneAsync(ids);
        ids.SelectMany(UniqueRows).ShouldBe([" code same"]);
    }

    // Gives an entry its value in the transaction that publishes it, so that no other publish sees it in a draft, and holds the
    // first transaction open after its writes until the second has made its check, and comes to the delete behind it. On SQLite
    // the second waits for the first in its BEGIN, so there the first is held until that.
    private sealed class SlowSameCode : DbCommandInterceptor, IDbTransactionInterceptor, IBeforePublishHook<ContentDocument>, IEntryChangeStager
    {
        private readonly TaskCompletionSource _met = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsOn { get; set; }

        public string Code { get; set; } = "same";

        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask BeforePublishAsync(HookContext<ContentDocument> context, CancellationToken cancellationToken)
        {
            context.Entry["code"] = Code;
            return ValueTask.CompletedTask;
        }

        public async ValueTask StageAsync(DbContext context, IReadOnlyList<EntryChange> changes, CancellationToken cancellationToken)
        {
            if (IsOn && Written.TrySetResult())
            {
                await _met.Task.WaitAsync(RowLocks.Limit, cancellationToken);
            }
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            MeetIf(TestProvider.IsDeleteFrom(command.CommandText, "cms__entry_unique"));
            return ValueTask.FromResult(result);
        }

        public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            MeetIf(TestProvider.IsSqlite);
            return ValueTask.FromResult(result);
        }

        private void MeetIf(bool isThere)
        {
            if (isThere && Written.Task.IsCompleted)
            {
                _met.TrySetResult();
            }
        }
    }

    // The row that is left names an entry that publishes the value again at that moment, so the row it writes is no stale one.
    [Fact]
    public async Task ARowThatIsLeftFromBeforeIsNotTakenForTheOneThatAPublishHasJustWritten()
    {
        var slow = new SlowSameCode();
        using var database = new RuntimeSchemaDatabase(cms => cms.Services
            .AddSingleton<IBeforePublishHook<ContentDocument>>(slow)
            .AddSingleton<IEntryChangeStager>(slow)
            .ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(slow)));
        await database.ApplyAsync(Item);
        var first = ServiceDatabase.IdOf(await database.CreateAsync("bare", """{ "code": "a" }"""));
        var second = ServiceDatabase.IdOf(await database.CreateAsync("bare", """{ "code": "b" }"""));
        await database.ChangeAsync("bare", one => Field(one, "code")["unique"] = true);
        database.Database.Read(context =>
        {
            context.Add(new EntryUniqueRow { DocumentId = first, Locale = "", Field = database.IdOf("bare", "code"), Type = "bare", SiteId = ServiceDatabase.SiteA.Value, Value = "same" });
            return context.SaveChanges();
        });

        slow.IsOn = true;
        var publishing = Task.Run(() => database.PublishAsync("bare", first), Token);
        await Task.WhenAny(slow.Written.Task, publishing);
        slow.Written.Task.IsCompleted.ShouldBeTrue();
        await ShouldClashAsync(() => database.PublishAsync("bare", second), "Another entry");
        await publishing;

        database.Database.Read(context => context.Set<EntryUniqueRow>().AsNoTracking().Single(row => row.Value == "same").DocumentId).ShouldBe(first);
    }

    // Neither publish sees the value of the other when it checks its own, so only the unique row can refuse the second.
    [Theory]
    [InlineData(0, 500)]
    [InlineData(500, 0)]
    [InlineData(500, 501)]
    [InlineData(3, 500)]
    public async Task OfTwoTextsPublishedAtOnceThatDifferBySpacesAtTheEndOneIsRefusedWhereTheyAreEqual(int first, int second)
    {
        var slow = new SlowSameCode { Code = "same" + new string(' ', first) };
        using var database = new RuntimeSchemaDatabase(cms => cms.Services
            .AddSingleton<IBeforePublishHook<ContentDocument>>(slow)
            .AddSingleton<IEntryChangeStager>(slow)
            .ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(slow))
            .Configure<ContentWriteOptions>(options => options.LockTimeout = TimeSpan.FromMinutes(1)));
        await database.ApplyAsync(Item);
        List<Guid> ids = [];
        foreach (var code in new[] { "a", "b" })
        {
            ids.Add(ServiceDatabase.IdOf(await database.CreateAsync("item", $$"""{ "code": "{{code}}" }""")));
        }

        slow.IsOn = true;
        var publishing = Task.Run(() => database.PublishAsync("item", ids[0]), Token);
        await Task.WhenAny(slow.Written.Task, publishing);
        slow.Written.Task.IsCompleted.ShouldBeTrue();
        slow.Code = "same" + new string(' ', second);
        if (TestProvider.IsSqlServer)
        {
            await ShouldClashAsync(() => database.PublishAsync("item", ids[1]), "Another entry");
        }
        else
        {
            await database.PublishAsync("item", ids[1]);
        }

        await publishing;
        database.Database.Read(context => context.Set<EntryUniqueRow>().Count()).ShouldBe(TestProvider.IsSqlServer ? 1 : 2);
    }

    // As a build before wrote it, with the hash of the spaces too.
    [SqlServerFact("SQL Server's comparison of texts")]
    public async Task ARowThatHoldsSpacesAtTheEndIsBroughtInLineByTheNextFill()
    {
        await _database.ApplyAsync(Item);
        var spaced = "a" + new string(' ', 500);
        var held = await AddAsync($$"""{ "code": "{{spaced}}" }""", "bare");
        await _database.PublishAsync("bare", held);
        await Mark("bare", "code", "unique");
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code a"]);
        var before = IndexedValues.Unique(spaced, ignoresTrailingSpaces: false);
        _database.Database.Read(context => context.Set<EntryUniqueRow>().Where(row => row.DocumentId == held).ExecuteUpdate(set => set.SetProperty(row => row.Value, before)));

        await ShouldClashAsync(() => _database.CreateAsync("bare", """{ "code": "a" }"""), "Another entry");

        await Mark("bare", "code", "required");
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code a"]);
    }

    // For a field of at most 4,000 characters a query on SQL Server reads none from data that has more.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATextFromBeforeAShorterMaximumLengthIsFound(bool isPublished)
    {
        Assert.SkipUnless(TestProvider.IsSqlServer, TestProvider.SqlServerOnlyReason("SQL Server's comparison of texts"));
        await _database.ApplyAsync(Item);
        var held = await AddAsync($$"""{ "code": "a{{new string(' ', 5000)}}" }""");
        if (isPublished)
        {
            await _database.PublishAsync("item", held);
        }

        await _database.ChangeAsync("item", one => Field(one, "code")["maxLength"] = 100);

        await ShouldClashAsync(() => _database.CreateAsync("item", """{ "code": "a" }"""), "Another entry");
    }

    // The same while the unique rows are being filled: before the fill is at the entry, and after it wrote the row.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ATextFromBeforeAShorterMaximumLengthIsFoundWhileTheUniqueRowsAreFilled(bool isIndexed, bool isFilled)
    {
        Assert.SkipUnless(TestProvider.IsSqlServer, TestProvider.SqlServerOnlyReason("SQL Server's comparison of texts"));
        await _database.ApplyAsync(Item);
        var held = await AddAsync($$"""{ "code": "a{{new string(' ', 5000)}}" }""", "bare");
        await _database.PublishAsync("bare", held);
        var other = await AddAsync("""{ "code": "b" }""", "bare");
        if (isIndexed)
        {
            await Mark("bare", "code", "indexed");
            await _database.RunJobsAsync();
        }

        await _database.ChangeAsync("bare", one => (Field(one, "code")["maxLength"], Field(one, "code")["unique"]) = (100, true));
        GoesByIndex("code", "bare").ShouldBe(isIndexed);
        SetDrafts([other], "a", "bare");
        if (isFilled)
        {
            await _database.RunOneAsync(_database.Waiting().ShouldHaveSingleItem());
            UniqueRows(held).ShouldBe([" code a"]);
        }

        await ShouldClashAsync(() => _database.CreateAsync("bare", """{ "code": "a" }"""), "Another entry");
        await ShouldClashAsync(() => _database.PublishAsync("bare", other), "Another entry");
        await _database.RunJobsAsync();
        UniqueRows(held).ShouldBe([" code a"]);
        UniqueRows(other).ShouldBeEmpty();
    }

    // Each gets its value in the transaction that publishes it, so the check of neither finds the other. The second is published
    // between the check and the row of the first. SQLite has one writer, and there it waits for the first instead.
    [Fact]
    public async Task OfTwoEntriesPublishedAtOnceWhileTheUniqueRowsAreFilledOneIsRefused()
    {
        using var database = new RuntimeSchemaDatabase(cms => cms.Services
            .AddSingleton<IBeforePublishHook<ContentDocument>>(new SlowSameCode())
            .ConfigureDbContext<CmsDbContext>(options => options.AddInterceptors(_interruption)));
        await database.ApplyAsync(Item);
        var first = ServiceDatabase.IdOf(await database.CreateAsync("bare", """{ "code": "a" }"""));
        var second = ServiceDatabase.IdOf(await database.CreateAsync("bare", """{ "code": "b" }"""));
        await database.ChangeAsync("bare", one => Field(one, "code")["unique"] = true);

        Task other = Task.CompletedTask;
        _interruption.BeforeInsert("cms__entry_unique", () =>
        {
            other = Task.Run(() => database.PublishAsync("bare", second), Token);
            return TestProvider.IsSqlite ? Task.CompletedTask : other;
        });
        if (TestProvider.IsSqlite)
        {
            await database.PublishAsync("bare", first);
            await ShouldClashAsync(() => other, "Another entry");
        }
        else
        {
            await ShouldClashAsync(() => database.PublishAsync("bare", first), "Another entry");
            await other;
        }

        _interruption.IsDone.ShouldBeTrue();
        await database.RunJobsAsync();
        database.Database.Read(context => context.Set<EntryUniqueRow>().AsNoTracking().Single().DocumentId).ShouldBe(TestProvider.IsSqlite ? first : second);
    }

    // The value is there from before the field was unique. Its row is written after a publish has looked for rows and before it
    // looks for the value.
    [Fact]
    public async Task APublishFindsTheValueWhoseRowIsFilledAtThatMoment()
    {
        await _database.ApplyAsync(Item);
        var (held, other) = await AddTwoAsync();
        SetDrafts([held], "a", "bare");
        await _database.PublishAsync("bare", held);
        await Mark("bare", "code", "unique");
        SetDrafts([other], "a", "bare");

        Task fill = Task.CompletedTask;
        _interruption.Before(1, () => FillUntilItHoldsAsync(held, running => fill = running), OfTheCheck);
        await ShouldClashAsync(() => _database.PublishAsync("bare", other), "Another entry");
        _interruption.IsDone.ShouldBeTrue();
        await fill;

        UniqueRows(held).ShouldBe([" code a"]);
        UniqueRows(other).ShouldBeEmpty();
        await _database.RunJobsAsync();
        (await _database.ReadAsync()).Building.ShouldBeEmpty();
    }

    // A publish that began before the change writes no row, and the fill writes it, both after another publish has made its check.
    [Fact]
    public async Task ARowThatTheFillWritesBehindTheCheckRefusesThePublish()
    {
        Assert.SkipWhen(TestProvider.IsSqlite, TestProvider.ServerOnlyReason("two writers at once"));
        await _database.ApplyAsync(Item);
        var (before, after) = await AddTwoAsync();
        var model = _database.InForce;
        await Mark("bare", "code", "unique");
        SetDrafts([after], "a", "bare");

        Task fill = Task.CompletedTask;
        _interruption.BeforeInsert("cms__entry_unique", async () =>
        {
            SetDrafts([before], "a", "bare");
            await PublishByAsync(model, before);
            UniqueRows(before).ShouldBeEmpty();
            await FillUntilItHoldsAsync(before, running => fill = running);
        });
        await ShouldClashAsync(() => _database.PublishAsync("bare", after), "Another entry");
        _interruption.IsDone.ShouldBeTrue();
        await fill;

        UniqueRows(before).ShouldBe([" code a"]);
        UniqueRows(after).ShouldBeEmpty();
    }

    // A request that began before the change, or an instance that has not followed it yet, checks nothing and writes no row.
    [Fact]
    public async Task OfTwoEntriesThatShareAValueByTheModelOfBeforeTheFillKeepsOneRow()
    {
        await _database.ApplyAsync(Item);
        var (before, after) = await AddTwoAsync();
        var model = _database.InForce;
        await Mark("bare", "code", "unique");
        SetDrafts([after], "a", "bare");
        await _database.PublishAsync("bare", after);
        SetDrafts([before], "a", "bare");
        await PublishByAsync(model, before);

        await _database.RunJobsAsync();
        (await _database.ReadAsync()).Building.ShouldBeEmpty();
        UniqueRows(before).ShouldBeEmpty();
        UniqueRows(after).ShouldBe([" code a"]);
        foreach (var id in new[] { before, after })
        {
            await ShouldClashAsync(() => _database.PublishAsync("bare", id), "Another entry");
        }
    }

    private Task<PublishResult<ContentDocument>> PublishByAsync(SchemaModel model, Guid id) => _database.AsSystemAsync(services =>
    {
        services.GetRequiredService<ScopeSchema>().Use(model);
        return services.GetRequiredService<IContentService>().PublishAsync("bare", id, cancellationToken: Token);
    });

    // In the order in which a fill comes to them, which is that of the database.
    private async Task<(Guid First, Guid Second)> AddTwoAsync()
    {
        List<Guid> ids = [await AddAsync("""{ "code": "x" }""", "bare"), await AddAsync("""{ "code": "y" }""", "bare")];
        var sorted = _database.Database.Read(context => context.Documents.AsNoTracking().Where(document => ids.Contains(document.DocumentId)).OrderBy(document => document.DocumentId).Select(document => document.DocumentId).ToList());
        return (sorted[0], sorted[1]);
    }

    // The fill goes on to the entry of the publish, and waits for that.
    private async Task FillUntilItHoldsAsync(Guid id, Action<Task> started)
    {
        var fill = Task.Run(() => _database.RunOneAsync(_database.Waiting().ShouldHaveSingleItem()), Token);
        started(fill);
        while (!TestProvider.IsSqlite && !fill.IsCompleted && UniqueRows(id).Count == 0)
        {
            await Task.Yield();
        }
    }

    private const string Localized = """
        {
          "collections": [ { "name": "leaf", "localized": true, "fields": [
            { "name": "label", "type": "text", "localizable": true, "unique": true },
            { "name": "part", "type": "component", "component": "tag" }
          ] } ],
          "components": [ { "name": "tag", "fields": [ { "name": "serial", "type": "text", "unique": true }, { "name": "note", "type": "text" } ] } ]
        }
        """;

    // By the index rows, and by data as while they are filled.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AUniqueValueOfALocalizedFieldIsHeldInItsLocaleAndSite(bool byIndex)
    {
        await _database.ApplyAsync(Localized);
        if (!byIndex)
        {
            Indexes.Use(IndexState.None);
        }

        Task<ContentDocument> Label(Guid id, string locale, string label) => _database.PatchAsync("leaf", id, $$"""{ "label": "{{label}}" }""", locale);
        async Task<Guid> New(string label, string locale = "en") => ServiceDatabase.IdOf(await _database.CreateAsync("leaf", $$"""{ "label": "{{label}}" }""", locale));

        var first = await New("one");
        await _database.PublishAsync("leaf", first);
        await _database.ContentAsync(content => content.PatchAsync("leaf", first, new() { ["label"] = "un" }, 0, Token), "fr");
        await _database.PublishAsync("leaf", first, "fr");
        UniqueRows(first).ShouldBe(["en label one", "fr label un"]);

        // The value of one locale is free in another, and in another site.
        var second = await New("un");
        await _database.PublishAsync("leaf", second);
        await _database.Database.CreateAsync(ServiceDatabase.Editor, new() { ["label"] = "one" }, "leaf", site: ServiceDatabase.SiteB);
        await ShouldClashAsync(() => New("one"), "Another entry");
        await ShouldClashAsync(() => New("un", "fr"), "Another entry");
        await ShouldClashAsync(() => Label(second, "en", "one"), "Another entry");

        // Published in French alone, the entry still holds what its English draft had.
        await Label(first, "en", "two");
        await ShouldClashAsync(() => New("one"), "Another entry");
        await _database.PublishAsync("leaf", first);
        UniqueRows(first).ShouldBe(["en label two", "fr label un"]);
        await Label(second, "en", "one");
        await _database.PublishAsync("leaf", second);
        UniqueRows(second).ShouldBe(["en label one"]);
        await ShouldClashAsync(() => New("two"), "Another entry");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AUniqueValueInsideAComponentIsHeldForTheField(bool byIndex)
    {
        await _database.ApplyAsync(Localized);
        if (!byIndex)
        {
            Indexes.Use(IndexState.None);
        }

        static string Serial(string serial, string note = "") => $$"""{ "part": { "serial": "{{serial}}", "note": "{{note}}" } }""";
        var first = await AddAsync(Serial("s1"), "leaf");
        await _database.PublishAsync("leaf", first);
        UniqueRows(first).ShouldBe([" part.serial s1"]);
        await ShouldClashAsync(() => _database.CreateAsync("leaf", Serial("s1")), "Another entry");

        // A shared value is held in every locale, and an entry does not clash with itself.
        await ShouldClashAsync(() => _database.CreateAsync("leaf", Serial("s1"), "fr"), "Another entry");
        await _database.PatchAsync("leaf", first, Serial("s1", "again"));
        await _database.PublishAsync("leaf", first);

        var second = await AddAsync(Serial("s2"), "leaf");
        (await Should.ThrowAsync<ValidationException>(() => _database.PatchAsync("leaf", second, Serial("s1")))).Errors.ShouldHaveSingleItem().Path.ShouldBe("part.serial");
        await _database.PatchAsync("leaf", first, """{ "part": null }""");
        await _database.PublishAsync("leaf", first);
        UniqueRows(first).ShouldBeEmpty();
        await _database.PatchAsync("leaf", second, Serial("s1"));
        await _database.PublishAsync("leaf", second);
        UniqueRows(second).ShouldBe([" part.serial s1"]);
    }

    // Holds the first write after it is on open for two seconds, with its rows written.
    private sealed class SlowWrite : IEntryChangeStager
    {
        public bool IsOn { get; set; }

        public TaskCompletionSource Written { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask StageAsync(DbContext context, IReadOnlyList<EntryChange> changes, CancellationToken cancellationToken)
        {
            if (IsOn && Written.TrySetResult())
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    // One by an instance that has not followed the change yet writes no row of the field, so the job has to see what it wrote.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaveThatIsNotOverWhenItsEntryIsFilledIsInTheIndex(bool hasFollowed)
    {
        var slow = new SlowWrite();
        using var database = new RuntimeSchemaDatabase(cms => cms.Services.AddSingleton<IEntryChangeStager>(slow));
        await database.ApplyAsync(Item);
        var id = ServiceDatabase.IdOf(await database.CreateAsync("bare", """{ "code": "before" }"""));
        var model = database.InForce;
        await database.ChangeAsync("bare", one => Field(one, "code")["indexed"] = true);

        slow.IsOn = true;
        var saving = Task.Run(
            () => database.AsSystemAsync(services =>
            {
                services.GetRequiredService<ScopeSchema>().Use(hasFollowed ? database.InForce : model);
                return services.GetRequiredService<IContentService>().PatchAsync("bare", id, new() { ["code"] = "after" }, 1, Token);
            }),
            Token);
        await Task.WhenAny(slow.Written.Task, saving);
        slow.Written.Task.IsCompleted.ShouldBeTrue();
        await database.RunOneAsync(database.Waiting().ShouldHaveSingleItem());
        await saving;

        database.Database.Read(context => context.Set<EntryIndexRow>().AsNoTracking().Single(row => row.DocumentId == id)).TextValue.ShouldBe("after");
        await database.RunJobsAsync();
        (await database.ReadAsync()).Building.ShouldBeEmpty();
        (await database.ContentAsync(content => content.QueryAsync("bare", BracketQueryParser.Parse("filter[code][eq]=after&status=draft"), Token))).Total.ShouldBe(1);
    }

    [Fact]
    public async Task SavesAndFillsOfOneEntryAtOnceLeaveItsLastValueInTheIndex()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "code": "c0" }""", "bare");
        await Mark("bare", "code", "indexed");
        await Mark("bare", "code", "unique");
        var job = _database.Waiting().OrderBy(one => one.Id).Last();

        var saving = Task.Run(async () =>
        {
            for (var i = 1; i <= 20; i++)
            {
                await _database.PatchAsync("bare", id, $$"""{ "code": "c{{i}}" }""");
                await _database.PublishAsync("bare", id);
            }
        }, Token);
        while (!saving.IsCompleted)
        {
            await _database.RunOneAsync(job);
        }

        await saving;
        IndexRows(id).ShouldBe(["draft  code 1 c20", "published  code 1 c20"]);
        UniqueRows(id).ShouldBe([" code c20"]);
    }

    // A known limit: an instance that cannot take the new definitions writes on by its old model, and the others hold the index
    // for whole. A save on one of them brings the entry in line.
    [Fact]
    public async Task AnEntryOfAnInstanceThatRefusesTheChangeIsInTheIndexOnceItIsSavedOnAnother()
    {
        await _database.ApplyAsync(Item);
        var before = await AddAsync("""{ "code": "a" }""", "bare");
        var model = _database.InForce;
        await Mark("bare", "code", "indexed");
        await _database.RunJobsAsync();
        GoesByIndex("code", "bare").ShouldBeTrue();

        Task<ContentDocument> Old(Func<IContentService, Task<ContentDocument>> write) => _database.AsSystemAsync(services =>
        {
            services.GetRequiredService<ScopeSchema>().Use(model);
            return write(services.GetRequiredService<IContentService>());
        });
        var added = ServiceDatabase.IdOf(await Old(content => content.CreateAsync("bare", new() { ["code"] = "b" }, Token)));
        await Old(content => content.PatchAsync("bare", before, new() { ["code"] = "c" }, 1, Token));
        IndexRows(added).ShouldBeEmpty();
        IndexRows(before).ShouldBe(["draft  code 1 a"]);
        (await FindAsync("sort=code&status=draft", "bare")).ShouldBe([before]);

        await _database.PatchAsync("bare", added, """{ "part": { "size": 1 } }""");
        await _database.PatchAsync("bare", before, """{ "part": { "size": 1 } }""");
        (await FindAsync("sort=code&status=draft", "bare")).ShouldBe([added, before]);
    }

    // The row of the first keeps "a" and spaces alone, which SQL Server takes for "a".
    [Fact]
    public async Task ATextCutAfterSpacesIsNotTakenForTheShortTextBeforeThem()
    {
        await _database.ApplyAsync(Item);
        var spaced = "a" + new string(' ', 600) + "b";
        var first = await AddAsync($$"""{ "title": "{{spaced}}", "code": "{{spaced}}" }""");
        var second = await AddAsync("""{ "title": "a", "code": "a" }""");
        await _database.PublishAsync("item", second);

        GoesByIndex("title").ShouldBeTrue();
        foreach (var field in new[] { "title", "code" })
        {
            (await FindAsync($"filter[{field}][eq]=a&status=draft")).ShouldBe([second]);
            (await FindAsync($"filter[{field}][in]=a,z&status=draft")).ShouldBe([second]);
            (await FindAsync($"filter[{field}][ne]=a&status=draft")).ShouldBe([first]);
            (await FindAsync($"filter[{field}][startsWith]=a&sort={field}&status=draft")).ShouldBe([second, first]);
        }

        await ShouldClashAsync(() => _database.CreateAsync("item", """{ "code": "a" }"""), "Another entry");
    }

    // A condition on data makes SQL Server read every entry of the type.
    [SqlServerFact("SQL Server's comparison of texts")]
    public async Task OnlyACutTextThatEqualsTheOperandBringsDataIntoAComparison()
    {
        await _database.ApplyAsync(Note);
        var added = await AddAsync("""{ "title": "z", "rank": 1 }""", "note");

        async Task<bool> ReadsData(string filter)
        {
            await _trips.CountAsync(() => FindAsync($"{filter}&fields=id&status=draft", "note"));
            _trips.Sent.ShouldContain(sent => sent.Contains("cms__entry_index", StringComparison.Ordinal), filter);
            // What is asked before the query asks for a field once, however often the filter compares it.
            _trips.Sent.Where(sent => !Regex.IsMatch(sent, @"\bcms__entry\b")).ShouldAllBe(sent => Regex.Count(sent, @"FROM \[cms__entry_index\]") <= 1, filter);
            return _trips.Sent.Any(sent => sent.Contains("[data]", StringComparison.Ordinal));
        }

        string[] filters = ["filter[title][eq]=z", "filter[title][in]=y,z", "filter[title][ne]=z", "filter[title][nin]=y,z", "filter[or][0][title][eq]=z&filter[or][1][title][eq]=x&filter[or][2][rank][eq]=1"];
        foreach (var filter in filters.Append("filter[title][null]=true"))
        {
            (await ReadsData(filter)).ShouldBeFalse(filter);
        }

        // The first cut text of the field.
        var cut = await AddAsync($$"""{ "title": "a{{new string(' ', 600)}}b" }""", "note");
        foreach (var filter in filters)
        {
            (await ReadsData(filter)).ShouldBeFalse(filter);
            (await ReadsData(filter.Replace('z', 'a'))).ShouldBeTrue(filter);
        }

        (await FindAsync("filter[title][eq]=a&status=draft", "note")).ShouldBeEmpty();
        (await FindAsync("filter[title][ne]=a&sort=title&status=draft", "note")).ShouldBe([cut, added]);
        (await ReadsData("filter[title][null]=true")).ShouldBeFalse();
        await AddAsync($$"""{ "title": "{{new string(' ', 600)}}b" }""", "note");
        (await ReadsData("filter[title][null]=true")).ShouldBeTrue();
    }

    // SQL Server takes the beginning of the text saved here for the operand. Once it is saved before the query's first
    // statement, once between its count and its page.
    [Theory]
    [InlineData("filter[title][eq]=a", "a", false)]
    [InlineData("filter[title][in]=a,c", "a", false)]
    [InlineData("filter[title][ne]=a", "a", true)]
    [InlineData("filter[title][nin]=a,c", "a", true)]
    [InlineData("filter[title][null]=true", "", false)]
    [InlineData("filter[title][null]=false", "", true)]
    public async Task ACutTextSavedWhileAQueryRunsIsNotTakenForTheOperand(string filter, string start, bool matches)
    {
        await _database.ApplyAsync(Note);
        var id = await AddAsync("""{ "title": "b" }""", "note");
        Task Save(string title) => _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
        var cut = start + new string(' ', 500) + "b";
        List<Guid> expected = matches ? [id] : [];
        foreach (var hasCutText in new[] { false, true })
        {
            if (hasCutText)
            {
                // Then it is asked too whether a cut text equals the operand, and this one does not.
                var other = await AddAsync($$"""{ "title": "{{new string('x', 600)}}" }""", "note");
                expected = matches ? [id, other] : [];
            }

            foreach (var statement in new[] { 1, 2 })
            {
                _interruption.Before(statement, () => Save(cut));
                var page = await _database.ContentAsync(content => content.QueryAsync("note", BracketQueryParser.Parse($"{filter}&status=draft"), Token));

                var what = $"{hasCutText} {statement}";
                _interruption.IsDone.ShouldBeTrue(what);
                page.Items.Select(ServiceDatabase.IdOf).ShouldBe(expected, ignoreOrder: true, what);
                page.Total.ShouldBe(expected.Count, what);
                await Save("b");
            }

            _interruption.Before(1, () => Save(cut));
            var options = new CountOptions { Filter = BracketQueryParser.Parse(filter).Filter, Status = QueryStatus.Draft };
            (await _database.ContentAsync(content => content.CountAsync("note", options, Token))).ShouldBe(expected.Count);
            _interruption.IsDone.ShouldBeTrue();
            await Save("b");
        }
    }

    // More entries have the text than are asked for a cut one, so the query looks among the cut texts instead, and takes any past
    // the sixteenth for one in the way.
    [Theory]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(16, true)]
    [InlineData(16, false)]
    [InlineData(17, true)]
    public async Task ACutTextSavedWhileAQueryOfACommonTextRunsIsNotTakenForTheOperand(int cutTexts, bool equals)
    {
        await _database.ApplyAsync(Note);
        List<Guid> found = [];
        for (var i = 0; i < 20; i++)
        {
            found.Add(await AddAsync("""{ "title": "a" }""", "note"));
        }

        List<Guid> others = [];
        for (var i = 0; i <= cutTexts; i++)
        {
            others.Add(await AddAsync("""{ "title": "b" }""", "note"));
        }

        // The last in the order of SQL Server, so that a seventeenth cut text is the one it saves.
        others = [.. others.OrderBy(other => new SqlGuid(other))];
        var id = others[^1];
        foreach (var other in others[..^1])
        {
            await _database.PatchAsync("note", other, $$"""{ "title": "{{new string('x', 600)}}" }""");
        }

        Task Save(string title) => _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
        var cut = (equals ? "a" + new string(' ', 500) : new string('y', 500)) + "b";
        foreach (var statement in new[] { 1, 2 })
        {
            _interruption.Before(statement, () => Save(cut));
            var page = await _trips.CountAsync(() => _database.ContentAsync(content => content.QueryAsync("note", BracketQueryParser.Parse("filter[title][in]=a,c&sort=rank&pageSize=50&status=draft"), Token)));

            _interruption.IsDone.ShouldBeTrue();
            page.Items.Select(ServiceDatabase.IdOf).ShouldBe(found, ignoreOrder: true);
            page.Total.ShouldBe(found.Count);
            if (TestProvider.IsSqlServer)
            {
                _trips.Sent.Any(sent => Regex.IsMatch(sent, @"^SELECT.*\bcms__entry\b.* \+ N''", RegexOptions.Singleline)).ShouldBe(cutTexts <= 16);
            }

            await Save("b");
        }
    }

    // Each field has fewer cut texts than are asked for, and the two together more.
    [SqlServerFact("SQL Server's comparison of texts")]
    public async Task TheCutTextsOfEachComparedFieldAreCountedAlone()
    {
        await _database.ApplyAsync("""
            { "collections": [ { "name": "pair", "fields": [
              { "name": "left", "type": "text", "indexed": true }, { "name": "right", "type": "text", "indexed": true }
            ] } ] }
            """);
        List<Guid> found = [];
        for (var i = 0; i < 20; i++)
        {
            found.Add(await AddAsync("""{ "left": "a", "right": "b" }""", "pair"));
        }

        var cut = new string('x', 600);
        for (var i = 0; i < 10; i++)
        {
            await AddAsync($$"""{ "left": "{{cut}}", "right": "{{cut}}" }""", "pair");
        }

        var page = await _trips.CountAsync(() => FindAsync("filter[or][0][left][eq]=a&filter[or][1][right][eq]=b&pageSize=50&status=draft", "pair"));

        page.ShouldBe(found, ignoreOrder: true);
        _trips.Sent.ShouldContain(sent => Regex.IsMatch(sent, @"^SELECT.*\bcms__entry\b.* \+ N''", RegexOptions.Singleline));
    }

    // As the query above, for each way of reading a page that has statements of its own.
    [Theory]
    [InlineData("sort=title")]
    [InlineData("sort=-title")]
    [InlineData("sort=rank")]
    [InlineData("sort=title", true)]
    [InlineData("sort=-rank", true)]
    public async Task ACutTextSavedWhileAPageIsReadIsNotTakenForTheOperand(string sort, bool byCursor = false)
    {
        await _database.ApplyAsync(Note);
        for (var i = 0; i < 5; i++)
        {
            await AddAsync("""{ "title": "b", "rank": 1 }""", "note");
        }

        // Equal texts go by id, which the database orders in a way of its own. The third of five is the first of the second page
        // when its text is taken for the operand.
        var found = await FindAsync("sort=title&status=draft", "note");
        var id = found[2];
        found.Remove(id);
        for (var i = 0; i < found.Count; i++)
        {
            await _database.PatchAsync("note", found[i], $$"""{ "title": "a", "rank": {{i}} }""");
        }

        var byTitle = sort.EndsWith("title", StringComparison.Ordinal);
        if (byTitle)
        {
            // With a cut text in the field already, the order holds for the one saved below, and only the comparison can find it.
            // It comes after the others then, so the second page has room for it.
            await AddAsync($$"""{ "title": "{{new string('x', 600)}}" }""", "note");
        }

        Task Save(string title) => _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
        var expected = await FindAsync($"filter[title][eq]=a&{sort}&status=draft", "note");
        expected.ShouldBe(found, ignoreOrder: true);
        var query = BracketQueryParser.Parse($"filter[title][eq]=a&{sort}&status=draft") with { Page = new PageRequest { Size = !byCursor ? 10 : byTitle ? 3 : 2, WithTotal = false } };
        Task<PagedResult<ContentDocument>> Page(string? cursor) => _database.ContentAsync(content => content.QueryAsync("note", query with { Cursor = cursor }, Token));
        List<Guid> read = [];
        string? next = null;
        if (byCursor)
        {
            var first = await Page(null);
            read.AddRange(first.Items.Select(ServiceDatabase.IdOf));
            next = first.NextCursor.ShouldNotBeNull();
        }

        _interruption.Before(1, () => Save($"a{new string(' ', 500)}b"));
        read.AddRange((await Page(next)).Items.Select(ServiceDatabase.IdOf));

        _interruption.IsDone.ShouldBeTrue();
        read.ShouldBe(expected);
    }

    [Theory]
    [InlineData("eq")]
    [InlineData("ne")]
    public async Task ACutTextSavedWhileAListOfEveryLocaleIsReadIsNotTakenForTheOperand(string comparison)
    {
        await _database.ApplyAsync(Item);
        var found = await AddAsync("""{ "title": "a" }""");
        var id = await AddAsync("""{ "title": "b" }""");
        await _database.ContentAsync(content => content.PatchAsync("item", id, new() { ["title"] = "a" }, 0, Token), "fr");
        _interruption.Before(1, () => _database.PatchAsync("item", id, $$"""{ "title": "a{{new string(' ', 500)}}b" }"""));

        var query = BracketQueryParser.Parse($"filter[title][{comparison}]=a&locale=all&status=draft");
        var page = await _database.ContentAsync(content => content.QueryAsync("item", query, Token));

        _interruption.IsDone.ShouldBeTrue();
        page.Items.Select(ServiceDatabase.IdOf).ShouldBe([comparison == "eq" ? found : id]);
        page.Total.ShouldBe(1);
    }

    [Theory]
    [InlineData("eq")]
    [InlineData("ne")]
    public async Task ACutTextOfATargetSavedWhileAQueryRunsIsNotTakenForTheOperand(string comparison)
    {
        await _database.ApplyAsync("""
            { "collections": [
              { "name": "note", "fields": [ { "name": "title", "type": "text", "required": true, "indexed": true } ] },
              { "name": "page", "fields": [ { "name": "note", "type": "relation", "target": "note" } ] }
            ] }
            """);
        List<Guid> notes = [];
        List<Guid> pages = [];
        foreach (var title in new[] { "a", "b" })
        {
            var note = await AddAsync($$"""{ "title": "{{title}}" }""", "note");
            notes.Add(note);
            pages.Add(ServiceDatabase.IdOf(await _database.ContentAsync(content => content.CreateAsync("page", new() { ["note"] = note }, Token))));
        }

        _interruption.Before(1, () => _database.PatchAsync("note", notes[1], $$"""{ "title": "a{{new string(' ', 500)}}b" }"""));

        (await FindAsync($"filter[note.title][{comparison}]=a&status=draft", "page")).ShouldBe([pages[comparison == "eq" ? 0 : 1]]);
        _interruption.IsDone.ShouldBeTrue();
    }

    // The first text saved makes the query run again on SQL Server, and the others have one beginning in the index, and there the
    // order of their ids.
    [SqlServerFact("a query that runs again")]
    public async Task AQueryThatRunsAgainSortsTheTextsThatWereCutMeanwhileByAllOfTheirText()
    {
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength);
        List<Guid> ids = [];
        for (var i = 0; i < 3; i++)
        {
            ids.Add(await AddAsync("""{ "title": "z" }""", "note"));
        }

        ids = [.. ids.OrderBy(id => new SqlGuid(id))];
        _interruption.Before(1, async () =>
        {
            foreach (var (id, title) in ids.Zip([$"a{new string(' ', 500)}b", start + "b", start + "a"]))
            {
                await _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
            }
        });

        (await FindAsync("filter[title][ne]=a&sort=title&status=draft", "note")).ShouldBe([ids[0], ids[2], ids[1]]);
        _interruption.IsDone.ShouldBeTrue();
    }

    // With a cut text in the field SQL Server is first asked for the last entry of the page. That one then goes to the end, and the
    // entries up to its old place do not fill the page any more.
    [SqlServerFact("a page read up to its last entry")]
    public async Task APageWhoseLastEntryMovesWhileItIsReadIsReadWhole()
    {
        await _database.ApplyAsync(Note);
        var start = new string('a', EntryIndexRow.TextLength);
        List<Guid> ids = [];
        foreach (var title in new[] { start + "c", start + "b", "n", "o", "p" })
        {
            ids.Add(await AddAsync($$"""{ "title": "{{title}}" }""", "note"));
        }

        _interruption.Before(2, () => _database.PatchAsync("note", ids[2], """{ "title": "z" }"""), OfAPage);
        var page = await _database.ContentAsync(content => content.QueryAsync("note", BracketQueryParser.Parse("sort=title&status=draft&pageSize=2"), Token));

        _interruption.IsDone.ShouldBeTrue();
        page.Items.Select(ServiceDatabase.IdOf).ShouldBe([ids[1], ids[0]]);
        (await FindAsync($"sort=title&status=draft&pageSize=2&cursor={page.NextCursor.ShouldNotBeNull()}", "note")).ShouldBe([ids[3], ids[4]]);
    }

    // The index has the beginning before the pair, which comes before the other text, and data has them the other way round.
    [Theory]
    [InlineData("title")]
    [InlineData("-title")]
    public async Task ATextCutAtAPairWhileAPageIsReadUpToItsLastEntryIsSortedByAllOfIt(string sort)
    {
        Assert.SkipUnless(TestProvider.IsSqlServer, TestProvider.SqlServerOnlyReason("a page read up to its last entry"));
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength - 1);
        List<Guid> ids = [];
        foreach (var title in new[] { "a", start + "mm", "x", "y", "z" })
        {
            ids.Add(await AddAsync($$"""{ "title": "{{title}}" }""", "note"));
        }

        _interruption.Before(2, () => _database.PatchAsync("note", ids[2], $$"""{ "title": "{{start}}\uD83D\uDE00" }"""), OfAPage);
        var descending = sort.StartsWith('-');
        var page = await _database.ContentAsync(content => content.QueryAsync("note", BracketQueryParser.Parse($"sort={sort}&status=draft&pageSize={(descending ? 3 : 2)}"), Token));

        _interruption.IsDone.ShouldBeTrue();
        page.Items.Select(ServiceDatabase.IdOf).ShouldBe(descending ? [ids[4], ids[3], ids[2]] : [ids[0], ids[1]]);
        (await FindAsync($"sort={sort}&status=draft&pageSize=3&cursor={page.NextCursor.ShouldNotBeNull()}", "note")).ShouldBe(descending ? [ids[1], ids[0]] : [ids[2], ids[3], ids[4]]);
    }

    // The entry of the cursor moves between two pages. The next page goes on from the text that it had.
    [Theory]
    [InlineData(false, "b")]
    [InlineData(false, "z")]
    [InlineData(true, "b")]
    [InlineData(true, "z")]
    public async Task APageUpToItsLastEntryGoesOnFromACursorWhoseEntryHasMoved(bool descending, string moved)
    {
        Assert.SkipUnless(TestProvider.IsSqlServer, TestProvider.SqlServerOnlyReason("a page read up to its last entry"));
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength);
        List<Guid> ids = [];
        foreach (var title in new[] { "c", start + "a", start + "b", start + "c", start + "d", "x" })
        {
            ids.Add(await AddAsync($$"""{ "title": "{{title}}" }""", "note"));
        }

        if (descending)
        {
            ids.Reverse();
        }

        Task<PagedResult<ContentDocument>> Page(string? cursor) => _database.ContentAsync(content => content.QueryAsync(
            "note",
            new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("title", descending)], Page = new PageRequest { Size = 2, WithTotal = false }, Cursor = cursor },
            Token));

        var first = await Page(null);
        first.Items.Select(ServiceDatabase.IdOf).ShouldBe(ids[..2]);
        await _database.PatchAsync("note", ids[1], $$"""{ "title": "{{moved}}" }""");

        var second = await Page(first.NextCursor);
        second.Items.Select(ServiceDatabase.IdOf).ShouldBe(ids[2..4]);
        Guid[] rest = (moved, descending) switch { ("z", false) => [.. ids[4..], ids[1]], ("b", true) => [.. ids[4..], ids[1]], _ => [.. ids[4..]] };
        (await Page(second.NextCursor)).Items.Select(ServiceDatabase.IdOf).ShouldBe(rest[..2]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PagesOfARequiredTextThatIsCutAreTheSameByTheIndexAsByData(bool descending)
    {
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength);
        foreach (var (title, rank) in new[] { start + "b", start, start + "a", "a", start + "b", start + "\\t", "n", start + " ", "a" + new string(' ', 500), "", start[1..] + "l" }.Select((title, rank) => (title, rank)))
        {
            await AddAsync($$"""{ "title": "{{title}}", "rank": {{rank % 3}} }""", "note");
        }

        for (var size = 1; size <= 4; size++)
        {
            var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("title", descending)], Page = new PageRequest { Size = size } };
            var byIndex = await PagesAsync(query);
            byIndex.ShouldBe(await ByDataAsync(() => PagesAsync(query)), ignoreOrder: false, $"{size} a page");
            byIndex.Count.ShouldBe((11 + size - 1) / size);
            var filtered = query with { Filter = new FieldFilter("rank", FilterOperator.GreaterThan, 0L) };
            (await PagesAsync(filtered)).ShouldBe(await ByDataAsync(() => PagesAsync(filtered)), ignoreOrder: false, $"{size} a page of a filter");
        }

        async Task<List<string>> PagesAsync(ContentQuery query)
        {
            List<string> pages = [];
            do
            {
                var page = await _database.ContentAsync(content => content.QueryAsync("note", query, Token));
                pages.Add(string.Join(' ', page.Items.Select(ServiceDatabase.IdOf)));
                query = query with { Cursor = page.NextCursor };
            }
            while (query.Cursor is not null && pages.Count < 20);

            return pages;
        }
    }

    // The texts are saved between the look for a cut text in the field and the page, and are in the order of their ids in the index,
    // or there the one cut at a surrogate pair is before the other. Each page has one entry, so that the next goes on from it.
    [Theory]
    [InlineData("title", false)]
    [InlineData("-title", false)]
    [InlineData("title", true)]
    [InlineData("-title", true)]
    public async Task TextsThatWereCutWhileAPageIsReadAreSortedByAllOfTheirText(string sort, bool atAPair)
    {
        await _database.ApplyAsync(Note);
        for (var i = 0; i < 2; i++)
        {
            await AddAsync("""{ "title": "b" }""", "note");
        }

        var descending = sort.StartsWith('-');
        var expected = await FindAsync($"sort={sort}&status=draft", "note");
        expected.Reverse();
        var start = new string('m', EntryIndexRow.TextLength - 1);
        string[] titles = atAPair ? [start + "mm", start + "\U0001F600"] : [start + "ma", start + "mb"];
        if (descending)
        {
            Array.Reverse(titles);
        }

        if (atAPair)
        {
            // The field has a cut text before, so only a sort by data is right once there is one cut at a pair.
            var last = await AddAsync($$"""{ "title": "{{new string(descending ? 'a' : 'x', 600)}}" }""", "note");
            expected.Add(last);
        }

        _interruption.Before(1, async () =>
        {
            foreach (var (id, title) in expected.Zip(titles))
            {
                await _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
            }
        });

        var query = BracketQueryParser.Parse($"sort={sort}&status=draft") with { Page = new PageRequest { Size = 1, WithTotal = false } };
        List<Guid> read = [];
        do
        {
            var page = await _database.ContentAsync(content => content.QueryAsync("note", query, Token));
            _interruption.IsDone.ShouldBeTrue();
            read.AddRange(page.Items.Select(ServiceDatabase.IdOf));
            query = query with { Cursor = page.NextCursor };
        }
        while (query.Cursor is not null);

        read.ShouldBe(expected);
    }

    // An entry gets a text whose beginning is all that three others have. In the index its id then puts it behind the page that it
    // is on, or before the cursor of the page that it comes to, so the page that is read does not have it.
    [Theory]
    [InlineData("title", false)]
    [InlineData("-title", false)]
    [InlineData("title", true)]
    [InlineData("-title", true)]
    [InlineData("title", true, "filter[rank][eq]=1&")]
    [InlineData("-title", true, "filter[rank][eq]=1&")]
    public async Task AnEntryWhoseTextIsCutWhileItsPageIsReadIsNotLost(string sort, bool isLong, string filter = "")
    {
        await _database.ApplyAsync(Note);
        var start = isLong ? new string('m', EntryIndexRow.TextLength) : "a";
        for (var i = 0; i < 4; i++)
        {
            await AddAsync($$"""{ "title": "{{start}}", "rank": 1 }""", "note");
        }

        if (filter.Length > 0)
        {
            await AddAsync($$"""{ "title": "{{start}}", "rank": 2 }""", "note");
        }

        var descending = sort.StartsWith('-');
        var others = await FindAsync($"{filter}sort={sort}&status=draft", "note");
        var id = others[descending ? ^1 : 0];
        others.Remove(id);
        List<Guid> expected = descending ? [id, .. others] : [.. others, id];
        Task Save(string title) => _database.PatchAsync("note", id, $$"""{ "title": "{{title}}" }""");
        await Save("z");

        var query = BracketQueryParser.Parse($"{filter}sort={sort}&status=draft") with { Page = new PageRequest { Size = 2, WithTotal = false } };
        List<Guid> read = [];
        for (var page = 0; page == 0 || query.Cursor is not null; page++)
        {
            if (page == (descending ? 0 : 1))
            {
                _interruption.Before(1, () => Save(start + (isLong ? "" : new string(' ', 500)) + "b"));
            }

            var result = await _database.ContentAsync(content => content.QueryAsync("note", query, Token));
            read.AddRange(result.Items.Select(ServiceDatabase.IdOf));
            query = query with { Cursor = result.NextCursor };
        }

        _interruption.IsDone.ShouldBeTrue();
        read.ShouldBe(expected);
        (await ByDataAsync(() => FindAsync($"{filter}sort={sort}&status=draft", "note"))).ShouldBe(expected);
    }

    // The last page is empty by the index, where the entry that comes to it is before the cursor.
    [Fact]
    public async Task AnEmptyPageIsReadAgainWhenATextWasCutMeanwhile()
    {
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength);
        for (var i = 0; i < 2; i++)
        {
            await AddAsync($$"""{ "title": "{{start}}" }""", "note");
        }

        var found = await FindAsync("sort=title&status=draft", "note");
        var query = BracketQueryParser.Parse("sort=title&status=draft") with { Page = new PageRequest { Size = 1, WithTotal = false } };
        var first = await _database.ContentAsync(content => content.QueryAsync("note", query, Token));
        first.Items.Select(ServiceDatabase.IdOf).ShouldBe([found[0]]);
        await _database.ContentAsync(async content =>
        {
            await content.DeleteAsync("note", found[1], cancellationToken: Token);
            return true;
        });
        _interruption.Before(1, () => _database.PatchAsync("note", found[0], $$"""{ "title": "{{start}}b" }"""));

        var next = await _database.ContentAsync(content => content.QueryAsync("note", query with { Cursor = first.NextCursor.ShouldNotBeNull() }, Token));

        _interruption.IsDone.ShouldBeTrue();
        next.Items.Select(ServiceDatabase.IdOf).ShouldBe([found[0]]);
    }

    // Another instance takes the mark away and saves an entry without a row, after this one knew of neither.
    [Theory]
    [InlineData("sort=rank")]
    [InlineData("sort=-rank&pageSize=1")]
    [InlineData("filter[rank][null]=true")]
    [InlineData("filter[rank][ne]=5&sort=title")]
    public async Task AnEntrySavedWithoutTheIndexWhileAQueryRunsIsFound(string query)
    {
        await _database.ApplyAsync(Note);
        await AddAsync("""{ "title": "b" }""", "note");
        foreach (var statement in new[] { 1, 2 })
        {
            GoesByIndex("rank", "note").ShouldBeTrue();
            _interruption.Before(statement, async () =>
            {
                await Mark("note", "rank", "indexed", value: false);
                await AddAsync("""{ "title": "a" }""", "note");
            });

            var page = await _database.ContentAsync(content => content.QueryAsync("note", BracketQueryParser.Parse(query + "&status=draft"), Token));

            _interruption.IsDone.ShouldBeTrue();
            page.Total.ShouldBe(statement + 1);
            page.Items.Select(ServiceDatabase.IdOf).ShouldBe(await ByDataAsync(() => FindAsync(query + "&status=draft", "note")));
            await Mark("note", "rank", "indexed");
            await _database.RunJobsAsync();
        }

        _interruption.Before(1, async () =>
        {
            await Mark("note", "rank", "indexed", value: false);
            await AddAsync("""{ "title": "a" }""", "note");
        });
        var options = new CountOptions { Filter = new FieldFilter("rank", FilterOperator.IsNull, null), Status = QueryStatus.Draft };
        (await _database.ContentAsync(content => content.CountAsync("note", options, Token))).ShouldBe(4);
        _interruption.IsDone.ShouldBeTrue();
    }

    // Bulk by filter acts on what the filter finds, so data decides in each of its statements.
    [Fact]
    public async Task ABulkDeleteByFilterLeavesACutTextSavedWhileItSelects()
    {
        await _database.ApplyAsync(Note);
        var saved = await AddAsync("""{ "title": "b" }""", "note");
        var found = await AddAsync("""{ "title": "a" }""", "note");
        _interruption.Before(1, () => _database.PatchAsync("note", saved, $$"""{ "title": "a{{new string(' ', 500)}}b" }"""));

        var result = await _trips.CountAsync(() => _database.ContentAsync(content => content.BulkAsync(
            "note", new BulkRequest { Operation = BulkOperation.Delete, Filter = new FieldFilter("title", FilterOperator.Equal, "a"), Cap = 10 }, Token)));

        _interruption.IsDone.ShouldBeTrue();
        result.Items.Select(item => item.Id).ShouldBe([found]);
        (await FindAsync("status=draft", "note")).ShouldBe([saved]);
        if (TestProvider.IsSqlServer)
        {
            var comparisons = _trips.Sent.Where(sent => Regex.IsMatch(sent, @"^SELECT.*\[text_value\] = @", RegexOptions.Singleline)).ToList();
            comparisons.ShouldNotBeEmpty();
            comparisons.ShouldAllBe(sent => sent.Contains("[data]", StringComparison.Ordinal));
        }
    }

    // Does something else just before a statement that reads entries, or one that has the pattern, is sent.
    private sealed class Interruption : DbCommandInterceptor
    {
        private const string ReadsEntries = @"\bcms__entry\b";

        private Func<Task>? _work;
        private int _left;
        private Func<string, bool> _isMatch = _ => false;

        public bool IsDone => _work is null;

        public void Before(int statement, Func<Task> work, string pattern = ReadsEntries) =>
            (_left, _work, _isMatch) = (statement, work, sql => Regex.IsMatch(sql, $"^SELECT.*({pattern})", RegexOptions.Singleline));

        public void BeforeInsert(string table, Func<Task> work) => (_left, _work, _isMatch) = (1, work, sql => TestProvider.IsInsertInto(sql, table));

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await InterruptAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await InterruptAsync(command);
            return result;
        }

        private async Task InterruptAsync(DbCommand command)
        {
            if (_work is { } work && _isMatch(command.CommandText) && --_left == 0)
            {
                _work = null;
                await work();
            }
        }
    }

    [Fact]
    public async Task ThePlanOfUniqueCountsTheValuesThatASaveRefuses()
    {
        await _database.ApplyAsync(Item);
        await AddAsync("""{ "code": "a" }""", "bare");
        await AddAsync("""{ "code": "a " }""", "bare");
        await AddAsync("""{ "code": "b" }""", "bare");
        var counted = await _database.CountedAsync("bare", one => Field(one, "code")["unique"] = true);

        counted.ShouldBe(TestProvider.IsSqlServer ? 2 : 0);
        await AddAsync("""{ "code": "a" }""");
        if (TestProvider.IsSqlServer)
        {
            await ShouldClashAsync(() => _database.CreateAsync("item", """{ "code": "a " }"""), "Another entry");
        }
        else
        {
            await AddAsync("""{ "code": "a " }""");
        }
    }

    // SQL Server takes a text and the same text with spaces behind it for equal, also when the longer one is cut in its row.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATextWithSpacesBehindItIsTheSameByTheIndexAsByData(bool shortFirst)
    {
        await _database.ApplyAsync(Item);
        string[] values = ["a" + new string(' ', 500), "a", "a" + new string(' ', 500) + "b"];
        List<Guid> ids = [];
        foreach (var value in values)
        {
            ids.Add(await AddAsync($$"""{ "title": "{{value}}" }"""));
        }

        GoesByIndex("title").ShouldBeTrue();
        foreach (var filter in new[] { "[eq]=a", "[in]=a,z", "[ne]=a", "[nin]=a,z", "[startsWith]=a", $"[eq]={values[0]}" })
        {
            var byIndex = await FindAsync($"filter[title]{filter}&sort=title&status=draft");
            byIndex.ShouldBe(await ByDataAsync(() => FindAsync($"filter[title]{filter}&sort=title&status=draft")), filter);
        }

        (await FindAsync("filter[title][eq]=a&status=draft")).Order().ShouldBe(TestProvider.IsSqlServer ? [ids[0], ids[1]] : [ids[1]]);

        var (first, second) = shortFirst ? (values[1], values[0]) : (values[0], values[1]);
        await AddAsync($$"""{ "code": "{{first}}" }""");
        await AddAsync($$"""{ "code": "{{values[2]}}" }""");
        if (TestProvider.IsSqlServer)
        {
            await ShouldClashAsync(() => _database.CreateAsync("item", $$"""{ "code": "{{second}}" }"""), "Another entry");
        }
        else
        {
            await AddAsync($$"""{ "code": "{{second}}" }""");
        }

        await AddAsync($$"""{ "code": "{{values[0]}}" }""", "bare");
        await AddAsync("""{ "code": "a" }""", "bare");
        await AddAsync($$"""{ "code": "{{values[2]}}" }""", "bare");
        (await _database.CountedAsync("bare", one => Field(one, "code")["unique"] = true)).ShouldBe(TestProvider.IsSqlServer ? 2 : 0);
    }

    // The row of the long text equals the short one, until the text is changed after the first look at the rows.
    [SqlServerFact("SQL Server's comparison of texts")]
    public async Task ACutTextThatChangesDuringTheUniqueCheckRefusesNothing()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync($$"""{ "code": "a{{new string(' ', 500)}}b" }""");
        _interruption.Before(2, () => _database.PatchAsync("item", id, """{ "code": "z" }"""), @"\[text_value\] = @|\bcms__entry\b");

        await Should.NotThrowAsync(() => AddAsync("""{ "code": "a" }"""));
        _interruption.IsDone.ShouldBeTrue();
    }

    // The field was unique before, and its unique rows are not filled again yet, so the publish removes the row that is left and
    // looks once more. Before that look another draft gets a text whose row equals the short one.
    [SqlServerFact("SQL Server's comparison of texts")]
    public async Task ACutTextSavedWhileAPublishRemovesARowLeftFromBeforeRefusesNothing()
    {
        await _database.ApplyAsync(Item);
        var left = await AddAsync("""{ "code": "b" }""", "bare");
        var other = await AddAsync("""{ "code": "c" }""", "bare");
        var id = await AddAsync("""{ "code": "a" }""", "bare");
        await Mark("bare", "code", "indexed");
        await _database.RunJobsAsync();
        await Mark("bare", "code", "unique");
        GoesByIndex("code", "bare").ShouldBeTrue();
        _database.Database.Read(context =>
        {
            context.Add(new EntryUniqueRow { DocumentId = left, Locale = "", Field = _database.IdOf("bare", "code"), Type = "bare", SiteId = ServiceDatabase.SiteA.Value, Value = "a" });
            return context.SaveChanges();
        });
        _interruption.Before(2, () => _database.PatchAsync("bare", other, $$"""{ "code": "a{{new string(' ', 500)}}b" }"""), @"\[text_value\] = @");

        await Should.NotThrowAsync(() => _database.PublishAsync("bare", id));
        _interruption.IsDone.ShouldBeTrue();
        UniqueRows(left).ShouldBeEmpty();
        UniqueRows(id).ShouldBe([" code a"]);
    }

    // An empty text is no value for a draft, and SQL Server takes spaces alone for one.
    [Theory]
    [InlineData(3)]
    [InlineData(500)]
    public async Task SpacesAloneAreHeldAsThePlanCountsThem(int length)
    {
        await _database.ApplyAsync(Item);
        var spaces = new string(' ', length);
        foreach (var value in new[] { "", spaces, spaces })
        {
            await AddAsync($$"""{ "code": "{{value}}" }""", "bare");
        }

        var counted = await _database.CountedAsync("bare", one => Field(one, "code")["unique"] = true);
        await AddAsync("""{ "code": "" }""");
        var first = await AddAsync($$"""{ "code": "{{spaces}}" }""");

        if (TestProvider.IsSqlServer)
        {
            counted.ShouldBe(0);
            var second = await AddAsync($$"""{ "code": "{{spaces}}" }""");
            await _database.PublishAsync("item", first);
            await ShouldClashAsync(() => _database.PublishAsync("item", second), "Another entry");
        }
        else
        {
            counted.ShouldBe(2);
            await ShouldClashAsync(() => _database.CreateAsync("item", $$"""{ "code": "{{spaces}}" }"""), "Another entry");
        }
    }

    [Fact]
    public async Task ARequiredTextOfSpacesIsMissingByTheIndexAsByData()
    {
        await _database.ApplyAsync("""{ "collections": [{ "name": "need", "fields": [{ "name": "code", "type": "text", "required": true, "indexed": true }] }] }""");
        foreach (var value in new[] { "", new string(' ', 3), new string(' ', 500), new string(' ', 500) + "b", "b" })
        {
            await AddAsync($$"""{ "code": "{{value}}" }""", "need");
        }

        GoesByIndex("code", "need").ShouldBeTrue();
        foreach (var isNull in new[] { "null", "notNull" })
        {
            var byIndex = await FindAsync($"filter[code][{isNull}]=true&status=draft", "need");
            byIndex.ShouldBe(await ByDataAsync(() => FindAsync($"filter[code][{isNull}]=true&status=draft", "need")), isNull);
            var missing = TestProvider.IsSqlServer ? 3 : 1;
            byIndex.Count.ShouldBe(isNull == "null" ? missing : 5 - missing, isNull);
        }
    }

    private async Task<T> ByDataAsync<T>(Func<Task<T>> read)
    {
        var state = Indexes.Current;
        Indexes.Use(IndexState.None);
        try
        {
            return await read();
        }
        finally
        {
            Indexes.Use(state);
        }
    }

    // The entry the cursor stands on had the only text that was cut, and has changed since the page was read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACursorOfALongTextGoesOnFromItOnceNoTextIsCut(bool descending)
    {
        await _database.ApplyAsync(Item);
        var start = new string('m', EntryIndexRow.TextLength);
        Dictionary<string, Guid> ids = [];
        foreach (var title in new[] { "a", start + "x", start, "z" })
        {
            ids[title] = await AddAsync($$"""{ "title": "{{title}}" }""");
        }

        Task<PagedResult<ContentDocument>> Page(string? cursor) => _database.ContentAsync(content => content.QueryAsync(
            "item",
            new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("title", descending)], Page = new PageRequest { Size = descending ? 2 : 3 }, Cursor = cursor },
            Token));

        var first = await Page(null);
        first.Items.Select(ServiceDatabase.IdOf).Last().ShouldBe(ids[start + "x"]);
        await _database.PatchAsync("item", ids[start + "x"], """{ "title": "b" }""");

        Guid[] rest = descending ? [ids[start], ids[start + "x"]] : [ids["z"]];
        (await Page(first.NextCursor)).Items.Select(ServiceDatabase.IdOf).ShouldBe(rest);
    }

    // The text of the cursor was cut a character earlier, at a surrogate pair, and the other before it in the order was not. Another
    // text of the field is still cut.
    [Fact]
    public async Task ACursorOfATextCutAtAPairGoesOnFromItOnceNoTextIsCutSo()
    {
        await _database.ApplyAsync(Note);
        var start = new string('m', EntryIndexRow.TextLength - 1);
        List<Guid> ids = [];
        foreach (var title in new[] { start + "\U0001F600", start + "é", new string('c', 600) })
        {
            ids.Add(await AddAsync($$"""{ "title": "{{title}}" }""", "note"));
        }

        var query = BracketQueryParser.Parse("sort=-title&status=draft") with { Page = new PageRequest { Size = 1, WithTotal = false } };
        List<Guid> read = [];
        do
        {
            var page = await _database.ContentAsync(content => content.QueryAsync("note", query, Token));
            read.AddRange(page.Items.Select(ServiceDatabase.IdOf));
            query = query with { Cursor = page.NextCursor };
            await _database.PatchAsync("note", ids[0], """{ "title": "z" }""");
        }
        while (query.Cursor is not null);

        read.ShouldBe(ids);
    }

    // JSON_VALUE of SQL Server gives null for a text over 4,000 characters, and the field has one from before its maximum length.
    private const string Long = """
        { "collections": [ { "name": "long", "fields": [
          { "name": "free", "type": "text" },
          { "name": "seen", "type": "text", "indexed": true },
          { "name": "must", "type": "text", "required": true },
          { "name": "kept", "type": "text", "required": true, "indexed": true }
        ] } ] }
        """;

    private async Task AddLongAsync(params string?[] texts)
    {
        await _database.ApplyAsync(Long);
        foreach (var text in texts)
        {
            await AddAsync(new JsonObject { ["free"] = text, ["seen"] = text, ["must"] = text ?? "-", ["kept"] = text ?? "-" }.ToJsonString(), "long");
        }
    }

    private async Task ShortenAsync()
    {
        foreach (var field in LongFields)
        {
            await _database.ChangeAsync("long", one => Field(one, field)["maxLength"] = 100);
        }

        GoesByIndex("seen", "long").ShouldBeTrue();
        GoesByIndex("free", "long").ShouldBeFalse();
    }

    private static readonly string[] LongFields = ["free", "seen", "must", "kept"];

    [Theory]
    [InlineData("free", false)]
    [InlineData("free", true)]
    [InlineData("seen", false)]
    [InlineData("seen", true)]
    [InlineData("must", false)]
    [InlineData("must", true)]
    [InlineData("kept", false)]
    [InlineData("kept", true)]
    public async Task PagesGoOnFromATextFromBeforeAShorterMaximumLength(string field, bool descending)
    {
        string?[] texts = ["b", new('m', 5000), new string('m', 5000) + "a", "z", "n", null];
        await AddLongAsync(texts);
        await ShortenAsync();

        string?[] sorted = [null, "b", new('m', 5000), new string('m', 5000) + "a", "n", "z"];
        if (field is "must" or "kept")
        {
            sorted[0] = "-";
        }

        if (descending)
        {
            Array.Reverse(sorted);
        }

        for (var size = 1; size <= 3; size++)
        {
            var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField(field, descending)], Page = new PageRequest { Size = size } };
            List<string?> read = [];
            do
            {
                var page = await _database.ContentAsync(content => content.QueryAsync("long", query, Token));
                read.AddRange(page.Items.Select(item => (string?)item[field]));
                query = query with { Cursor = page.NextCursor };
            }
            while (query.Cursor is not null && read.Count <= sorted.Length);

            read.ShouldBe(sorted, ignoreOrder: false, $"{size} a page");
        }
    }

    // By the definitions without the mark, which are those a client is told, SQL Server does not see the long texts.
    [Theory]
    [InlineData("free")]
    [InlineData("seen")]
    [InlineData("must")]
    [InlineData("kept")]
    public async Task FiltersFindATextFromBeforeAShorterMaximumLength(string field)
    {
        var (run, spaces) = (new string('m', 5000), new string(' ', 5000));
        string?[] texts = ["a", $"a{spaces}", $"a{spaces}b", "b", run, $"{run}a", "m", "", spaces, null];
        await AddLongAsync(texts);
        List<FieldFilter> filters = [new(field, FilterOperator.IsNull), new(field, FilterOperator.IsNotNull), new(field, FilterOperator.In, new[] { "a", run }), new(field, FilterOperator.NotIn, new[] { "a", run })];
        foreach (var operand in new[] { "a", "m", "", run, $"a{spaces}" })
        {
            filters.AddRange([new(field, FilterOperator.Equal, operand), new(field, FilterOperator.NotEqual, operand)]);
            if (operand.Length is > 0 and < 100)
            {
                filters.AddRange([new(field, FilterOperator.Contains, operand), new(field, FilterOperator.StartsWith, operand)]);
            }
        }

        // SQL Server takes two texts that differ by the spaces at their end for equal. A required text is never null.
        static bool AreSame(string? one, string? other) => TestProvider.IsSqlServer ? one?.TrimEnd(' ') == other?.TrimEnd(' ') : one == other;
        var isRequired = field is "must" or "kept";
        bool IsNone(string? text) => isRequired ? AreSame(text, "") : text is null;
        string Shown(FieldFilter filter, IEnumerable<string?> found) => $"{filter.Operator} {(filter.Value as string)?.Length}: {string.Join(' ', found.Select(text => $"{text?.Length}{text?[^Math.Min(1, text.Length)..]}").Order(StringComparer.Ordinal))}";

        List<string> expected = [.. filters.Select(filter => Shown(filter, texts.Select(text => isRequired ? text ?? "-" : text).Where(text => filter.Operator switch
        {
            FilterOperator.IsNull => IsNone(text),
            FilterOperator.IsNotNull => !IsNone(text),
            FilterOperator.In => ((string[])filter.Value!).Any(one => AreSame(text, one)),
            FilterOperator.NotIn => !((string[])filter.Value!).Any(one => AreSame(text, one)),
            FilterOperator.Equal => AreSame(text, (string)filter.Value!),
            FilterOperator.NotEqual => !AreSame(text, (string)filter.Value!),
            FilterOperator.Contains => text?.Contains((string)filter.Value!, StringComparison.Ordinal) == true,
            _ => text?.StartsWith((string)filter.Value!, StringComparison.Ordinal) == true,
        })))];

        var instance = _database.Database.Database.Services;
        async Task<List<string>> ReadAsync()
        {
            List<string> answers = [];
            foreach (var filter in filters)
            {
                var query = new ContentQuery { Status = QueryStatus.Draft, Filter = filter, Page = new PageRequest { Size = 50 } };
                var found = await ServiceDatabase.AsAsync(instance.CreateScope(), Principal.System, services => services.GetRequiredService<IContentService>().QueryAsync("long", query, Token), "en", null, Origin.Job);
                found.Total.ShouldBe(found.Items.Count);
                answers.Add(Shown(filter, found.Items.Select(item => (string?)item[field])));
            }

            return answers;
        }

        (await ReadAsync()).ShouldBe(expected);
        (await ByDataAsync(ReadAsync)).ShouldBe(expected);
        await ShortenAsync();
        (await ReadAsync()).ShouldBe(expected);
        (await ByDataAsync(ReadAsync)).ShouldBe(expected);

        using var unmarked = _database.Database.Database.NewInstance(SchemaComposition.Compose(_database.InForce, (await _database.ReadAsync()).Definitions));
        instance = unmarked;
        var unseen = await ReadAsync();
        unseen.SequenceEqual(expected).ShouldBe(!TestProvider.IsSqlServer, string.Join(Environment.NewLine, unseen));
    }

    // The form for long texts takes longer, so a query on SQL Server has it only for a field that may hold one.
    [Fact]
    public async Task OnlyAFieldThatMayHoldALongTextIsReadByTheLengthOfData()
    {
        Assert.SkipUnless(TestProvider.IsSqlServer, TestProvider.SqlServerOnlyReason("the statement of SQL Server"));
        await _database.ApplyAsync("""
            { "collections": [ { "name": "long", "fields": [
              { "name": "free", "type": "text" },
              { "name": "wide", "type": "text", "maxLength": 4001 },
              { "name": "born", "type": "text", "maxLength": 4000 },
              { "name": "link", "type": "url" },
              { "name": "mail", "type": "email" },
              { "name": "name", "type": "slug" },
              { "name": "cut", "type": "text" }
            ] } ] }
            """);
        await _database.ChangeAsync("long", one => Field(one, "born")["maxLength"] = 100);
        await _database.ChangeAsync("long", one => Field(one, "cut")["maxLength"] = 100);

        async Task<bool> ByLengthAsync(string query)
        {
            await _trips.CountAsync(() => FindAsync(query, "long"));
            var page = _trips.Sent.Where(sql => Regex.IsMatch(sql, OfAPage, RegexOptions.Singleline)).ShouldHaveSingleItem();
            page.ShouldContain("JSON_VALUE");
            page.Contains("OPENJSON", StringComparison.Ordinal).ShouldBe(page.Contains("DATALENGTH", StringComparison.Ordinal), page);
            return page.Contains("OPENJSON", StringComparison.Ordinal);
        }

        foreach (var (field, value, isLong) in new[] { ("free", "a", true), ("wide", "a", true), ("cut", "a", true), ("born", "a", false), ("link", "https://a.example", false), ("mail", "a@a.example", false), ("name", "a", false) })
        {
            (await ByLengthAsync($"status=draft&sort={field}")).ShouldBe(isLong, field);
            (await ByLengthAsync($"status=draft&filter[{field}][eq]={value}")).ShouldBe(isLong, field);
        }
    }

    // Validation does not see the length of a text in a value that is no string, so a maximum length says nothing of it.
    [Fact]
    public async Task ATextThatAPluginKeepsInAnotherValueIsReadWhole()
    {
        var model = new SchemaBuilder(new FieldTypeRegistry([new WrappedFieldType()]))
            .AddRuntimeDefinitions("""{ "collections": [ { "name": "one", "id": "tone0001", "fields": [{ "name": "value", "type": "wrapped", "id": "fvalue01", "maxLength": 100 }] } ] }""")
            .Build();
        using var database = new ServiceDatabase(schema: model);
        List<Guid> ids = [];
        foreach (var text in new[] { $"https://c.example/{new string('c', 5000)}", "https://b.example/", "https://a.example/" })
        {
            ids.Add(ServiceDatabase.IdOf(await database.CreateAsync(ServiceDatabase.Editor, new() { ["value"] = text }, "one")));
        }

        var query = new ContentQuery { Status = QueryStatus.Draft, Sort = [new SortField("value")], Page = new PageRequest { Size = 10 } };
        var page = await database.QueryAsync(ServiceDatabase.Editor, query, "one");

        page.Items.Select(ServiceDatabase.IdOf).ShouldBe([ids[2], ids[1], ids[0]]);
    }

    private sealed class WrappedFieldType() : PluginFieldType("wrapped", FieldStorageKind.Column)
    {
        public override bool Sortable(SchemaField field) => true;

        public override bool TryCoerce(object? value, SchemaField field, out object? result, out string? message)
        {
            result = value is null ? null : new Uri(value.ToString()!);
            message = null;
            return true;
        }
    }

    // Gives the drafts one value, which only a write past the check can leave.
    private void SetDrafts(List<Guid> ids, string value, string type = "item")
    {
        var code = _database.IdOf(type, "code");
        foreach (var id in ids)
        {
            _database.Database.Read(context => context.Rows(StorageNames.Entry)
                .Where(row => EF.Property<Guid>(row, StorageNames.DocumentId) == id)
                .ExecuteUpdate(set => set.SetProperty(row => EF.Property<string>(row, StorageNames.Data), new JsonObject { [code] = value }.ToJsonString())));
            _database.Database.Read(context => context.Set<EntryIndexRow>().Where(row => row.DocumentId == id && row.Field == code).ExecuteDelete());
        }
    }

    private async Task ShouldPublishOneAsync(List<Guid> ids)
    {
        var outcomes = await Task.WhenAll(ids.Select(id => Task.Run(async () =>
        {
            try
            {
                await _database.PublishAsync("item", id);
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        })));

        outcomes.Count(outcome => outcome is null).ShouldBe(1);
        outcomes.OfType<Exception>().ShouldAllBe(exception => exception is ValidationException);
    }

    [Fact]
    public async Task AFieldOrATypeDeletedForGoodLeavesNoRows()
    {
        await _database.ApplyAsync(Item);
        var id = await AddAsync("""{ "title": "One", "code": "a", "rank": 1 }""");
        await _database.PublishAsync("item", id);
        var code = _database.IdOf("item", "code");
        await _database.RetireFieldAsync("item", "code");
        await _database.PurgeFieldAsync(code);
        await _database.RunJobsAsync();
        IndexRows(id).ShouldBe(["draft  rank 1 1", "draft en title 1 One", "published  rank 1 1", "published en title 1 One"]);
        UniqueRows(id).ShouldBeEmpty();

        var type = _database.IdOf("item");
        await _database.ChangeAsync("item", one => one["retired"] = true);
        await _database.PurgeTypeAsync(type);
        await _database.RunJobsAsync();
        IndexRows(id).ShouldBeEmpty();
    }

    [SqliteFact("SQLite's query plans")]
    public async Task AnIndexedFieldIsSoughtInTheIndexTable()
    {
        await _database.ApplyAsync(Item);
        await AddAsync("""{ "title": "One", "rank": 1 }""");

        string Plan(string query, KeptText longest = KeptText.Whole) => _database.Database.Read(_ =>
        {
            using var scope = _database.Database.Database.NewScope();
            var services = scope.ServiceProvider;
            var parsed = BracketQueryParser.Parse(query + $"&locale=en&site={ServiceDatabase.SiteA}");
            return QueryPlanTests.Plan(ActivatorUtilities.CreateInstance<ContentQueryEngine>(services, new Query.OpenContentQueryAccess()).Compile("item", parsed, longest).Rows);
        });

        Plan("filter[rank][gt]=0").ShouldContain("ix_cms__entry_index_number (type=? AND field=? AND site_id=? AND locale=? AND state=? AND has_value=? AND number_value>?)");
        Plan("filter[title][eq]=One").ShouldContain("ix_cms__entry_index_text");
        foreach (var query in new[] { "sort=title", "sort=-title", "sort=-rank" })
        {
            var plan = Plan(query);
            plan.ShouldContain("ix_cms__entry_index_");
            plan.ShouldNotContain("TEMP B-TREE", Case.Insensitive, query);
        }

        // With a cut text in the field data orders the rows with an equal one, and no others.
        Plan("sort=title", KeptText.Cut).ShouldContain("USE TEMP B-TREE FOR LAST 2 TERMS OF ORDER BY");

        Plan("filter[plain][eq]=x").ShouldNotContain("cms__entry_index");
    }
}
