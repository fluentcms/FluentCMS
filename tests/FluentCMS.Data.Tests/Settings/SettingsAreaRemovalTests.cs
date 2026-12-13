using System.Text.Json.Nodes;
using FluentCMS.Core.Commands;
using FluentCMS.Core.Settings;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Data.Tests.Activity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static FluentCMS.Data.Tests.Settings.SettingsDatabase;

namespace FluentCMS.Data.Tests.Settings;

public sealed class SettingsAreaRemovalTests
{
    private const string Secret = "sk-remove-area-7731-value";

    private static readonly SettingsProtection Foreign = new(new EphemeralDataProtectionProvider(), NullLogger<SettingsProtection>.Instance);

    [Theory]
    [InlineData("media")]
    [InlineData("seo")]
    public async Task ARegisteredAreaIsRefusedBeforeAnythingIsRemoved(string area)
    {
        using var database = new SettingsDatabase();
        await database.SetAsync(SiteA, new MediaSettings { ApiKey = Secret });
        database.AddRow(null, "media", $$"""{"apiKey":"{{Secret}}-default"}""");
        database.AddRow(null, "seo", """{"title":"kept"}""");
        var before = Snapshot(database);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", area, "--yes");

        exitCode.ShouldBe(CommandExitCodes.BadUsage);
        output.ShouldBeEmpty();
        error.ShouldContain($"{CommandErrorCodes.SettingsAreaRegistered}: a settings class of this host registers the area '{area}'");
        Snapshot(database).ShouldBe(before);
    }

    // A registered area that differs from the name only by case or surrounding white space is refused by the service too, so
    // no collation that counts them equal can reach the registered rows.
    [Theory]
    [InlineData("Media")]
    [InlineData("media ")]
    [InlineData(" MEDIA")]
    [InlineData("media\t")]
    public async Task ANameThatDiffersFromARegisteredAreaByCaseOrWhiteSpaceIsRefusedAndRemovesNothing(string area)
    {
        using var database = new SettingsDatabase();
        await database.SetAsync(SiteA, new MediaSettings { ApiKey = Secret });
        database.AddRow(null, "media", $$"""{"apiKey":"{{Secret}}-default"}""");
        var before = Snapshot(database);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", area, "--yes");

        exitCode.ShouldBe(CommandExitCodes.BadUsage);
        output.ShouldBeEmpty();
        error.ShouldContain($"{CommandErrorCodes.InvalidValue}: <area> is the name of a settings area");
        Snapshot(database).ShouldBe(before);

        await database.AsAsync(SettingsDatabase.Admin, (IServiceProvider services) =>
        {
            var removal = services.GetRequiredService<SettingsAreaRemoval>();
            removal.Registered(area).ShouldBe("media");
            return Task.FromResult(true);
        });
        await Should.ThrowAsync<InvalidOperationException>(() => database.AsAsync(SettingsDatabase.Admin, async (IServiceProvider services) =>
            await services.GetRequiredService<SettingsAreaRemoval>().RemoveAsync(area, 2, Token)));
        Snapshot(database).ShouldBe(before);
    }

    [Theory]
    [InlineData("")]
    [InlineData("gone_area")]
    [InlineData("-gone")]
    [InlineData("gone-")]
    [InlineData("gone--area")]
    [InlineData("1gone")]
    [InlineData("gone%")]
    [InlineData("a0123456789012345678901234567890123456789012345678901234567890123")]
    public async Task ANameOutsideTheAreaPatternIsRefused(string area)
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "gone", """{"provider":"bucket7731"}""");
        var before = Snapshot(database);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", area, "--yes");

        exitCode.ShouldBe(CommandExitCodes.BadUsage);
        output.ShouldBeEmpty();
        error.ShouldContain(CommandErrorCodes.InvalidValue);
        Snapshot(database).ShouldBe(before);
    }

    // On SQL Server = ignores case under the usual collation and trailing spaces under every one; such keys stay on every
    // provider.
    [Fact]
    public async Task OnlyRowsWhoseKeyIsTheNameExactlyAreListedAndRemoved()
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "legacy", """{"provider":"bucket7731"}""");
        database.AddRow(SiteA.Value, "Legacy", """{"provider":"case"}""");
        database.AddRow(SiteB.Value, "legacy ", """{"provider":"space"}""");
        database.AddRow(SiteA.Value, "legacy-two", """{"provider":"longer"}""");
        var kept = Snapshot(database).Where(row => row.Key != "legacy").ToList();

        var listing = await CommandAsync(database, "settings", "remove-area", "legacy");

        listing.ExitCode.ShouldBe(CommandExitCodes.Failure);
        listing.Output.ShouldBe(Lines("The settings area 'legacy' has 1 stored rows, which no settings class of this host registers:", "  the instance"));
        listing.Output.ShouldNotContain("site");

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", "legacy", "--yes");

        (exitCode, error).ShouldBe((CommandExitCodes.Success, ""));
        output.ShouldEndWith(Lines("Removed the 1 stored rows of the settings area 'legacy'."));
        Snapshot(database).ShouldBe(kept);
    }

    [Fact]
    public async Task WithoutYesEveryRowIsListedByScopeWithoutAValueAndNothingIsRemoved()
    {
        using var database = new SettingsDatabase();
        AddGone(database);
        database.AddRow(SiteA.Value, "media", $$"""{"apiKey":"{{Secret}}-media"}""");
        var before = Snapshot(database);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", "gone");

        exitCode.ShouldBe(CommandExitCodes.Failure);
        var sites = new[] { SiteA.Value, SiteB.Value }.Order().Select(site => $"  site {site:D}");
        output.ShouldBe(Lines(["The settings area 'gone' has 3 stored rows, which no settings class of this host registers:", "  the instance", .. sites]));
        error.ShouldContain($"{CommandErrorCodes.SettingsAreaRemovalNotConfirmed}: nothing was removed. A plugin that is only not loaded in this run looks the same as one that was removed");
        error.ShouldContain("run 'fluentcms settings remove-area gone --yes' to remove these 3 rows");
        foreach (var text in new[] { output, error, database.Logs.All })
        {
            text.ShouldNotContain(Secret);
            text.ShouldNotContain("bucket7731");
        }

        Snapshot(database).ShouldBe(before);
        database.Inner.ActivityRows().ShouldNotContain(row => row.Action == SettingsRemoveAreaCommand.Action);
    }

    [Fact]
    public async Task WithYesTheRowsOfTheAreaAreRemovedAndEveryOtherAreaIsUntouchedWithALogLineAndAnActivityRow()
    {
        using var database = new SettingsDatabase();
        AddGone(database);
        await database.SetAsync(SiteA, new MediaSettings { ApiKey = Secret });
        database.AddRow(null, "seo", """{"title":"kept"}""");
        database.AddRow(null, "gone-too", """{"provider":"other"}""");
        var others = Snapshot(database).Where(row => row.Key != "gone").ToList();

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", "gone", "--yes");

        (exitCode, error).ShouldBe((CommandExitCodes.Success, ""));
        output.ShouldStartWith("The settings area 'gone' has 3 stored rows, which no settings class of this host registers:");
        output.ShouldEndWith(Lines("Removed the 3 stored rows of the settings area 'gone'."));
        Snapshot(database).ShouldBe(others);
        (await database.GetAsync(SiteA)).ApiKey.ShouldBe(Secret);

        database.Logs.All.ShouldContain("The command settings remove-area removed the 3 stored rows of the settings area 'gone'");
        var activity = database.Inner.ActivityRows().Where(row => row.Action == SettingsRemoveAreaCommand.Action).ShouldHaveSingleItem();
        (activity.SiteId, activity.TargetType, activity.TargetId, activity.TargetLabel).ShouldBe(((Guid?)null, "settings", "gone", "gone"));
        JsonNode.Parse(activity.Details!)!.ToJsonString().ShouldBe("""{"removed":"3"}""");
        foreach (var text in new[] { output, database.Logs.All, activity.Details! })
        {
            text.ShouldNotContain(Secret);
            text.ShouldNotContain("bucket7731");
        }
    }

    [Fact]
    public async Task AnAreaWithNoRowsSaysSoAndEndsAsASuccess()
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "seo", """{"title":"kept"}""");
        var before = Snapshot(database);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "remove-area", "gone", "--yes");

        (exitCode, error).ShouldBe((CommandExitCodes.Success, ""));
        output.ShouldBe(Lines("The settings area 'gone' has no stored rows; nothing to remove."));
        Snapshot(database).ShouldBe(before);
    }

    // A row that arrives between the listing and the delete makes the delete match more rows than were listed.
    [Fact]
    public async Task ARemovalThatMatchesAnotherNumberOfRowsThanTheListingIsRolledBack()
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "gone", """{"provider":"bucket7731"}""");
        database.AddRow(SiteA.Value, "gone", """{"provider":"bucket7731"}""");

        var removed = await database.AsAsync(SettingsDatabase.Admin, async (IServiceProvider services) =>
        {
            var removal = services.GetRequiredService<SettingsAreaRemoval>();
            var listed = await removal.ListAsync("gone", Token);
            listed.Count.ShouldBe(2);
            database.AddRow(SiteB.Value, "gone", """{"provider":"bucket7731"}""");
            return await removal.RemoveAsync("gone", listed.Count, Token);
        });

        removed.ShouldBe(3);
        database.Rows().Count(row => row.Key == "gone").ShouldBe(3);
    }

    // A row that goes between the listing and the delete makes the delete match fewer rows than were listed.
    [Fact]
    public async Task ARemovalThatMatchesFewerRowsThanTheListingIsRolledBack()
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "gone", """{"provider":"bucket7731"}""");
        database.AddRow(SiteA.Value, "gone", """{"provider":"bucket7731"}""");
        database.AddRow(SiteB.Value, "gone", """{"provider":"bucket7731"}""");

        var removed = await database.AsAsync(SettingsDatabase.Admin, async (IServiceProvider services) =>
        {
            var removal = services.GetRequiredService<SettingsAreaRemoval>();
            var listed = await removal.ListAsync("gone", Token);
            listed.Count.ShouldBe(3);
            database.Inner.Read(context => context.Set<SettingRow>().Where(row => row.Key == "gone" && row.SiteId == SiteB.Value).ExecuteDelete());
            return await removal.RemoveAsync("gone", listed.Count, Token);
        });

        removed.ShouldBe(2);
        database.Rows().Where(row => row.Key == "gone").Select(row => row.SiteId).ShouldBe([null, SiteA.Value], ignoreOrder: true);
    }

    [Fact]
    public async Task AfterTheRemovalSettingsReprotectNoLongerNamesTheAreaNorEndsWithFcms3308ForIt()
    {
        using var database = new SettingsDatabase();
        database.AddRow(null, "gone", Foreign.Protect(new SettingsDescriptor("gone", typeof(MediaSettings)), $$"""{"apiKey":"{{Secret}}-gone"}""", null));
        database.AddRow(SiteA.Value, "gone", """{"provider":"bucket7731"}""");
        database.AddRow(SiteA.Value, "media", $$"""{"apiKey":"{{Secret}}-plaintext"}""");

        var before = await CommandAsync(database, "settings", "reprotect");
        before.ExitCode.ShouldBe(CommandExitCodes.Failure);
        before.Error.ShouldContain("The settings area 'gone' for the instance is left as it is");
        before.Error.ShouldContain(CommandErrorCodes.SecretsNotReprotected);

        (await CommandAsync(database, "settings", "remove-area", "gone", "--yes")).ExitCode.ShouldBe(CommandExitCodes.Success);

        var (exitCode, output, error) = await CommandAsync(database, "settings", "reprotect");
        (exitCode, error).ShouldBe((CommandExitCodes.Success, ""));
        output.ShouldNotContain("gone");
        (await database.GetAsync(SiteA)).ApiKey.ShouldBe(Secret + "-plaintext");
    }

    private static void AddGone(SettingsDatabase database)
    {
        database.AddRow(null, "gone", """{"provider":"bucket7731"}""");
        database.AddRow(SiteA.Value, "gone", Foreign.Protect(new SettingsDescriptor("gone", typeof(MediaSettings)), $$"""{"apiKey":"{{Secret}}-gone"}""", SiteA.Value));
        database.AddRow(SiteB.Value, "gone", $$"""{"apiKey":"{{Secret}}-plaintext"}""");
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(line => line + Environment.NewLine));

    private static List<(string Key, Guid? SiteId, string Json, int Version)> Snapshot(SettingsDatabase database) =>
        [.. database.Rows().Select(row => (row.Key, row.SiteId, row.Json, row.Version)).OrderBy(row => row.Key, StringComparer.Ordinal).ThenBy(row => row.SiteId)];

    private static async Task<(int ExitCode, string Output, string Error)> CommandAsync(SettingsDatabase database, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await CommandRunner.RunAsync(database.Inner.Database.Services, [CommandRunner.Prefix, .. args], output, error, Token);
        return (exitCode!.Value, output.ToString(), error.ToString());
    }
}
