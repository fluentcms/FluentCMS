using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FluentCMS.Admin.EndToEnd;

// A content type that a case needs and does not build in the browser, made and deleted over the Management API, so that no
// other case finds it.
internal static class RuntimeTypes
{
    public static async Task MakeAsync(HttpClient api, string name, CancellationToken token)
    {
        var types = (await api.GetFromJsonAsync<JsonObject>("api/management/v1/types", token))!;
        var type = new { name, fields = new[] { new { name = "title", type = "text" } } };
        using var made = await api.PostAsJsonAsync("api/management/v1/types", new { version = types["version"], definitions = new { collections = new[] { type } } }, token);
        made.EnsureSuccessStatusCode();
    }

    public static async Task DeleteAsync(HttpClient api, string name, CancellationToken token)
    {
        var types = (await api.GetFromJsonAsync<JsonObject>("api/management/v1/types", token))!;
        using var retired = await api.PostAsJsonAsync($"api/management/v1/types/{name}/retire", new { version = types["version"] }, token);
        retired.EnsureSuccessStatusCode();
        var version = (await retired.Content.ReadFromJsonAsync<JsonObject>(token))!["version"];
        using var deleted = await api.DeleteAsync(new Uri($"api/management/v1/types/{name}?version={version}&confirm={name}", UriKind.Relative), token);
        deleted.EnsureSuccessStatusCode();
    }
}
