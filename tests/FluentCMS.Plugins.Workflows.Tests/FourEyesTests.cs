using FluentCMS.Content;
using FluentCMS.Testing;
using Shouldly;
using Xunit;
using static FluentCMS.Plugins.Workflows.Tests.WorkflowTesting;

namespace FluentCMS.Plugins.Workflows.Tests;

// The approval of a draft needs a second person, and what somebody could do to be both.
public sealed class FourEyesTests : IAsyncDisposable
{
    private readonly WorkflowHost _workflows = new();

    public ValueTask DisposeAsync() => _workflows.DisposeAsync();

    [Fact]
    public async Task TheAuthorOfTheDraftDoesNotApproveIt()
    {
        var (author, other) = (await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync();
        await other.TakeAsync(_workflows, id, "submit");

        await RefusesAsync(author, id);
    }

    [Fact]
    public async Task WhoSubmittedTheDraftDoesNotApproveIt()
    {
        var (author, other) = (await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync();
        await other.TakeAsync(_workflows, id, "submit");

        await RefusesAsync(other, id);
        (await (await AdminAsync()).TakeAsync(_workflows, id, "approve")).Stage.Name.ShouldBe("approved");
    }

    [Fact]
    public async Task AnApiKeyIsThePersonThatMadeItOnEitherSide()
    {
        var (person, other) = (await AdminAsync(), await AdminAsync());
        var key = await _workflows.KeyOfAsync(person);
        var keyOfKey = await _workflows.KeyOfAsync(key);

        // Written by the person, approved by its key or a key that its key made.
        var written = await person.CreateAsync();
        await other.TakeAsync(_workflows, written, "submit");
        await RefusesAsync(key, written);
        await RefusesAsync(keyOfKey, written);

        // Written by a key, approved by the person or by another of its keys.
        var byKey = await keyOfKey.CreateAsync();
        await other.TakeAsync(_workflows, byKey, "submit");
        await RefusesAsync(person, byKey);
        await RefusesAsync(key, byKey);

        // Submitted by a key.
        var submitted = await other.CreateAsync();
        await key.TakeAsync(_workflows, submitted, "submit");
        await RefusesAsync(person, submitted);

        (await (await _workflows.KeyOfAsync(await AdminAsync())).TakeAsync(_workflows, submitted, "approve")).Stage.Name.ShouldBe("approved");
    }

    // Another person's save without a change makes them the author of the version, and not of what it holds.
    [Fact]
    public async Task ASaveWithoutAChangeDoesNotMakeSomebodyElseTheAuthor()
    {
        var (author, other, third) = (await AdminAsync(), await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync(title: "Mine");
        (await other.EditAsync(id, 1, "Mine")).ShouldBe(2);
        await third.TakeAsync(_workflows, id, "submit");

        await RefusesAsync(author, id);
        // Whoever saved it last is its author by the letter of the rule.
        await RefusesAsync(other, id);
    }

    [Fact]
    public async Task ARestoreOfTheTextDoesNotMakeSomebodyElseTheAuthor()
    {
        var (author, other, third) = (await AdminAsync(), await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync(title: "Mine");
        await other.EditAsync(id, 1, "Theirs");
        await other.Content().RestoreVersionAsync("article", id, 1, cancellationToken: Token);
        await third.TakeAsync(_workflows, id, "submit");

        await RefusesAsync(author, id);
    }

    // Adding a locale moves the version of the others, whose text it does not touch.
    [Fact]
    public async Task ATranslationThatAnotherAddsDoesNotMakeThemTheAuthor()
    {
        await _workflows.AddLocaleAsync("fr");
        var (author, other, third) = (await AdminAsync(), await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync();
        await other.AddFrenchAsync(id);
        (await third.TakeAsync(_workflows, id, "submit")).Version.ShouldBe(2);

        await RefusesAsync(author, id);
    }

    [Fact]
    public async Task ADraftThatAnotherChangedIsNoLongerTheFirstAuthors()
    {
        var (author, other, third) = (await AdminAsync(), await AdminAsync(), await AdminAsync());
        var id = await author.CreateAsync(title: "Mine");
        await other.EditAsync(id, 1, "Theirs");
        await third.TakeAsync(_workflows, id, "submit");

        (await author.TakeAsync(_workflows, id, "approve")).Stage.Name.ShouldBe("approved");
    }

    // The same version sent on again by another person was still sent on by the first.
    [Fact]
    public async Task MovingTheEntryBackAndForthDoesNotFreeWhoSubmittedIt()
    {
        var (submitter, other) = (await AdminAsync(), await AdminAsync());
        var id = await (await AdminAsync()).CreateAsync();
        await submitter.TakeAsync(_workflows, id, "submit");
        await other.TakeAsync(_workflows, id, "reject", comment: "Again.");
        await other.TakeAsync(_workflows, id, "submit");

        await RefusesAsync(submitter, id);
        await RefusesAsync(other, id);
    }

    [Fact]
    public async Task ATransitionThatTurnsTheRuleOffTakesTheAuthor()
    {
        await _workflows.AttachAsync(null, ("article", "legal"));
        var author = await AdminAsync();
        var id = await author.CreateAsync();

        (await author.TakeAsync(_workflows, id, "clear")).Stage.Name.ShouldBe("cleared");
        await author.PublishAsync(id);
    }

    private Task<TestActor> AdminAsync() => _workflows.UserAsync("Super Admin");

    private async Task RefusesAsync(TestActor actor, Guid id)
    {
        var read = await actor.WorkflowAsync(id);
        read.Transitions.Select(transition => transition.Name).ShouldBe(["reject"]);
        read.NeedsSecondPerson.ShouldBe(["approve"]);
        (await RefusedAsync(() => actor.TakeAsync(_workflows, id, "approve"))).ShouldBe("FCMS1827");
        (await _workflows.StateAsync(id))!.Stage.ShouldBe("review");
    }
}
