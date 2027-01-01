# @fluentcms/client

A minimal typed client for [FluentCMS](https://github.com/fluentcms/FluentCMS), a headless CMS for .NET: Delivery reads, content management, typed filters, paging and the problems the API answers. It is ES modules over `fetch`, with no runtime dependency.

`fluentcms generate typescript --url https://cms.example.com --output src/cms` writes the types and field builders of an instance's schema, and that module imports this package:

```ts
import { ArticleFields, createClient } from "./cms/fluentcms.js";

const cms = createClient({ baseUrl: "https://cms.example.com/" });
```

In a filter, `contains` and `startsWith` of a text field take a text of at most 4,000 characters. The API refuses a longer one with 400 and `FCMS2207`, and any value that holds the character U+0000 with 400 and `FCMS2204`.

An answer that is not a success throws `FluentCmsProblem` with the status and, for a problem of the API, its `code`. A success whose body is not JSON, such as a page of a proxy, throws it too, with no code and the detail `The answer is not JSON.`, and so does an empty answer, a 204 or `null` where the call returns a result; only `delete` answers `undefined`. A 429 or a 503 has the server's `Retry-After`, in seconds, as `retryAfter`. A `Retry-After` that is a date is read against the answer's `Date`, which a browser hides from a page on another origin, since CORS does not expose it; there `retryAfter` is known only for the seconds the API sends. A segment of the path that is empty, `.` or `..` throws `TypeError`.

Every call takes a `signal` in its last argument, as in `cms.article.list(query, { signal })` or `cms.article.update(id, entry, version, { locale, signal })`, and `timeoutMs` in the options of the client aborts each request that takes longer. Either covers the call from its start: it aborts the resolution of the headers, the request and the read of its answer, and the call rejects with the signal's reason, or a `TimeoutError`.

`getDraft` reads one entry from the Management API, as its draft unless the query asks for another status. Its `publishGate` says whether the draft may be published now, and when `open` is false why not and whether the caller may publish past it. A query with fields, a list and every other read leave it out, and no write sends it. `publish` with `bypassGate` publishes past a closed gate, for a caller who may:

```ts
const draft = await cms.article.getDraft(id);
if (draft.publishGate?.open === false && draft.publishGate.canBypass) {
  await cms.article.publish(id, { bypassGate: true });
}
```

Its `refusedSchedule` is there when the last schedule of the entry was refused at its time, for a caller who may update the entry: `action` is `publish` or `unpublish`, `at` when it was refused, and `codes` why, such as `FCMS2413` and the code of the gate.

A content type with a field of its own called `publishGate` or `refusedSchedule` has that field there instead.

A content type [defined at run time](https://github.com/fluentcms/FluentCMS/blob/main/docs/runtime-content-types.md) is reached by its name, without generated code; run `generate` again to get its types:

```ts
import { FluentCmsClient, type Entry } from "@fluentcms/client";

const talks = new FluentCmsClient({ baseUrl: "https://cms.example.com/" }).collection<Entry & { title?: string }>("talk");
```

`FluentCMS.Client` on nuget.org is the same client for .NET.
