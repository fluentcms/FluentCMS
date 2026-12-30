using FluentCMS.Core.Api.OpenApi;
using FluentCMS.Core.DependencyInjection;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Caching;

public class CachedSchemaTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AResponseDuringWhichTheSchemaWasReplacedIsNotKept(bool replaced)
    {
        var accessor = new SchemaAccessor(Model("first"));
        await using var services = new ServiceCollection()
            .AddTransient(_ => accessor.Current)
            .AddSingleton(new PublicOrigin())
            .BuildServiceProvider();
        var context = new OutputCacheContext { HttpContext = new DefaultHttpContext { RequestServices = services, Request = { Method = HttpMethods.Get } } };
        IOutputCachePolicy policy = OpenApiDocumentCachePolicy.Instance;

        await policy.CacheRequestAsync(context, TestContext.Current.CancellationToken);
        if (replaced)
        {
            accessor.Swap(Model("second"));
        }

        await policy.ServeResponseAsync(context, TestContext.Current.CancellationToken);

        context.AllowCacheStorage.ShouldBe(!replaced);
    }

    private static SchemaModel Model(string name) => new SchemaBuilder().AddCollection(name, type => type.Field("title", FieldTypeNames.Text)).Build();
}
