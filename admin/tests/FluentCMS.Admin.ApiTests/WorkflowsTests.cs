using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using FluentCMS.Admin.Api;
using FluentCMS.Core.Authorization;
using FluentCMS.Plugins.Workflows;
using FluentCMS.Plugins.Workflows.Admin.Api;
using Shouldly;
using Xunit;

namespace FluentCMS.Admin.ApiTests;

// The calls of the workflows half (spec 5.8) against the server half: its records held to the OpenAPI document, and an entry
// that is sent, refused, assigned and told about.
public sealed class WorkflowsTests
{
    private const string Prefix = "/api/management/v1/";
    private const string Entry = "workflows/entries/{type}/{id}";

    private static CancellationToken Token => AdminHost.Token;

    [Fact]
    public async Task TheRecordsOfTheHalfMatchTheOpenApiDocument()
    {
        var document = await OpenApiDocument.ReadAsync();
        List<string> gaps = [];
        var json = WorkflowsJsonContext.Default;

        Check(json.ItemListWorkflowInfo, "workflows");
        Check(json.ItemListWorkflowDefinition, "workflows/definitions");
        Check(json.EntryWorkflow, Entry);
        Check(json.EntryWorkflow, Entry + "/transitions/{transition}", "post");
        Check(json.EntryWorkflow, Entry + "/assignees", "put");
        Check(json.WorkflowAssignable, Entry + "/assignable");
        Check(json.WorkflowQueuePage, "workflows/queue");
        Check(json.WorkflowNotificationPage, "workflows/notifications");
        Check(json.WorkflowPreferences, "workflows/me/preferences");
        Check(json.WorkflowPreferences, "workflows/me/preferences", "put");

        gaps.ShouldBeEmpty();

        void Check(JsonTypeInfo record, string path, string method = "get") =>
            OpenApiContractTests.Check(record, OpenApiContractTests.Answer(document["paths"]!, Prefix + path, method), $"{method} {path}", document, gaps);
    }

    [Fact]
    public async Task AnEntryIsSentAssignedAndSentBack()
    {
        await using var admin = new AdminHost();
        admin.Host.Configure(cms => cms.AddPlugin<WorkflowsPlugin>(workflows => workflows.Add("editorial", "Editorial review", workflow => workflow
            .Stage("draft", "Draft")
            .Stage("review", "In review")
            .Stage("approved", "Approved", stage => stage.RequiredForPublish())
            .Transition("submit", "draft", "review")
            .Transition("approve", "review", "approved")
            .Transition("reject", "review", "draft", step => step.CommentRequired())
            .ForTypes("author"))));
        using var sender = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        using var reviewer = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        var me = (await reviewer.Client.GetMeAsync(Token)).Id;
        var created = (await sender.Client.CreateEntryAsync("author", new JsonObject { ["name"] = "Ada", ["slug"] = "ada" }, sender.Client.StartAction(), Token)).Entry!;
        // The type is not localized, so its calls name no locale.
        var entry = new EntryAddress("author", created.Id, null);

        (await sender.Api.GetWorkflowsAsync(Token)).ShouldHaveSingleItem().Types.ShouldBe(["author"]);
        (await sender.Api.GetAssignableAsync(entry, "submit", null, Token)).Items.ShouldContain(user => user.Id == me);
        var sent = await sender.Api.TakeStepAsync(entry, "submit", created.Version, " Please look. ", [me], Token);
        (sent.Stage.Name, sent.History[0].Comment, sent.Assignees.ShouldHaveSingleItem().Id).ShouldBe(("review", "Please look.", me));

        var waiting = (await reviewer.Api.GetQueueAsync(new QueueFilter(QueueFilter.Me), null, Token)).Items.ShouldHaveSingleItem();
        (waiting.EntryId, waiting.Locale, string.IsNullOrEmpty(waiting.ReadLocale)).ShouldBe((created.Id, "", false));
        var told = (await reviewer.Api.GetNotificationsAsync(null, Token)).Items.ShouldHaveSingleItem();
        (told.Kind, told.ReadAt).ShouldBe((WorkflowNotificationItem.Assigned, null));
        await reviewer.Api.MarkReadAsync(told.Id, Token);
        (await reviewer.Api.GetNotificationsAsync(null, Token)).Items.ShouldHaveSingleItem().ReadAt.ShouldNotBeNull();

        await RefusedAsync(() => reviewer.Api.TakeStepAsync(entry, "reject", created.Version, null, [], Token), WorkflowProblems.CommentRequired);
        await RefusedAsync(() => reviewer.Api.TakeStepAsync(entry, "approve", created.Version + 1, null, [], Token), WorkflowProblems.DraftMoved);
        await RefusedAsync(() => reviewer.Api.TakeStepAsync(entry, "submit", created.Version, null, [], Token), WorkflowProblems.OtherStage);
        var refused = await RefusedAsync(() => reviewer.Api.AssignAsync(entry, [me, Guid.NewGuid()], Token), WorkflowProblems.InvalidAssignee);
        WorkflowProblems.RefusedAssignees(refused).ShouldBe([1]);
        var tag = (await sender.Client.CreateEntryAsync("tag", new JsonObject { ["name"] = "Ships", ["slug"] = "ships" }, sender.Client.StartAction(), Token)).Entry!;
        await RefusedAsync(() => reviewer.Api.GetEntryWorkflowAsync(new EntryAddress("tag", tag.Id, null), Token), WorkflowProblems.NoWorkflow);

        (await reviewer.Api.TakeStepAsync(entry, "reject", created.Version, "Add a portrait.", [], Token)).Stage.Name.ShouldBe("draft");
        (await reviewer.Api.GetQueueAsync(new QueueFilter(QueueFilter.Me), null, Token)).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSettingsAndThePreferenceAreSavedAndReset()
    {
        await using var admin = new AdminHost();
        using var client = await admin.SignInAsync(BuiltInRoles.SuperAdminName);
        var api = client.Api;

        (await api.SetPreferencesAsync(false, Token)).Email.ShouldBe(false);
        (await api.GetPreferencesAsync(Token)).Email.ShouldBe(false);

        var read = await api.GetSettingsAsync(defaults: false, Token);
        var saved = await api.SaveSettingsAsync(defaults: false, new JsonObject { ["email"] = false }, read.Version, Token);
        saved.Value["email"]!.GetValue<bool>().ShouldBeFalse();
        WorkflowProblems.IsChanged(await Should.ThrowAsync<ApiProblemException>(() => api.SaveSettingsAsync(defaults: false, [], read.Version, Token))).ShouldBeTrue();
        await api.ResetSettingsAsync(defaults: false, saved.Version, Token);
        (await api.GetSettingsAsync(defaults: false, Token)).Source.ShouldBe(read.Source);
    }

    private static async Task<ApiProblemException> RefusedAsync(Func<Task> call, string code)
    {
        var problem = await Should.ThrowAsync<ApiProblemException>(call);
        WorkflowProblems.Has(problem, code).ShouldBeTrue($"{problem.Problem.Status} {problem.Problem.Code} is not {code}.");
        return problem;
    }
}
