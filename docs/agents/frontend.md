# Scaffold a frontend on the Delivery API

Steps for a coding agent, or a person, building a front end that reads published content from a FluentCMS host, with the TypeScript client `@fluentcms/client` or the C# client `FluentCMS.Client`. Both read the Delivery API, `/api/delivery/v1/<type>`, with types generated from the host's schema. The examples use a host `MyCms` made with `dotnet new fluentcms --sample blog`, running in Development; use your own names.

For a Next.js site, start from the official starter, [fluentcms/starter-nextjs](https://github.com/fluentcms/starter-nextjs): a Next.js 16 app with the App Router that shows the Blog sample's articles in two locales, previews drafts in the admin's preview pane and revalidates its cache on a webhook. Take it with "Use this template" on GitHub, or run `npx create-next-app --example https://github.com/fluentcms/starter-nextjs my-site`.

For a Blazor site, start from the official starter, [fluentcms/starter-blazor](https://github.com/fluentcms/starter-blazor): a Blazor Web App on .NET 10 with static server-side rendering only, which reads through `FluentCMS.Client` and shows the Blog sample's articles in two locales, previews drafts in the admin's preview pane and evicts its output cache on a webhook. Take it with "Use this template" on GitHub, or clone it.

For a .NET site of your own, Blazor or Razor Pages and MVC, add `FluentCMS.Rendering` beside the client: it renders rich text with its links and images, images with `srcset`, the SEO head, draft preview, and a sitemap and robots. It needs `FluentCms:Rendering:Origin`, `MediaUrl` and `Locales`, and a route for each type the site shows ([Render content in a .NET frontend](../rendering.md)).

## 1. A key for the front end

The Delivery API answers published entries, and only to a caller whose role may read the type. Make a key of the class `delivery` in the host's folder, once the host has started once (or after `dotnet fluentcms migrate`):

```bash
dotnet tool restore
dotnet fluentcms apikey create --name website --class delivery --role Editor --no-build --environment Development
```

The key is printed once. Keep it out of the code and out of the browser: a server-side front end reads it from its environment, here `FLUENTCMS_KEY`, and sends it as `Authorization: ApiKey <key>`. `--role` names the role whose reads the key has, such as `Editor`, or a role of your own that may read only the types the site shows. A page in the browser that calls the API itself needs its origin under `FluentCms:Security:Cors:Delivery:AllowedOrigins` of the host ([host configuration](../host-configuration.md)).

In Development the host serves HTTP on `http://localhost:5080` beside HTTPS on `https://localhost:5443`; the examples use HTTP, which needs no trusted certificate. Use HTTPS outside Development.

## 2a. TypeScript

Generate the module of the schema. In the host's folder, from the host project without starting it:

```bash
dotnet fluentcms generate typescript --output ../web/src/cms
```

Or from a running instance, with a management key in `FLUENTCMS_TOKEN`: `dotnet fluentcms generate typescript --url http://localhost:5080 --output ../web/src/cms`. Either writes `src/cms/fluentcms.ts`, which imports `@fluentcms/client`. Do not edit it; generate it again after each change of the content types.

Make the project in `../web`, with the client at the version of the host's FluentCMS packages (the `Version` of `FluentCMS.Core` in the host's project file):

```bash
cd ../web
npm init -y
npm pkg set type=module
npm install --save-exact @fluentcms/client@<version> typescript @types/node
```

`tsconfig.json`:

```json
{
  "compilerOptions": {
    "target": "es2022",
    "module": "nodenext",
    "moduleResolution": "nodenext",
    "lib": ["es2022", "dom"],
    "types": ["node"],
    "strict": true,
    "rootDir": "src",
    "outDir": "dist"
  },
  "include": ["src"]
}
```

`src/main.ts`:

```ts
import { ArticleFields, createClient } from "./cms/fluentcms.js";

const cms = createClient({
  baseUrl: "http://localhost:5080/",
  headers: { Authorization: `ApiKey ${process.env.FLUENTCMS_KEY}` },
});

const page = await cms.article.list({
  filter: ArticleFields.title.contains("FluentCMS"),
  sort: ArticleFields.publishedOn.descending(),
  pageSize: 10,
});
for (const article of page.items) {
  console.log(article.title, article.slug);
}

const welcome = await cms.article.getBy("slug", "welcome-to-fluentcms");
console.log(welcome.title);
```

Build, and run with the key in the environment:

```bash
npx tsc -p tsconfig.json
FLUENTCMS_KEY=<key> node dist/main.js
```

`createClient` has a member per collection, with `list`, `get` and `getBy`, and per singleton, with `get`. A call that the API refuses throws `FluentCmsProblem` with its `status` and `code`. The [client's README](../../clients/typescript/README.md) has the options, such as `timeoutMs` and a `signal` per call.

## 2b. C\#

Make the project and add the client at the version of the host's FluentCMS packages:

```bash
dotnet new console -n CmsReader -o ../CmsReader
dotnet add ../CmsReader package FluentCMS.Client --version <version>
dotnet fluentcms generate csharp --namespace CmsReader.Cms --output ../CmsReader/Cms
```

Keep it out of the folder of the TypeScript example: on Windows and macOS, `../web` and `../Web` are one folder.

`generate csharp` writes a class per content type, component and block, and a `<Type>Fields` class of typed filters and sorts, into `../CmsReader/Cms`, and removes the files it wrote before and no longer generates. Do not edit them; generate them again after each change of the content types.

`../CmsReader/Program.cs`:

```csharp
using System.Net.Http.Headers;
using CmsReader.Cms;
using FluentCMS.Client;

using var http = new HttpClient { BaseAddress = new Uri("http://localhost:5080/") };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", Environment.GetEnvironmentVariable("FLUENTCMS_KEY"));
var cms = new FluentCmsClient(http);

var page = await cms.ListAsync<Article>(new ContentQuery
{
    Filter = ArticleFields.Title.Contains("FluentCMS"),
    Sort = [ArticleFields.PublishedOn.Descending()],
    PageSize = 10,
});
foreach (var article in page.Items)
{
    Console.WriteLine($"{article.Title} {article.Slug}");
}

var welcome = await cms.GetByAsync<Article>("slug", "welcome-to-fluentcms");
Console.WriteLine(welcome.Title);
```

```bash
FLUENTCMS_KEY=<key> dotnet run --project ../CmsReader
```

`FluentCmsClient` takes the `HttpClient` you give it, so in an ASP.NET Core front end register it with `AddHttpClient` and set the base address and the key there. A call that the API refuses throws `FluentCmsProblemException` with its `Status` and `Code`. `GetSingletonAsync<T>` reads a singleton, and `ContentQuery` takes `Locale`, `Populate` and `Fields` too.

## 3. Drafts and other options

- **Locales.** A localized type is read in the site's default locale unless the query names `locale`, and an entry says in `fallbacks` which fields came from another locale.
- **Relations.** A relation answers its id unless the query names it in `populate`.
- **Drafts.** A preview of a draft uses a key of the class `preview`, or a preview token that the Management API mints for one entry ([host configuration](../host-configuration.md)). On .NET, `FluentCMS.Rendering` maps the endpoints the admin's preview pane opens ([Preview drafts](../rendering.md#preview-drafts)).

## Done when

- The generated module or classes compile against the client at the host's version.
- The front end lists entries and reads one by slug from the running host with its delivery key.
- No key is in the source or in what the browser downloads.
