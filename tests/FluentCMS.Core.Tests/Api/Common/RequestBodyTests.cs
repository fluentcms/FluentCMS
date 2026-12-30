using System.Text;
using FluentCMS.Core.Api.Common;
using Microsoft.AspNetCore.Http;
using Shouldly;
using Xunit;

namespace FluentCMS.Core.Tests.Api.Common;

public sealed class RequestBodyTests
{
    // Half a surrogate pair is no text, so a name with one cannot be compared with the others or stored (#4281).
    [Theory]
    [InlineData("""{ "a\ud800": 1 }""")]
    [InlineData("""{ "a\udc00": 1, "b": 2 }""")]
    [InlineData("""{ "a": { "b\ud800": 1 } }""")]
    [InlineData("""{ "a": [ { "b\ud800": 1 } ] }""")]
    public async Task ANameWithHalfASurrogatePairIsBadInput(string json) =>
        (await Should.ThrowAsync<BadHttpRequestException>(() => RequestBody.ObjectAsync(Request(json)))).StatusCode.ShouldBe(StatusCodes.Status400BadRequest);

    [Fact]
    public async Task ANameWithAWholeSurrogatePairIsRead() =>
        (await RequestBody.ObjectAsync(Request("""{ "a\ud83d\ude00": 1 }"""))).GetProperty("a\U0001F600").GetInt32().ShouldBe(1);

    private static HttpRequest Request(string json)
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "application/json";
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return request;
    }
}
