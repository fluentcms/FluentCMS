using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Shell;
using FluentCMS.Admin.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static FluentCMS.Admin.Tests.Shell.FakeManagementServer;

namespace FluentCMS.Admin.Tests.Shell;

// AdminContext.ReadAccessAsync, which the user's page calls after a change of the caller's own roles (spec 4.15), so that
// the gates and the menu follow what the user may now do without a reload.
public sealed class ReadAccessTests : AdminTestContext
{
    public ReadAccessTests() => UseNeutralResources();

    private AdminContext Context => Services.GetRequiredService<AdminContext>();

    [Fact]
    public async Task TheAccessAndTheSchemaAreReadAgainPastTheCacheAndTheChangeIsRaised()
    {
        var app = Load();
        var changes = 0;
        Context.Changed += () => changes++;
        Management.Grant(MainSite, ["users.manage"]);

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.Allows("users.manage").ShouldBeTrue();
        Context.Allows("schema.read").ShouldBeFalse();
        Context.SchemaRefused.ShouldBeTrue();
        Context.Schema.ShouldBeNull();
        Context.AccessCurrent.ShouldBeTrue();
        changes.ShouldBe(1);
        Management.Count("me/access").ShouldBe(2);
    }

    // The read that started last is what the server holds, whichever ends last.
    [Fact]
    public async Task OfTwoReadsThatOverlapTheOneStartedLastApplies()
    {
        var app = Load();
        var held = new TaskCompletionSource();
        var reads = 0;
        Management.HoldPath = path => path == "/api/management/v1/me/access" && ++reads == 1 ? held.Task : null;
        Task older = Task.CompletedTask;
        await app.InvokeAsync(() => { older = Context.ReadAccessAsync(); });

        Management.Grant(MainSite, ["schema.read"]);
        await app.InvokeAsync(() => Context.ReadAccessAsync());
        Context.Allows("users.manage").ShouldBeFalse();

        // The older read answers what the server held before, and ends last.
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        held.SetResult();
        await app.InvokeAsync(() => older);

        Context.Allows("users.manage").ShouldBeFalse();
    }

    [Fact]
    public async Task TheRolesOfTheUserAreReadAgain()
    {
        var app = Load();
        Context.HasRole("Reviewer").ShouldBeFalse();
        Management.Roles.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["name"] = "Reviewer", ["siteId"] = MainSite });

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.HasRole("Reviewer").ShouldBeTrue();
    }

    // The roles are read beside the access: when they alone fail, the access read applies and the roles stay as they were.
    // This case lets the two reads end in either order; the next one fixes the order in which the roles fail last.
    [Fact]
    public async Task AFailedReadOfTheRolesLeavesThemAndTheAccessApplies()
    {
        var app = Load();
        Management.Grant(MainSite, ["schema.read"]);
        Management.Answer = (_, path) => path == "me" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.Allows("users.manage").ShouldBeFalse();
        Context.Allows("schema.read").ShouldBeTrue();
        Context.User.ShouldNotBeNull();
    }

    // The access applies before the roles answer; a failure of the roles that comes after it leaves both as they are.
    [Fact]
    public async Task ARolesReadThatFailsAfterTheAccessAppliedLeavesTheRolesAndTheAccess()
    {
        var app = Load();
        var user = Context.User;
        Management.Grant(MainSite, ["schema.read"]);
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == "/api/management/v1/me" ? held.Task : null;
        Management.Answer = (_, path) => path == "me" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;
        var changes = 0;
        Context.Changed += () => Interlocked.Increment(ref changes);
        Task read = Task.CompletedTask;

        await app.InvokeAsync(() => { read = Context.ReadAccessAsync(); });
        SpinWait.SpinUntil(() => Volatile.Read(ref changes) == 1, TimeSpan.FromSeconds(5)).ShouldBeTrue();
        OnRenderer(() => Context.Allows("users.manage")).ShouldBeFalse();
        held.SetResult();
        await app.InvokeAsync(() => read);

        Context.Allows("users.manage").ShouldBeFalse();
        Context.Allows("schema.read").ShouldBeTrue();
        Context.User.ShouldBe(user);
        changes.ShouldBe(1);
    }

    // The reads of a new locale began before the change: they answer the access before it, and end after the read the change
    // asks for, which they leave.
    [Fact]
    public async Task AReadOfANewLocaleUnderWayDoesNotPutTheAccessBeforeTheChangeBack()
    {
        Management.AddLocale(MainSite, "fr", 1);
        var app = Load();
        Management.Grant(MainSite, ["schema.read"]);
        var before = Management.Access[MainSite].DeepClone();
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        var held = new TaskCompletionSource();
        var (reads, answerBefore) = (0, false);
        Management.HoldPath = path => path.StartsWith("/api/management/v1/me/access", StringComparison.Ordinal) && ++reads == 1
            ? held.Task.ContinueWith(_ => answerBefore = true, TaskScheduler.Default)
            : null;
        Management.Answer = (_, path) =>
        {
            if (path != "me/access" || !answerBefore)
            {
                return null;
            }

            answerBefore = false;
            return Json(before);
        };
        Task locale = Task.CompletedTask, access = Task.CompletedTask;
        await app.InvokeAsync(() => { locale = Context.UseLocaleAsync("fr"); });
        await app.InvokeAsync(() => { access = Context.ReadAccessAsync(); });

        held.SetResult();
        await app.InvokeAsync(() => Task.WhenAll(locale, access));

        Context.Allows("users.manage").ShouldBeTrue();
        Context.ContentLocale.ShouldBe("fr");
    }

    [Fact]
    public async Task AReadThatFailsLeavesTheAccessAsItWas()
    {
        var app = Load();
        Management.Unavailable = true;

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.Allows("users.manage").ShouldBeTrue();
        Context.Status.ShouldBe(ShellStatus.Ready);
    }

    [Fact]
    public async Task ASchemaThatFailsButForARefusalLeavesTheSchemaAndTheAccessApplies()
    {
        Management.Grant(MainSite, ["schema.read"]);
        var app = Load();
        var schema = Context.Schema.ShouldNotBeNull();
        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        Management.Answer = (_, path) => path == "schema" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.Allows("users.manage").ShouldBeTrue();
        Context.Schema.ShouldBeSameAs(schema);
        Context.SchemaRefused.ShouldBeFalse();
    }

    // A schema that fails keeps its types the new access still lets the user read, and only those.
    [Fact]
    public async Task ASchemaThatFailsLosesTheTypesTheNewAccessDoesNotLetTheUserRead()
    {
        Management.Grant(MainSite, ["schema.read"]);
        Management.SetTypes(MainSite, Type("article"), Type("tag"));
        var app = Load();
        Context.Schema.ShouldNotBeNull().Types.Select(type => type.Name).ShouldBe(["article", "tag"]);
        Management.Access[MainSite]["types"]!.AsObject().Remove("tag");
        Management.Answer = (_, path) => path == "schema" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;

        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Context.Schema.ShouldNotBeNull().Types.Select(type => type.Name).ShouldBe(["article"]);
        Context.MayRead("tag").ShouldBeFalse();
        Context.SchemaRefused.ShouldBeFalse();
    }

    // An earlier read that ends after a later one failed may have read the access before the later change: the access is read
    // again, and that read applies.
    [Fact]
    public async Task AnEarlierReadThatEndsAfterALaterOneFailedReadsAgain()
    {
        var app = Load();
        var held = new TaskCompletionSource();
        var reads = 0;
        Management.HoldPath = path => path == "/api/management/v1/me/access" && ++reads == 1 ? held.Task : null;
        Task older = Task.CompletedTask;
        await app.InvokeAsync(() => { older = Context.ReadAccessAsync(); });
        Management.Answer = (_, path) => path == "me/access" ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;
        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Management.Answer = null;
        Management.Grant(MainSite, ["schema.read"]);
        held.SetResult();
        await app.InvokeAsync(() => older);

        Context.Allows("schema.read").ShouldBeTrue();
        Context.Allows("users.manage").ShouldBeFalse();
        Management.Count("me/access").ShouldBe(4);
    }

    // And where that read fails too, the access stays as it was rather than take what the earlier read answered.
    [Fact]
    public async Task AnEarlierReadThatEndsAfterALaterOneFailedDoesNotApply()
    {
        Management.Grant(MainSite, ["schema.read"]);
        var app = Load();
        var held = new TaskCompletionSource();
        var reads = 0;
        Management.HoldPath = path => path == "/api/management/v1/me/access" && ++reads == 1 ? held.Task : null;
        var answers = 0;
        Management.Answer = (_, path) => path == "me/access" && ++answers != 2 ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) : null;
        Task older = Task.CompletedTask;
        await app.InvokeAsync(() => { older = Context.ReadAccessAsync(); });
        await app.InvokeAsync(() => Context.ReadAccessAsync());

        Management.Grant(MainSite, ["schema.read", "users.manage"]);
        held.SetResult();
        await app.InvokeAsync(() => older);

        answers.ShouldBe(3);
        Context.Allows("schema.read").ShouldBeTrue();
        Context.Allows("users.manage").ShouldBeFalse();
    }

    [Fact]
    public async Task AReadOfTheRolesThatHangsDoesNotHoldTheAccessBack()
    {
        var app = Load();
        var held = new TaskCompletionSource();
        Management.HoldPath = path => path == "/api/management/v1/me" ? held.Task : null;
        Management.Grant(MainSite, ["schema.read"]);
        Management.Roles.Add(new JsonObject { ["id"] = Guid.NewGuid(), ["name"] = "Reviewer", ["siteId"] = MainSite });
        Task read = Task.CompletedTask;

        await app.InvokeAsync(() => { read = Context.ReadAccessAsync(); });

        app.WaitForAssertion(() => Context.Allows("schema.read").ShouldBeTrue());
        Context.HasRole("Reviewer").ShouldBeFalse();
        held.SetResult();
        await app.InvokeAsync(() => read);
        Context.HasRole("Reviewer").ShouldBeTrue();
    }

    private IRenderedComponent<AdminApp> Load()
    {
        Start();
        Services.GetRequiredService<NavigationManager>().NavigateTo("");
        var app = Render<AdminApp>();
        app.WaitForAssertion(() => Context.Status.ShouldBe(ShellStatus.Ready));
        app.Settle();
        return app;
    }
}
