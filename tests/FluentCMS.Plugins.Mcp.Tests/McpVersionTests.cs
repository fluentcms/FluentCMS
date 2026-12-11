using System.Data.Common;
using System.Net;
using System.Text.Json.Nodes;
using FluentCMS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Mcp.Tests.McpSiteTesting;
using static FluentCMS.Plugins.Mcp.Tests.McpTesting;

namespace FluentCMS.Plugins.Mcp.Tests;

// The versions of the stored prompts and of the guidelines and type instructions (#3921): a read gives one as the ETag or
// as version, and a save, which replaces the whole record, requires it back as If-Match.
public sealed class McpVersionTests(McpSiteFixture fixture) : IClassFixture<McpSiteFixture>
{
    private static readonly object Prompt = new { name = "summarize", template = "Sum it up." };

    [Fact]
    public async Task AChangeOfAPromptNeedsTheVersionItWasBasedOnAndAStaleOneChangesNothing()
    {
        var host = fixture.Host;
        var site = await CreateSiteAsync(host);
        using var http = await KeyInAsync(host, site);
        object Body(string template) => new { name = "summarize", template };

        var (createdTag, created) = await TaggedAsync(http, HttpMethod.Post, Prompts, Prompt, null, HttpStatusCode.Created);
        var path = $"{Prompts}/{created["id"]!.GetValue<string>()}";
        var (readTag, read) = await TaggedAsync(http, HttpMethod.Get, path);
        var (freshTag, fresh) = await TaggedAsync(http, HttpMethod.Put, path, Body("First."), readTag);
        var stale = await SendAsync(http, HttpMethod.Put, path, Body("Second."), HttpStatusCode.PreconditionFailed, readTag);
        var missing = await SendAsync(http, HttpMethod.Put, path, Body("Third."), HttpStatusCode.PreconditionRequired);
        var any = await SendAsync(http, HttpMethod.Put, path, Body("Fourth."), HttpStatusCode.BadRequest, "*");
        var (weakTag, _) = await TaggedAsync(http, HttpMethod.Put, path, Body("Fifth."), "W/\"2\"");
        var unknown = await SendAsync(http, HttpMethod.Put, $"{Prompts}/{Guid.NewGuid():D}", Body("None."), HttpStatusCode.NotFound, "\"1\"");
        var (afterTag, after) = await TaggedAsync(http, HttpMethod.Get, path);
        var listed = (await SendAsync(http, HttpMethod.Get, Prompts))!["items"]!.AsArray().ShouldHaveSingleItem()!;
        await using var client = await ConnectAsync(http);
        var served = await client.GetPromptAsync("summarize", cancellationToken: Token);

        (createdTag, created["version"]!.GetValue<int>()).ShouldBe(("\"1\"", 1));
        (readTag, read["version"]!.GetValue<int>()).ShouldBe(("\"1\"", 1));
        (freshTag, fresh["version"]!.GetValue<int>()).ShouldBe(("\"2\"", 2));
        stale!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        missing!["code"]!.GetValue<string>().ShouldBe("FCMS3130");
        any!["code"]!.GetValue<string>().ShouldBe("FCMS3131");
        weakTag.ShouldBe("\"3\"");
        unknown!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.PromptNotFound);
        (afterTag, after["template"]!.GetValue<string>(), after["version"]!.GetValue<int>()).ShouldBe(("\"3\"", "Fifth.", 3));
        listed["version"]!.GetValue<int>().ShouldBe(3);

        // An agent reads the prompt through the protocol as before, with no version.
        served.Messages.ShouldHaveSingleItem().Content.ShouldBeOfType<ModelContextProtocol.Protocol.TextContentBlock>().Text.ShouldBe("Fifth.");
    }

    // A text not written yet has the version 0, as a setting that is not stored has: its first save sends "0", and is
    // refused once another save wrote the text.
    [Fact]
    public async Task ASaveOfATextNeedsTheVersionItWasBasedOnAndZeroBeforeTheFirst()
    {
        var host = fixture.Host;
        var site = await CreateSiteAsync(host);
        using var http = await KeyInAsync(host, site);

        var missing = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "None." }, HttpStatusCode.PreconditionRequired);
        var notYet = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "Not yet." }, HttpStatusCode.PreconditionFailed, "\"1\"");
        var emptyList = (await SendAsync(http, HttpMethod.Get, Instructions))!["items"]!.AsArray();
        var (firstTag, first) = await TaggedAsync(http, HttpMethod.Put, Instructions, new { text = "First." }, "\"0\"");
        var again = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "Again first." }, HttpStatusCode.PreconditionFailed, "\"0\"");
        var (freshTag, fresh) = await TaggedAsync(http, HttpMethod.Put, Instructions, new { text = "Second." }, "\"1\"");
        var stale = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "Stale." }, HttpStatusCode.PreconditionFailed, "\"1\"");
        var any = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "Any." }, HttpStatusCode.BadRequest, "*");
        var (typeTag, type) = await TaggedAsync(http, HttpMethod.Put, $"{Instructions}/article", new { text = "Articles are short." }, "\"0\"");
        var typeStale = await SendAsync(http, HttpMethod.Put, $"{Instructions}/article", new { text = "Stale." }, HttpStatusCode.PreconditionFailed, "\"0\"");
        var listed = (await SendAsync(http, HttpMethod.Get, Instructions))!["items"]!.AsArray();
        await using var client = await ConnectAsync(http, protocolVersion: InitializeProtocol);

        missing!["code"]!.GetValue<string>().ShouldBe("FCMS3130");
        notYet!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        emptyList.ShouldBeEmpty();
        (firstTag, first["version"]!.GetValue<int>()).ShouldBe(("\"1\"", 1));
        again!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        (freshTag, fresh["version"]!.GetValue<int>(), fresh["text"]!.GetValue<string>()).ShouldBe(("\"2\"", 2, "Second."));
        stale!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        any!["code"]!.GetValue<string>().ShouldBe("FCMS3131");
        (typeTag, type["version"]!.GetValue<int>()).ShouldBe(("\"1\"", 1));
        typeStale!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        listed.Select(row => (row!["type"]?.GetValue<string>(), row["text"]!.GetValue<string>(), row["version"]!.GetValue<int>()))
            .ShouldBe([(null, "Second.", 2), ("article", "Articles are short.", 1)]);

        // An agent is handed the text through the protocol as before, with no version.
        client.ServerInstructions.ShouldBe("Second.");
        (await ReadAsync(client, McpSiteResources.Instructions("article"))).ShouldBe("Articles are short.");
    }

    // The version is the row's concurrency token, so a write that commits between the read and the save makes the save
    // change nothing and answer 412, as a stale If-Match does.
    [Fact]
    public async Task AWriteThatCommitsBetweenTheReadAndTheSaveOfAPromptMakesItAConflict()
    {
        var changed = new ChangeBeforeUpdate(McpModel.PromptTable);
        await using var host = McpSiteTesting.Host().Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<McpPlugin>>(options => options.AddInterceptors(changed)));
        var site = await CreateSiteAsync(host);
        using var http = await KeyInAsync(host, site);
        var created = await SendAsync(http, HttpMethod.Post, Prompts, Prompt, HttpStatusCode.Created);
        var id = Guid.Parse(created!["id"]!.GetValue<string>());

        changed.Armed = true;
        var refused = await SendAsync(http, HttpMethod.Put, $"{Prompts}/{id:D}", new { name = "renamed", template = "Other." }, HttpStatusCode.PreconditionFailed, "\"1\"");

        refused!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        changed.Armed.ShouldBeFalse("the other write ran before this one's update");
        await using var scope = host.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<PluginDbContext<McpPlugin>>().Set<McpPrompt>().AsNoTracking().SingleAsync(prompt => prompt.Id == id, Token);

        // The other write ran in the save's transaction, which the refusal rolled back with it.
        (stored.Name, stored.Version).ShouldBe(("summarize", 1));
    }

    [Fact]
    public async Task AWriteThatCommitsBetweenTheReadAndTheSaveOfATextMakesItAConflict()
    {
        var changed = new ChangeBeforeUpdate(McpModel.InstructionTable);
        await using var host = McpSiteTesting.Host().Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<McpPlugin>>(options => options.AddInterceptors(changed)));
        var site = await CreateSiteAsync(host);
        using var http = await KeyInAsync(host, site);
        await SendAsync(http, HttpMethod.Put, Instructions, new { text = "First." }, ifMatch: "\"0\"");

        changed.Armed = true;
        var refused = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "Second." }, HttpStatusCode.PreconditionFailed, "\"1\"");

        refused!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        changed.Armed.ShouldBeFalse("the other write ran before this one's update");
        var row = (await SendAsync(http, HttpMethod.Get, Instructions))!["items"]!.AsArray().ShouldHaveSingleItem()!;
        (row["text"]!.GetValue<string>(), row["version"]!.GetValue<int>()).ShouldBe(("First.", 1));
    }

    // A first save that meets another at the unique index, whose row is gone by the time the save reads it again, is a 412
    // as well: the other write runs in the save's transaction, which the refusal rolls back with it.
    [Fact]
    public async Task AFirstSaveThatMeetsAnotherWhoseRowIsGoneIsAConflict()
    {
        var rival = new InsertBeforeInsert(McpModel.InstructionTable);
        await using var host = McpSiteTesting.Host().Configure(cms => cms.Services.ConfigureDbContext<PluginDbContext<McpPlugin>>(options => options.AddInterceptors(rival)));
        var site = await CreateSiteAsync(host);
        using var http = await KeyInAsync(host, site);

        rival.Armed = true;
        var refused = await SendAsync(http, HttpMethod.Put, Instructions, new { text = "First." }, HttpStatusCode.PreconditionFailed, "\"0\"");

        refused!["code"]!.GetValue<string>().ShouldBe(McpErrorCodes.VersionConflict);
        rival.Armed.ShouldBeFalse("the other insert ran before this one's");
        (await SendAsync(http, HttpMethod.Get, Instructions))!["items"]!.AsArray().ShouldBeEmpty();
    }

    private static async Task<(string? ETag, JsonNode Body)> TaggedAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(expected, text);
        return (response.Headers.ETag?.Tag, JsonNode.Parse(text)!);
    }

    // Runs the next insert into the table once more just before it, as a rival first save that commits in between would.
    private sealed class InsertBeforeInsert(string table) : DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await InsertAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await InsertAsync(command, cancellationToken);
            return result;
        }

        private async Task InsertAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (!Armed || !command.CommandText.Contains($"INSERT INTO \"{table}\"", StringComparison.Ordinal))
            {
                return;
            }

            Armed = false;
            await using var other = command.Connection!.CreateCommand();
            other.Transaction = command.Transaction;
            other.CommandText = command.CommandText;
            foreach (DbParameter parameter in command.Parameters)
            {
                var copy = other.CreateParameter();
                (copy.ParameterName, copy.DbType, copy.Value) = (parameter.ParameterName, parameter.DbType, parameter.Value);
                other.Parameters.Add(copy);
            }

            await other.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    // Moves the version of every row of the table on, just before the next update of it, as a write that commits in between
    // would.
    private sealed class ChangeBeforeUpdate(string table) : DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await ChangeAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await ChangeAsync(command, cancellationToken);
            return result;
        }

        private async Task ChangeAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (!Armed || !command.CommandText.Contains($"UPDATE \"{table}\"", StringComparison.Ordinal))
            {
                return;
            }

            Armed = false;
            await using var other = command.Connection!.CreateCommand();
            other.Transaction = command.Transaction;
            other.CommandText = $"UPDATE {table} SET version = version + 1";
            await other.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
