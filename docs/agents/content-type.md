# Scaffold a content type

Steps for a coding agent, or a person, adding a content type to a host made with `dotnet new fluentcms`. Each command runs in the host's folder. The examples name the host `MyCms` and the new type `product`; use your own names.

## 1. Write the class

A content type is a class derived from `ContentItem` and marked `[Collection]` (many entries) or `[Singleton]` (one entry). Every field is a property with an attribute of `FluentCMS.Schema` that says its field type. Put the class under `Content/`, beside `Article.cs`; any folder of the project works, since every marked class of the assembly is a type.

`Content/Product.cs`:

```csharp
using FluentCMS.Media;
using FluentCMS.Schema;

namespace MyCms.Content;

[Collection("product")]
public sealed class Product : ContentItem
{
    [Text(MaxLength = 200), Required, Searchable]
    public string Name { get; set; } = "";

    [Slug(Source = nameof(Name)), Unique]
    public string Slug { get; set; } = "";

    [RichText]
    public RichText Description { get; set; } = RichText.Empty;

    [Decimal(Precision = 10, Scale = 2), Indexed]
    public decimal? Price { get; set; }

    [Boolean]
    public bool InStock { get; set; }

    [Media(Accept = ["image/*"])]
    public MediaRef? Image { get; set; }
}
```

- The name in `[Collection("product")]` is the type's name in the routes and the tables (`/api/delivery/v1/product`, `cms_product`): lower kebab case, at most 64 characters. A field's name in the API is the camel case of its property (`inStock`).
- Field types: `[Text]`, `[LongText]`, `[RichText]`, `[Slug]`, `[Email]`, `[Url]`, `[Integer]`, `[Decimal]`, `[Boolean]`, `[Date]`, `[DateTime]`, `[Select]` (on an enum), `[Json]`, `[Relation]` (on `Ref<T>` or `RefList<T>`), `[Media]` (on `MediaRef?`, from the media plugin the template adds), `[Component]` and `[Blocks]`.
- `[Decimal(Precision = 10, Scale = 2)]` fixes the column's digits; a precision without a scale means scale 0, so the field takes whole numbers only. With neither, the database provider decides: PostgreSQL and SQLite keep any decimal, and SQL Server's column is `decimal(18,2)`, so there the field refuses a third decimal place or a 17th digit before the point rather than round it. A filter compares the value it is given with all its digits, so `eq 1.2345` matches no stored value there. Give a field that needs more places a precision and scale.
- Rules and options: `[Required]`, `[Unique]`, `[Indexed]`, `[Searchable]`, `[Localizable]` (with `Localized = true` on the type), `[Length]`, `[Range]`, `[RegularExpression]`, `[DefaultValue]`, `[Hidden]`, `[ReadOnly]`, `[VisibleWhen]` and `[RequiredWhen]`.
- A reusable group of fields is a class marked `[Component("name")]`, and a block of a block list one marked `[Block("name")]`; the Blog sample of `dotnet new fluentcms --sample blog` has both (`Seo.cs`, `Blocks.cs`). A rich text field names the blocks an author may insert into it, as `[RichText(Blocks = [typeof(CalloutBlock)])]` does on the sample's `Article.Body`; without `Blocks` it takes none.

## 2. Build

```bash
dotnet build
```

The analyzers report a wrong attribute as an `FCMS0xxx` error of the build ([analyzer rules](../analyzers.md)), such as a class with both `[Collection]` and `[Singleton]`, or a collection that does not derive from `ContentItem`. The source generator writes `ProductFields`, the typed filter and sort builder of the type, for host code such as `ProductFields.Name.Contains("lamp")`.

## 3. Make its tables

On SQLite in Development, start the host: schema sync makes `cms_product` and adds the column of each new field.

```bash
dotnet run
```

A change that schema sync cannot apply, such as a required field added to a table with rows, is logged as a warning and not applied: delete `fluentcms.db` and start again.

On PostgreSQL or SQL Server, and for any database that a deployment makes, add a content migration and apply it, with the host stopped, then start it:

```bash
dotnet tool restore
dotnet fluentcms migrations add AddProduct
dotnet fluentcms migrate --environment Development
dotnet run
```

`migrations add` writes `Migrations/Content/<time>_AddProduct.cs` for the host's provider, with what changed since the newest migration: the first one holds every type of the host, not only the new one. It refuses a change that loses data, a removed field among them, unless you pass `--allow-destructive`. To rename a field and keep its values, rename the property and add `[FormerNames("oldName")]` to it.

On SQLite, `migrate` fails on a `fluentcms.db` that schema sync made, with `table "cms_article" already exists`, since that file has no content history. Delete the file, and with it its content, to make it again from the migrations ([content migrations](../content-migrations.md)).

## 4. Try it

With the host running, make a management key in a second shell, then write, publish and read an entry. The host serves HTTP on `http://localhost:5080` in Development:

```bash
dotnet fluentcms apikey create --name agent --class management --role "Super Admin" --no-build --environment Development
```

```bash
curl -X POST http://localhost:5080/api/management/v1/content/product -H "Authorization: ApiKey <key>" -H "Content-Type: application/json" -d '{"name":"Desk lamp","slug":"desk-lamp","price":19.5,"inStock":true}'
curl -X POST http://localhost:5080/api/management/v1/content/product/<id>/publish -H "Authorization: ApiKey <key>"
curl http://localhost:5080/api/delivery/v1/product/by/slug/desk-lamp -H "Authorization: ApiKey <key>"
```

The `POST` answers the entry with its `id`, which the publish names. The Delivery API answers published entries only, and only to a caller whose role may read the type. A front end uses a key of the class `delivery` ([the frontend guide](frontend.md)).

## 5. Update generated types

A front end or a .NET client that reads the host has types generated from its schema. Generate them again after each change of a type:

```bash
dotnet fluentcms generate typescript --output ../web/src/cms
dotnet fluentcms generate csharp --namespace MyApp.Cms --output ../MyApp/Cms
```

## 6. Test it

A test project of its own, beside the host's folder rather than inside it (a project folder compiles every `.cs` file under it), boots the type in process on SQLite with `FluentCmsTestHost` of the `FluentCMS.Testing` package, at the version of the host's FluentCMS packages. In `../MyCms.Tests`:

Three files. `MyCms.Tests.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="FluentCMS.Testing" Version="<the host's FluentCMS version>" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.11.0" />
    <PackageReference Include="xunit.v3" Version="4.0.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="4.0.1" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="../MyCms/MyCms.csproj" />
  </ItemGroup>

</Project>
```

`ProductTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using FluentCMS.Testing;
using MyCms.Content;
using Xunit;

namespace MyCms.Tests;

public sealed class ProductTests : IAsyncDisposable
{
    private readonly FluentCmsTestHost _host = new FluentCmsTestHost().WithContentTypes<Product>();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task APublishedProductIsDelivered()
    {
        var token = TestContext.Current.CancellationToken;
        using var client = _host.AsKey(await _host.CreateApiKeyAsync(ApiKeyClass.Management, "Super Admin", cancellationToken: token));

        using var created = await client.PostAsJsonAsync("/api/management/v1/content/product", new { name = "Desk lamp", slug = "desk-lamp" }, token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<Dictionary<string, object>>(token))!["id"];
        using var published = await client.PostAsync($"/api/management/v1/content/product/{id}/publish", null, token);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);

        using var delivered = await client.GetAsync("/api/delivery/v1/product/by/slug/desk-lamp", token);
        Assert.Equal(HttpStatusCode.OK, delivered.StatusCode);
    }
}
```

`global.json`, which runs the tests on the Microsoft Testing Platform, as `dotnet test` of the .NET 10 SDK needs for xUnit v3:

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

```bash
cd ../MyCms.Tests
dotnet test
```

`dotnet test` reads `global.json` from the folder it runs in and the folders above, so run it in `MyCms.Tests`. The test packages are those of the plugin template's test project.

## Done when

- `dotnet build` passes with no `FCMS` error.
- The host starts, and `GET /api/delivery/v1/product` answers 200 to a key that may read it.
- On a server database, `dotnet fluentcms migrate --check --environment Development` exits with 0.
- Generated types are regenerated and the front end still builds.
