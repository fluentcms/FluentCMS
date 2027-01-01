using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Storage;

// What a replay of applied migrations leaves, and what a pending one can make. Whatever is not known is not sure.
public sealed class MigrationNamesTests
{
    private static readonly TableNames Tables = new(true, "current");
    private static readonly SchemaPart TableT = new(NamedObject.Table, "t", "t");
    private static readonly SchemaPart NoteOfT = Column("t", "note");
    private static readonly string[] TitleAlone = ["title"];

    [Fact]
    public void ARenamedTableKeepsWhatItsColumnsAndIndexesBecame()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.DropColumn("note", "t");
            migration.RenameColumn("title", "t", "heading");
            migration.RenameTable("t", newName: "u");
        });

        names.Has(TableT).ShouldBeFalse();
        names.Has(new(NamedObject.Table, "u", "u")).ShouldBeTrue();
        names.Has(Column("u", "note")).ShouldBeFalse();
        names.Has(Column("u", "title")).ShouldBeFalse();
        names.Has(Column("u", "heading")).ShouldBeTrue();
        names.Has(Index("u", "ux_title")).ShouldBeTrue();
        names.Has(Index("u", "ux_note")).ShouldBeFalse("PostgreSQL drops it with its column");
    }

    [Fact]
    public void ATableMadeAgainHasOnlyWhatItWasMadeWith()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.DropTable("t");
            migration.CreateTable("t", columns => new { id = columns.Column<int>() });
        });

        names.Has(Column("t", "id")).ShouldBeTrue();
        names.Has(NoteOfT).ShouldBeFalse();
        names.Has(Index("t", "ux_title")).ShouldBeFalse();
    }

    [Fact]
    public void AnIndexIsThatOfItsTable()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.DropIndex("ux_title", "t");
            migration.CreateIndex("ux_title", "s", "id", unique: true);
            migration.RenameIndex("ux_note", "ux_remark", "t");
        });

        names.Has(Index("t", "ux_title")).ShouldBeFalse();
        names.Has(Index("s", "ux_title")).ShouldBeTrue();
        names.Has(Index("t", "ux_note")).ShouldBeFalse();
        names.Has(Index("t", "ux_remark")).ShouldBeTrue();
    }

    [Fact]
    public void ANameThatNoOperationMadeIsNotThere()
    {
        var names = Replay(migration =>
        {
            migration.Sql("CREATE TABLE t (id int, note int)");
            migration.AddColumn<int>("size", "t");
            migration.RenameColumn("note", "t", "remark");
            migration.RenameIndex("ux_old", "ux_new", "t");
            migration.RenameTable("v", newName: "w");
        });

        names.Has(TableT).ShouldBeFalse();
        names.Has(Column("t", "size")).ShouldBeFalse();
        names.Has(Column("t", "remark")).ShouldBeFalse();
        names.Has(Index("t", "ux_new")).ShouldBeFalse();
        names.Has(new(NamedObject.Table, "w", "w")).ShouldBeFalse();
    }

    [Fact]
    public void AnOperationThatIsNotListedCanHaveChangedAnyName()
    {
        NameChange.Of(new SqlOperation { Sql = "UPDATE t SET note = 'a'" }, Tables).ShouldBeNull();
        NameChange.Of(new CustomOperation(), Tables).ShouldBeNull();
        NameChange.Of(new CustomColumnOperation { Table = "t", Name = "note" }, Tables).ShouldBeNull("it is derived from a listed one");
        NameChange.Of(new RenameTableOperation { Name = "t", NewName = "t", NewSchema = "other" }, Tables).ShouldBeNull("the table is no longer in its schema");
    }

    // A new operation of EF Core fails here, to be listed or left out on purpose.
    [Fact]
    public void EveryOtherOperationOfEfCoreIsListed()
    {
        var unlisted = typeof(MigrationOperation).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(MigrationOperation)) && !type.IsAbstract && type.GetConstructor([]) is not null)
            .Where(type => NameChange.Of(Example(type), Tables) is null)
            .Select(type => type.Name);

        unlisted.ShouldBe([nameof(SqlOperation), "CreateDatabaseOperation"], ignoreOrder: true);
    }

    [Fact]
    public void AnOperationThatNeedsTheNameFirstDoesNotMakeIt()
    {
        CanBeMade(Index("t", "ux"), migration => migration.CreateIndex("ux", "t", "c", unique: true)).ShouldBeTrue();
        CanBeMade(Index("t", "ux"), migration =>
        {
            migration.DropIndex("ux", "t");
            migration.CreateIndex("ux", "t", "c", unique: true);
        }).ShouldBeFalse();
        CanBeMade(NoteOfT, migration => migration.AddColumn<int>("note", "t")).ShouldBeTrue();
        CanBeMade(NoteOfT, migration => migration.AddColumn<int>("note", "s")).ShouldBeFalse();
        CanBeMade(NoteOfT, migration => migration.RenameColumn("note", "t", "remark")).ShouldBeFalse();
    }

    [Fact]
    public void ATableRenamedToTheNameCanBringItsColumnsAndIndexes()
    {
        static void Rebuild(MigrationBuilder migration)
        {
            migration.CreateTable("t_new", columns => new { id = columns.Column<int>(), note = columns.Column<string>() });
            migration.DropTable("t");
            migration.RenameTable("t_new", newName: "t");
        }

        CanBeMade(NoteOfT, Rebuild).ShouldBeTrue();
        CanBeMade(Index("t", "ux_title"), Rebuild).ShouldBeTrue();
        CanBeMade(TableT, Rebuild).ShouldBeFalse("it drops the table first");
        CanBeMade(NoteOfT, migration => migration.CreateTable("t", columns => new { id = columns.Column<int>() })).ShouldBeFalse();
    }

    [Fact]
    public void AnOperationThatDropsOrRenamesAnIndexNeedsItUnlessAnotherMakesItOrDropsItsTableFirst()
    {
        var index = Index("t", "ix");

        Needs(index, migration => migration.DropIndex("ix", "t")).ShouldBeOfType<DropIndexOperation>();
        Needs(index, migration => migration.DropIndex("ix")).ShouldBeOfType<DropIndexOperation>("its table is not said");
        Needs(index, migration =>
        {
            migration.RenameTable("t", newName: "u");
            migration.RenameIndex("ix", "ix_new", "u");
        }).ShouldBeOfType<RenameIndexOperation>();
        Needs(index, migration => migration.DropIndex("ix", "s")).ShouldBeNull("it is that of another table");
        Needs(index, migration => migration.AddColumn<int>("size", "t")).ShouldBeNull();
        Needs(index, migration => migration.DropTable("t")).ShouldBeNull();
        Needs(index, migration =>
        {
            migration.CreateIndex("ix", "t", "id");
            migration.DropIndex("ix", "t");
        }).ShouldBeNull();
    }

    // A model that does not know the rename has the old name in the index, and one that does has the new one (#4373).
    [Fact]
    public void AnIndexWithAColumnByItsOldNameIsToldFromOneWithTheNewName()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.CreateIndex("ix_size", "t", "id").Annotation("SqlServer:Include", TitleAlone);
            migration.RenameColumn("note", "t", "note_text");
            migration.RenameColumn("title", "t", "heading");
            migration.RenameTable("t", newName: "u");
        });

        names.RenamedAColumnOf(Given("ux_title", "title")).ShouldBeTrue();
        names.RenamedAColumnOf(Given("ux_title", "heading")).ShouldBeFalse();
        names.RenamedAColumnOf(Given("ux_note", "id", "note IS NOT NULL")).ShouldBeTrue("its filter has the column");
        names.RenamedAColumnOf(Given("ux_note", "id", "note_text IS NOT NULL")).ShouldBeFalse();
        names.RenamedAColumnOf(Given("ux_note", "id", "note_text <> 'note' AND note_text <> 'the ''note'' of it'")).ShouldBeFalse("a text is not a column");
        names.RenamedAColumnOf(Given("ux_note", "id", "note_text <> 'it''s' AND note <> 'a'")).ShouldBeTrue();
        names.RenamedAColumnOf(Given("ix_size", "id", included: "title")).ShouldBeTrue();
        names.RenamedAColumnOf(Given("ix_size", "id", included: "heading")).ShouldBeFalse();
        names.RenamedAColumnOf(Given("ix_other", "title")).ShouldBeFalse("no applied migration is seen to make it");
    }

    [Fact]
    public void AColumnRenamedBackHasItsNameAgain()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.RenameTable("t", newName: "u");
            migration.RenameColumn("title", "u", "heading");
            migration.RenameColumn("heading", "u", "title");
        });

        names.RenamedAColumnOf(Given("ux_title", "title")).ShouldBeFalse();
        names.RenamedAColumnOf(Given("ux_title", "heading")).ShouldBeTrue();
    }

    // Two tables of one name in two schemas are two tables (#4381), and the current schema is the same with its name and without.
    [Fact]
    public void ATableIsThatOfItsSchema()
    {
        static void Up(MigrationBuilder migration)
        {
            migration.CreateTable("t", columns => new { id = columns.Column<int>() }, schema: "current");
            migration.CreateTable("t", columns => new { id = columns.Column<int>(), note = columns.Column<string>() }, schema: "other");
            migration.CreateIndex("ux_note", "t", "note", schema: "other", unique: true);
            migration.RenameTable("t", schema: "other", newName: "u", newSchema: "other");
            migration.AddColumn<int>("size", "u", schema: "other");
        }

        var names = Replay(Up);
        names.Has(TableT).ShouldBeTrue();
        names.Has(NoteOfT).ShouldBeFalse();
        names.Has(new(NamedObject.Table, "other.t", "other.t")).ShouldBeFalse();
        names.Has(Column("other.u", "note")).ShouldBeTrue();
        names.Has(Column("other.u", "size")).ShouldBeTrue();
        names.Has(Index("other.u", "ux_note")).ShouldBeTrue();
        names.Has(Index("u", "ux_note")).ShouldBeFalse();

        CanBeMade(Column("other.t", "note"), migration => migration.AddColumn<int>("note", "t")).ShouldBeFalse();
        CanBeMade(Column("other.t", "note"), migration => migration.AddColumn<int>("note", "t", schema: "other")).ShouldBeTrue();
        CanBeMade(NoteOfT, migration => migration.AddColumn<int>("note", "t", schema: "current")).ShouldBeTrue();
    }

    // EF leaves the schema out on SQLite, whatever a model or a migration says.
    [Fact]
    public void WithoutSchemasATableIsThatOfItsName()
    {
        var names = Replay(migration => migration.CreateTable("t", columns => new { note = columns.Column<string>() }, schema: "other"), TableNames.WithoutSchemas);

        names.Has(TableT).ShouldBeTrue();
        names.Has(NoteOfT).ShouldBeTrue();
        CanBeMade(NoteOfT, migration => migration.AddColumn<int>("note", "t", schema: "other"), TableNames.WithoutSchemas).ShouldBeTrue();
    }

    // Two schemas of PostgreSQL can each have an index of one name (#4389).
    [Fact]
    public void AnIndexNamedWithoutItsTableIsUnclearWhereAnotherTableHasOneOfItsName()
    {
        static void Both(MigrationBuilder migration)
        {
            CreateT(migration);
            migration.CreateIndex("ux_title", "t", "title", schema: "other");
        }

        Unclear(Both, migration => migration.DropIndex("ux_title", schema: "other")).ShouldBe("ux_title");
        Unclear(Both, migration => migration.RenameIndex("ux_title", "ux_heading")).ShouldBe("ux_title");
        Unclear(Both, migration => migration.DropIndex("ux_title", "t", "other")).ShouldBeNull("its table is said");
        Unclear(Both, migration => migration.DropIndex("ux_note")).ShouldBeNull("it is not the missing one");
        Unclear(CreateT, migration => migration.DropIndex("ux_title")).ShouldBeNull("no other table has one");
        Unclear(CreateT, migration =>
        {
            migration.CreateIndex("ux_title", "t", "title", schema: "other");
            migration.DropIndex("ux_title", schema: "other");
        }).ShouldBe("ux_title", "a pending migration makes the other");
        Unclear(CreateT, migration => migration.DropIndex("ux_title"), new DatabaseTable("other.t", [], [new DatabaseIndex("ux_title", ["title"], true, false)])).ShouldBe("ux_title", "the database has the other");
    }

    [Theory]
    [InlineData(63, "sé", "sé")]
    [InlineData(3, "sé", "sé")]
    [InlineData(2, "sé", "s")]
    [InlineData(4, "s\U0001F600", "s")]
    [InlineData(5, "s\U0001F600s", "s\U0001F600")]
    [InlineData(null, "sé", "sé")]
    public void ASchemaHasTheNameThatTheDatabaseKeepsOfIt(int? bytes, string given, string kept)
    {
        var names = new TableNames(true, "current") { KeptBytes = bytes };

        names.Of(given, "t").ShouldBe($"{kept}.t");
        (names with { Current = kept }).Of(given, "t").ShouldBe("t");
    }

    private static string? Unclear(Action<MigrationBuilder> applied, Action<MigrationBuilder> pending, params DatabaseTable[] database)
    {
        var operations = Operations(pending);
        return operations.Select(operation => Replay(applied).UnclearIndex(operation, [Index("t", "ux_title")], operations, database)).FirstOrDefault(name => name is not null);
    }

    private static CreateIndexOperation Given(string name, string column, string? filter = null, string? included = null)
    {
        var index = new CreateIndexOperation { Name = name, Table = "u", Columns = [column], Filter = filter };
        if (included is not null)
        {
            index.AddAnnotation("SqlServer:Include", new[] { included });
        }

        return index;
    }

    private static SchemaPart Column(string table, string name) => new(NamedObject.Column, table, name);

    private static SchemaPart Index(string table, string name) => new(NamedObject.Index, table, name);

    private static void CreateT(MigrationBuilder migration)
    {
        migration.CreateTable("t", columns => new { id = columns.Column<int>(), title = columns.Column<string>(), note = columns.Column<string>() });
        migration.CreateTable("s", columns => new { id = columns.Column<int>() });
        migration.CreateIndex("ux_title", "t", "title", unique: true);
        migration.CreateIndex("ux_note", "t", "id", unique: true, filter: "note IS NOT NULL");
    }

    private static bool CanBeMade(SchemaPart part, Action<MigrationBuilder> pending, TableNames? tables = null) => MigrationNames.CanBeMadeBy(Operations(pending), part, tables ?? Tables);

    private static MigrationOperation? Needs(SchemaPart index, Action<MigrationBuilder> pending) => MigrationNames.FirstToNeed(Operations(pending), index, Tables);

    private static MigrationNames Replay(Action<MigrationBuilder> up, TableNames? tables = null) => new(Operations(up), tables ?? Tables);

    private static List<MigrationOperation> Operations(Action<MigrationBuilder> up)
    {
        var builder = new MigrationBuilder("Microsoft.EntityFrameworkCore.Sqlite");
        up(builder);
        return builder.Operations;
    }

    private static MigrationOperation Example(Type type) => (MigrationOperation)Activator.CreateInstance(type)! switch
    {
        RenameTableOperation => new RenameTableOperation { Name = "t", NewName = "u" },
        CreateIndexOperation => new CreateIndexOperation { Name = "i", Table = "t", Columns = ["c"] },
        var operation => operation,
    };

    private sealed class CustomOperation : MigrationOperation;

    private sealed class CustomColumnOperation : AlterColumnOperation;
}
