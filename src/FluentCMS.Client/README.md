# FluentCMS.Client

A minimal typed HTTP client for [FluentCMS](https://github.com/fluentcms/FluentCMS): Delivery reads, content management, typed filters, paging and the problems the API answers, as `FluentCmsProblemException`. It references no other FluentCMS package, so an application in another process does not get the host's types.

In a filter, `Contains` and `StartsWith` of a text field take a text of at most 4,000 characters. The API refuses a longer one with 400 and `FCMS2207`, and any value that holds the character U+0000 with 400 and `FCMS2204`.

An answer that is not a success throws `FluentCmsProblemException` with the status and, for a problem of the API, its `Code`. A success whose body is not JSON, such as a page of a proxy, throws it too, with no code and the detail `The answer is not JSON.`, and so does an empty answer, a 204 or `null` where the call returns a result; only a delete returns nothing. A 429 or a 503 has the server's `Retry-After` as `RetryAfter`. A `Retry-After` that is a date is read against the answer's `Date`, which a browser hides from Blazor WebAssembly on another origin, since CORS does not expose it; the API sends seconds. A segment of the path that is empty, `.` or `..` throws `ArgumentException`.

`GetDraftAsync` reads one entry from the Management API, as its draft unless the query asks for another status. Its `PublishGate` says whether the draft may be published now, and when `Open` is false why not and whether the caller may publish past it. A query with fields, a list and every other read leave it null, and no write sends it. `PublishAsync` with `PublishOptions` publishes past a closed gate, for a caller who may:

```csharp
var draft = await client.GetDraftAsync<Article>(id);
if (draft.PublishGate is { Open: false, CanBypass: true })
{
    await client.PublishAsync<Article>(id, new PublishOptions(BypassGate: true));
}
```

Its `RefusedSchedule` is there when the last schedule of the entry was refused at its time, for a caller who may update the entry: `Action` is `publish` or `unpublish`, `At` when it was refused, and `Codes` why, such as `FCMS2413` and the code of the gate. It is null otherwise, and where `PublishGate` is.

A content type may have a field of its own called `publishGate` or `refusedSchedule`. Its generated class then has the field in place of this member.

A content type [defined at run time](https://github.com/fluentcms/FluentCMS/blob/main/docs/runtime-content-types.md) is read and written by its name, with a class of your own derived from `Entry`, such as `GetAsync<Talk>("talk", id)`. No new build of the host is needed, and a client generated earlier keeps working after a change that only adds. To get typed classes for it, run `generate` again.

`fluentcms generate csharp --url https://cms.example.com` writes the entry classes and field builders of an instance's schema, and that code compiles against this package. `@fluentcms/client` is the same client for TypeScript.
