using FluentCMS.Core.Schema;
using FluentCMS.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Core.Api.Common;

// The schema hash in the key of a kept response, so that no copy is served under another schema than it was made for.
internal static class CachedSchema
{
    private const string Key = "schema";

    public static void Vary(OutputCacheContext context) => context.CacheVaryByRules.VaryByValues[Key] = Hash(context.HttpContext);

    // Whether the schema was replaced after the key was made, so that the response may be of the new one under the hash of the old.
    public static bool Replaced(OutputCacheContext context) => context.CacheVaryByRules.VaryByValues[Key] != Hash(context.HttpContext);

    private static string Hash(HttpContext http) => SchemaSnapshot.Of(http.RequestServices.GetRequiredService<SchemaModel>()).Hash;
}
