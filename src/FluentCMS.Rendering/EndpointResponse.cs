using Microsoft.AspNetCore.Http;

namespace FluentCMS.Rendering;

// What the endpoints that crawlers read answer with.
internal static class EndpointResponse
{
    public const string SitemapPath = "/sitemap.xml";

    public static readonly string[] Reads = [HttpMethods.Get, HttpMethods.Head];

    public static async Task WriteAsync(HttpContext context, string contentType, byte[] body)
    {
        context.Response.ContentType = contentType;
        context.Response.ContentLength = body.Length;
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }
}
