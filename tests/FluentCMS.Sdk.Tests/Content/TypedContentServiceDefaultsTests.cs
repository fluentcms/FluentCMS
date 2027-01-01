using System.Reflection;
using FluentCMS.Content;
using FluentCMS.Publishing;
using FluentCMS.Schema;
using Shouldly;
using Xunit;

namespace FluentCMS.Sdk.Tests.Content;

// A fake of IContentService<T> implements the members that map an entry; the others reach the document service it names.
public sealed class TypedContentServiceDefaultsTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // A decorator must pass UpdateOptions on, so the overload that takes them is the one it implements (#3608).
    [Fact]
    public void AFullUpdateIsImplementedByTheOverloadThatTakesItsOptions()
    {
        var updates = typeof(IContentService).GetMethods().Where(method => method.Name == nameof(IContentService.UpdateAsync)).ToList();

        updates.Single(method => method.GetParameters().Any(parameter => parameter.ParameterType == typeof(UpdateOptions))).IsAbstract.ShouldBeTrue();
        updates.Single(method => method.GetParameters().All(parameter => parameter.ParameterType != typeof(UpdateOptions))).IsAbstract.ShouldBeFalse();
    }

    [Fact]
    public async Task TheMembersThatMapNoEntryGoThroughTheDocumentServiceWithTheTypeName()
    {
        var documents = DispatchProxy.Create<IContentService, Recorder>();
        IContentService<Post> posts = new PostService(documents);
        var locale = new LocaleOptions { Locale = "fr" };
        var schedule = ScheduleRequest.At(ScheduleAction.Publish, DateTimeOffset.UnixEpoch);
        var count = new CountOptions { Status = QueryStatus.Draft };
        var bulk = new BulkRequest { Operation = BulkOperation.Delete, Items = [new BulkItem(Id)] };
        var token = TestContext.Current.CancellationToken;

        await posts.DeleteAsync(Id, token);
        await posts.PurgeAsync(Id, token);
        await posts.ScheduleAsync(Id, schedule, locale, token);
        await posts.CancelScheduleAsync(Id, ScheduleAction.Unpublish, locale, token);
        await posts.GetVersionsAsync(Id, locale, 4, token);
        await posts.DiffAsync(Id, 1, 2, locale, token);
        await posts.CountAsync(count, token);
        await posts.BulkAsync(bulk, token);
        await posts.RequireUpdateAsync(Id, locale, token);

        (string Name, object?[] Arguments)[] expected =
        [
            ("DeleteAsync", ["post", Id, token]),
            ("PurgeAsync", ["post", Id, token]),
            ("ScheduleAsync", ["post", Id, schedule, locale, token]),
            ("CancelScheduleAsync", ["post", Id, ScheduleAction.Unpublish, locale, token]),
            ("GetVersionsAsync", ["post", Id, locale, 4, token]),
            ("DiffAsync", ["post", Id, 1, 2, locale, token]),
            ("CountAsync", ["post", count, token]),
            ("BulkAsync", ["post", bulk, token]),
            ("RequireUpdateAsync", ["post", Id, locale, token]),
        ];
        var calls = ((Recorder)(object)documents).Calls;
        calls.Select(call => call.Name).ShouldBe(expected.Select(call => call.Name));
        for (var index = 0; index < expected.Length; index++)
        {
            calls[index].Arguments.ShouldBe(expected[index].Arguments);
        }
    }

    // A service written before the overload publishes through the call it has, and never drops a bypass in silence.
    [Fact]
    public async Task APublishWithOptionsGoesThroughTheShippedOverloadAndRefusesABypass()
    {
        var service = new ShippedService();
        IContentService<Post> posts = service;
        var shipped = new ShippedDocuments();
        IContentService documents = shipped;
        var token = TestContext.Current.CancellationToken;

        await posts.PublishAsync(Id, new PublishOptions { Locale = "fr", ExpectedVersion = 3 }, token);
        await documents.PublishAsync("post", Id, new PublishOptions { Locale = "fr", ExpectedVersion = 3 }, token);

        service.Published.ShouldBe(new LocaleWriteOptions { Locale = "fr", ExpectedVersion = 3 });
        shipped.Published.ShouldBe(service.Published);
        await Should.ThrowAsync<NotSupportedException>(async () => await posts.PublishAsync(Id, new PublishOptions { BypassGate = true }, token));
        await Should.ThrowAsync<NotSupportedException>(async () => await documents.PublishAsync("post", Id, new PublishOptions { BypassGate = true }, token));
    }

    // A service written before the check answers no caller as allowed.
    [Fact]
    public async Task AServiceThatDoesNotCheckAnUpdateRefusesTheQuestion()
    {
        IContentService documents = new ShippedDocuments();

        await Should.ThrowAsync<NotSupportedException>(() => documents.RequireUpdateAsync("post", Id, cancellationToken: TestContext.Current.CancellationToken));
    }

    // Calls that compiled before the overload was added still mean the shipped one.
    [Fact]
    public async Task APublishWithoutOptionsIsTheShippedOverload()
    {
        var service = new ShippedService();
        IContentService<Post> posts = service;

        await posts.PublishAsync(Id, null, TestContext.Current.CancellationToken);
        await posts.PublishAsync(Id, new() { Locale = "fr" }, TestContext.Current.CancellationToken);

        service.Calls.ShouldBe(2);
    }

    public sealed class Post : ContentItem;

    public class Recorder : DispatchProxy
    {
        public List<(string Name, object?[] Arguments)> Calls { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            Calls.Add((targetMethod.Name, args ?? []));

            var type = targetMethod.ReturnType;
            if (!type.IsGenericType)
            {
                return Task.CompletedTask;
            }

            var result = type.GetGenericArguments()[0];
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result)
                .Invoke(null, [result.IsValueType ? Activator.CreateInstance(result) : null]);
        }
    }

    private class PostService(IContentService documents) : IContentService<Post>
    {
        public string Type => "post";

        public IContentService Documents => documents;

        public Task<Post?> GetAsync(Guid id, GetOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PagedResult<Post>> QueryAsync(ContentQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> CreateAsync(Post entry, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> UpdateAsync(Guid id, Post entry, int expectedVersion, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> PatchAsync(Guid id, ContentDocument patch, int expectedVersion, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> RestoreAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PagedResult<Post>> QueryTrashAsync(ContentQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public virtual Task<PublishResult<Post>> PublishAsync(Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> UnpublishAsync(Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> DiscardDraftAsync(Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post?> GetVersionAsync(Guid id, int number, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Post> RestoreVersionAsync(Guid id, int number, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class ShippedService() : PostService(null!)
    {
        public LocaleWriteOptions? Published { get; private set; }

        public int Calls { get; private set; }

        public override Task<PublishResult<Post>> PublishAsync(Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default)
        {
            Published = options;
            Calls++;
            return Task.FromResult(new PublishResult<Post>(new Post(), []));
        }
    }

    private sealed class ShippedDocuments : IContentService
    {
        public LocaleWriteOptions? Published { get; private set; }

        public Task<ContentDocument?> GetAsync(string type, Guid id, GetOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PagedResult<ContentDocument>> QueryAsync(string type, ContentQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> CreateAsync(string type, ContentDocument entry, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> UpdateAsync(string type, Guid id, ContentDocument entry, int expectedVersion, UpdateOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> PatchAsync(string type, Guid id, ContentDocument patch, int expectedVersion, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(string type, Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> RestoreAsync(string type, Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PagedResult<ContentDocument>> QueryTrashAsync(string type, ContentQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task PurgeAsync(string type, Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PublishResult<ContentDocument>> PublishAsync(string type, Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default)
        {
            Published = options;
            return Task.FromResult(new PublishResult<ContentDocument>([], []));
        }

        public Task<ContentDocument> UnpublishAsync(string type, Guid id, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ScheduleInfo> ScheduleAsync(string type, Guid id, ScheduleRequest request, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task CancelScheduleAsync(string type, Guid id, ScheduleAction action, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> DiscardDraftAsync(string type, Guid id, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<VersionInfo>> GetVersionsAsync(string type, Guid id, LocaleOptions? options = null, int? limit = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument?> GetVersionAsync(string type, Guid id, int number, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ContentDocument> RestoreVersionAsync(string type, Guid id, int number, LocaleWriteOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<VersionChange>> DiffAsync(string type, Guid id, int fromVersion, int toVersion, LocaleOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> CountAsync(string type, CountOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<BulkResult> BulkAsync(string type, BulkRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
