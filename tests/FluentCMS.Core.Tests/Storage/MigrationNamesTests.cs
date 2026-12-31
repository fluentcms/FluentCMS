using FluentCMS.Core.Storage;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Storage;

// What the SQL of a migration makes, drops and renames, and what a replay of applied migrations leaves.
public sealed class MigrationNamesTests
{
    [Theory]
    [InlineData("CREATE TABLE t (id int)", "+t")]
    [InlineData("create table if not exists \"public\".\"t\" (\"id\" uuid)", "+t")]
    [InlineData("IF OBJECT_ID(N'dbo.t') IS NULL CREATE TABLE [dbo].[t] ([id] int)", "+t")]
    [InlineData("IF OBJECT_ID(N't') IS NULL EXEC(N'CREATE TABLE [t] ([kind] nvarchar(9) DEFAULT ''a''); CREATE INDEX [i] ON [t] ([kind])')", "+t +index t/i")]
    [InlineData("DO $$BEGIN CREATE TABLE t (id int); END$$", "+t")]
    [InlineData("CREATE VIRTUAL TABLE t USING fts5(a)", "+t")]
    [InlineData("CREATE TEMP TABLE t (id int)", "")]
    [InlineData("SELECT id, name INTO [dbo].[t] FROM s", "+t")]
    [InlineData("INSERT INTO t (id) SELECT id FROM s", "")]
    [InlineData("INSERT OR IGNORE INTO t VALUES (1); REPLACE INTO t VALUES (1)", "")]
    [InlineData("MERGE INTO t USING s ON t.id = s.id WHEN MATCHED THEN DELETE", "")]
    [InlineData("SELECT 1; UPDATE t SET c = 1 OUTPUT inserted.id INTO u", "")]
    [InlineData("UPDATE t SET c = 'x' WHERE c IS NULL", "")]
    [InlineData("GRANT SELECT ON t TO someone", "")]
    [InlineData("-- CREATE TABLE t\n/* DROP TABLE t */ UPDATE s SET a = 1", "")]
    [InlineData("INSERT INTO s VALUES ('it''s -- not \" a comment'); CREATE TABLE t (id int)", "+t")]
    [InlineData("CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS i ON ONLY t (c)", "+index t/i")]
    [InlineData("CREATE UNIQUE NONCLUSTERED INDEX [i] ON [dbo].[t] ([c]) WHERE [c] IS NOT NULL", "+index t/i")]
    [InlineData("CREATE INDEX ON t (c)", "")]
    [InlineData("CREATE TABLE t (id int, CONSTRAINT i UNIQUE (id), INDEX j (id), CONSTRAINT f FOREIGN KEY (id) REFERENCES s (id))", "+t +index t/i +index t/j")]
    [InlineData("ALTER TABLE t ADD c int", "+t.c")]
    [InlineData("ALTER TABLE ONLY t ADD COLUMN IF NOT EXISTS c numeric(9, 2), ADD d int", "+t.c +t.d")]
    [InlineData("ALTER TABLE [dbo].[t] ADD [c] decimal(9, 2) NOT NULL, d int UPDATE t SET a = 1, b = 2", "+t.c +t.d")]
    [InlineData("ALTER TABLE t ADD c int REFERENCES s (id) ON DELETE CASCADE ON UPDATE NO ACTION, ADD CONSTRAINT i UNIQUE (c)", "+t.c +index t/i")]
    [InlineData("ALTER TABLE t WITH CHECK ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES s (id)", "")]
    [InlineData("ALTER TABLE t ALTER COLUMN c SET NOT NULL, DROP COLUMN IF EXISTS d", "-t.d")]
    [InlineData("ALTER TABLE t DROP COLUMN c, d", "-t.c -t.d")]
    [InlineData("ALTER TABLE t DROP CONSTRAINT i", "-index t/i")]
    [InlineData("ALTER TABLE t RENAME TO u", "t>u")]
    [InlineData("ALTER TABLE t RENAME COLUMN c TO d; ALTER TABLE t RENAME e TO f", "t.c>d t.e>f")]
    [InlineData("ALTER INDEX i RENAME TO j", "index /i>j")]
    [InlineData("EXEC sp_rename N'[dbo].[t].[c]', N'd', N'COLUMN'", "t.c>d")]
    [InlineData("EXEC sys.sp_rename @objname = N't.i', @newname = N'j', @objtype = N'INDEX'", "index t/i>j")]
    [InlineData("EXEC sp_rename 'dbo.t', 'u'", "t>u index /t>u")]
    [InlineData("DROP TABLE IF EXISTS s.t, u CASCADE", "-t -u")]
    [InlineData("DROP INDEX IF EXISTS i; DROP INDEX [j] ON [dbo].[t]", "-index /i -index t/j")]
    [InlineData("CREATE TABLE \"a\"\"b\" (id int", "+a\"b")]
    [InlineData("ALTER TABLE", "")]
    [InlineData("sp_rename 'a'", "")]
    [InlineData("'unclosed \"", "")]
    public void TheSqlOfAMigrationSaysWhatItChanges(string sql, string changes) =>
        string.Join(' ', MigrationSql.ChangesOf(sql).Select(Written)).ShouldBe(changes);

    // A loss is sure only where the replay leaves the name.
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

        names.Has("t").ShouldBeFalse();
        names.Has("u").ShouldBeTrue();
        names.Has("u.note").ShouldBeFalse();
        names.Has("u.title").ShouldBeFalse();
        names.Has("u.heading").ShouldBeTrue();
        names.Has("index ux_title").ShouldBeTrue();
        names.Has("index ux_note").ShouldBeFalse("PostgreSQL drops it with its column");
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

        names.Has("t.id").ShouldBeTrue();
        names.Has("t.note").ShouldBeFalse();
        names.Has("index ux_title").ShouldBeFalse();
    }

    [Fact]
    public void WhatSqlDropsAndMakesAgainIsThere()
    {
        var names = Replay(migration =>
        {
            CreateT(migration);
            migration.Sql("DROP INDEX ux_title; CREATE UNIQUE INDEX ux_title ON t (title); -- DROP TABLE t");
            migration.Sql("CREATE TABLE IF NOT EXISTS t (id int); UPDATE t SET note = 'drop'");
            migration.DropTable("s");
            migration.Sql("CREATE TABLE s (id int)");
        });

        names.Has("index ux_title").ShouldBeTrue();
        names.Has("t.note").ShouldBeTrue();
        names.Has("s").ShouldBeTrue();
        names.Has("s.id").ShouldBeFalse("the columns of a table that SQL made are not read");
        names.Has("never_made").ShouldBeFalse();
    }

    [Theory]
    [InlineData("UPDATE t SET note = 'a' WHERE note IS NULL", "t", false)]
    [InlineData("UPDATE t SET note = 'a' WHERE note IS NULL", "t.note", false)]
    [InlineData("CREATE INDEX ix ON t (note)", "t", false)]
    [InlineData("CREATE INDEX ix ON t (note)", "index ix", true)]
    [InlineData("CREATE TABLE t_note (id int)", "t", false)]
    [InlineData("CREATE TABLE IF NOT EXISTS t (id int)", "t", true)]
    [InlineData("ALTER TABLE t ADD note int", "t.note", true)]
    [InlineData("ALTER TABLE u ADD note int", "t.note", false)]
    [InlineData("CREATE TABLE t_new (id int, note int); DROP TABLE t; ALTER TABLE t_new RENAME TO t", "t.note", true)]
    [InlineData("DROP TABLE IF EXISTS t; CREATE TABLE t (id int)", "t", true)]
    public void PendingSqlMakesOnlyWhatItCreatesAddsOrRenames(string sql, string name, bool made) =>
        MigrationNames.CanBeMadeBy([new SqlOperation { Sql = sql }], name).ShouldBe(made);

    [Fact]
    public void AnOperationThatNeedsTheNameFirstDoesNotMakeIt()
    {
        MigrationNames.CanBeMadeBy(Operations(migration => migration.CreateIndex("ux", "t", "c", unique: true)), "index ux").ShouldBeTrue();
        MigrationNames.CanBeMadeBy(
            Operations(migration =>
            {
                migration.DropIndex("ux", "t");
                migration.CreateIndex("ux", "t", "c", unique: true);
            }),
            "index ux").ShouldBeFalse();
    }

    private static void CreateT(MigrationBuilder migration)
    {
        migration.CreateTable("t", columns => new { id = columns.Column<int>(), title = columns.Column<string>(), note = columns.Column<string>() });
        migration.CreateTable("s", columns => new { id = columns.Column<int>() });
        migration.CreateIndex("ux_title", "t", "title", unique: true);
        migration.CreateIndex("ux_note", "t", "id", unique: true, filter: "note IS NOT NULL");
    }

    private static MigrationNames Replay(Action<MigrationBuilder> up) => new(Operations(up));

    private static List<MigrationOperation> Operations(Action<MigrationBuilder> up)
    {
        var builder = new MigrationBuilder("Microsoft.EntityFrameworkCore.Sqlite");
        up(builder);
        return builder.Operations;
    }

    // +t, -t.c, index t/i>j: made, dropped, renamed.
    private static string Written(NameChange change)
    {
        var scope = change.Object switch
        {
            NamedObject.Table => "",
            NamedObject.Column => $"{change.Table}.",
            _ => $"index {change.Table}/",
        };
        return change.From is null ? $"+{scope}{change.To}" : change.To is null ? $"-{scope}{change.From}" : $"{scope}{change.From}>{change.To}";
    }
}
