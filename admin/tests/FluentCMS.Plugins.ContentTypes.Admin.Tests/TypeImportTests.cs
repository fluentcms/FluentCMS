using System.Text;
using System.Text.Json.Nodes;
using Bunit;
using FluentCMS.Admin.Testing;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components.Forms;
using Shouldly;
using Xunit;

namespace FluentCMS.Plugins.ContentTypes.Admin.Tests;

// The import of an export: what it does is shown first, a refused one and a file of something else change nothing, and a
// version that moved shows the plan once more.
public sealed class TypeImportTests : ContentTypesTestContext
{
    private const string File = """{ "collections": [{ "name": "event", "displayName": "Events", "fields": [{ "name": "title", "type": "text" }] }] }""";

    public TypeImportTests() => Server.PlannedChanges.Add(new JsonObject { ["kind"] = "typeAdded", ["typeKind"] = "collection", ["type"] = "event", ["effect"] = "none" });

    [Fact]
    public void AFileIsImportedAfterItsPlanIsSeen()
    {
        var cut = Choose(File);

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Events is a new collection"));
        Server.Plans.ShouldHaveSingleItem()["import"]!.GetValue<bool>().ShouldBeTrue();
        Server.Writes.ShouldBeEmpty();
        Act(cut, () => Button(cut, "Import 1 type").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("1 type was imported"));
        var sent = Server.Writes.ShouldHaveSingleItem();
        (sent.Path, (long)sent.Body!["version"]!, sent.Body["reuseNames"]).ShouldBe(("types/import", 1, null));
        Server.Types.ShouldHaveSingleItem().Name.ShouldBe("event");
    }

    [Fact]
    public void ANameThatWasUsedBeforeIsConfirmedHereToo()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1912", ["type"] = "event", ["message"] = "The name was used." });
        var cut = Choose(File);
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("The name was used before: event"));

        Button(cut, "Import 1 type").HasAttribute("disabled").ShouldBeTrue();
        Act(cut, () => cut.Find("#reuse-name").Change(true));
        Act(cut, () => Button(cut, "Import 1 type").Click());

        cut.WaitForAssertion(() => Server.Writes.ShouldHaveSingleItem().Body!["reuseNames"]!.AsArray().Select(name => (string?)name).ShouldBe(["event"]));
    }

    [Fact]
    public void ARefusedFileCannotBeImported()
    {
        Server.PlannedProblems.Add(new JsonObject { ["code"] = "FCMS1220", ["type"] = "event", ["message"] = "The field is wrong." });

        var cut = Choose(File);

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("The field is wrong."));
        cut.Markup.ShouldContain("The file cannot be imported");
        HasButton(cut, "Import 1 type").ShouldBeFalse();
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("""{ "entries": [] }""")]
    [InlineData("""{ "collections": [], "collections": [] }""")]
    [InlineData("""{ "collections": [{ "name": "event", "name": "other", "fields": [] }] }""")]
    public void AFileOfSomethingElseIsSaidToBeNone(string text)
    {
        var cut = Choose(text);

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("This file holds no content types"));
        Server.Plans.ShouldBeEmpty();
    }

    [Fact]
    public void AVersionThatMovedShowsThePlanOnceMore()
    {
        var cut = Choose(File);
        cut.WaitForAssertion(() => HasButton(cut, "Import 1 type").ShouldBeTrue());
        Server.ChangeElsewhere(() => { });

        Act(cut, () => Button(cut, "Import 1 type").Click());
        cut.WaitForAssertion(() => cut.Markup.ShouldContain("The types changed meanwhile"));
        Server.Types.ShouldBeEmpty();
        Act(cut, () => Button(cut, "Import 1 type").Click());

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("1 type was imported"));
    }

    // The first file is slow and is read to its end after the second one.
    [Fact]
    public async Task OfTwoFilesTheOneChosenLastCounts()
    {
        var cut = Open("types/import");
        var slow = new TaskCompletionSource();
        var added = cut.FindComponent<FlFileDropZone>().Instance.OnFilesAdded;

        var first = cut.InvokeAsync(() => added.InvokeAsync([new FlFile("first", "first.json", 23) { BrowserFile = new ChosenFile("first.json", """{ "collections": [] }""", slow.Task) }]));
        await cut.InvokeAsync(() => added.InvokeAsync([new FlFile("second", "second.json", File.Length) { BrowserFile = new ChosenFile("second.json", File, Task.CompletedTask) }]));
        slow.SetResult();
        await first;

        cut.WaitForAssertion(() => cut.Markup.ShouldContain("Events is a new collection"));
        cut.Markup.ShouldContain("second.json");
        cut.Markup.ShouldNotContain("first.json");
        Server.Plans.ShouldHaveSingleItem();
    }

    private IRenderedComponent<TypesPage> Choose(string text)
    {
        var cut = Open("types/import");
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(text, "types.json", contentType: "application/json"));
        cut.Settle();
        return cut;
    }

    private sealed class ChosenFile(string name, string text, Task ready) : IBrowserFile
    {
        public string Name => name;

        public DateTimeOffset LastModified => default;

        public long Size => Encoding.UTF8.GetByteCount(text);

        public string ContentType => "application/json";

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) => new WaitingStream(Encoding.UTF8.GetBytes(text), ready);
    }

    private sealed class WaitingStream(byte[] bytes, Task ready) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await ready;
            return Read(buffer.Span);
        }
    }
}
