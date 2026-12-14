using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Bunit;
using FluentCMS.Admin;
using FluentCMS.Admin.Api;
using FluentCMS.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace FluentCMS.Plugins.Search.Admin.Tests;

// The half's page with the admin's services it injects: POST /search/rebuild behind IManagementApi, which answers the job it
// queued, the schema of the site, the shell's context with what the caller holds for the instance, and the toasts it raised.
public abstract class SearchTestContext : BunitContext
{
    internal static readonly Guid RebuildJob = new("0193a1b2-0000-7000-8000-0000000000b9");

    protected SearchTestContext()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFluentCmsComponents();
        Services.AddLocalization();
        Services.AddSingleton<IManagementApi>(Server);
        Services.AddSingleton<IAdminSchema>(Schema);
        Services.AddSingleton<IAdminContext>(Admin);
        Services.AddSingleton<IFlToastService>(Toasts);
        SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
    }

    internal FakeSearch Server { get; } = new();

    internal FakeSchema Schema { get; } = new();

    internal FakeAdminContext Admin { get; } = new();

    internal FakeToasts Toasts { get; } = new();

    internal static ApiProblemException Problem(int status, string code) => new(new ApiProblem { Status = status, Code = code });
}

// The schema of the site: a type with searchable fields, one with none, and one named for display.
internal sealed class FakeSchema : IAdminSchema
{
    // The app's ContentType.{name} texts the shell would read, by type name.
    public Dictionary<string, string> AppTexts { get; } = new(StringComparer.Ordinal);

    public string TypeLabel(SchemaTypeDescription type) =>
        AppTexts.TryGetValue(type.Name, out var text) ? text
            : !string.IsNullOrWhiteSpace(type.DisplayName) ? type.DisplayName
            : Readable(type.Name);

    // As AdminLabels.Readable of the shell: the words of a kebab-case name, trimmed, with a capital first letter.
    private static string Readable(string name) =>
        name.Replace('-', ' ').Trim() is { Length: > 0 } words ? char.ToUpperInvariant(words[0]) + words[1..] : name;

    public bool Fails { get; set; }

    public bool NoneSearchable { get; set; }

    public TaskCompletionSource? Hold { get; set; }

    public async Task<SchemaDescription> GetSchemaAsync(CancellationToken cancellationToken = default)
    {
        await (Hold?.Task ?? Task.CompletedTask);
        if (Fails)
        {
            throw new HttpRequestException("The server did not answer.");
        }

        return new SchemaDescription
        {
            Types =
            [
                Type("article", null, Field("title", !NoneSearchable), Field("summary", false), Field("bodyText", !NoneSearchable)),
                Type("settings", null, Field("title", false)),
                Type("product", "Product page", Field("name", !NoneSearchable, "Product name")),
            ],
            Components = [],
            Blocks = [],
        };
    }

    private static SchemaTypeDescription Type(string name, string? displayName, params SchemaFieldDescription[] fields) => new()
    {
        Name = name,
        Kind = "collection",
        DisplayName = displayName,
        Fields = fields,
    };

    private static SchemaFieldDescription Field(string name, bool searchable, string? label = null) => new()
    {
        Name = name,
        Type = "text",
        Validation = new FieldValidationDescription(),
        Searchable = searchable,
        Display = label is null ? null : new FieldDisplayDescription { Label = label },
    };
}

internal sealed class FakeAdminContext : IAdminContext, IAdminAccess
{
    public MeResponse? User => null;

    public MySiteInfo? Site => null;

    public string? ContentLocale => "en";

    public IAdminAccess Access => this;

    // The permissions the caller holds for the instance.
    public HashSet<string> ForInstance { get; } = [];

    public event Action? Changed;

    public bool Allows(string permission) => true;

    public bool AllowsForInstance(string permission) => ForInstance.Contains(permission);

    public bool AllowsForSomeResources(string permission) => Allows(permission);

    public TypeAccessInfo? ForType(string type) => null;

    public Task ReadSitesAsync(Guid? gone = null)
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }
}

internal sealed class FakeToasts : IFlToastService
{
    public List<FlToastMessage> Shown { get; } = [];

    public long Show(FlToastMessage message)
    {
        Shown.Add(message);
        return Shown.Count;
    }

    public bool Dismiss(long id) => false;

    public bool Announce(string message, bool assertive = false) => false;
}

// POST /search/rebuild as the server answers it: the job it queued, or the problem Refuse gives.
internal sealed class FakeSearch : IManagementApi
{
    public List<ApiRequest> Requests { get; } = [];

    public Func<ApiRequest, Exception?>? Refuse { get; set; }

    public TaskCompletionSource? Hold { get; set; }

    public async Task<ApiResponse<T>> SendAsync<T>(ApiRequest request, JsonTypeInfo<T> answer, CancellationToken cancellationToken)
    {
        await Task.Yield();
        Requests.Add(request);
        await (Hold?.Task ?? Task.CompletedTask);
        if (Refuse?.Invoke(request) is { } refused)
        {
            throw refused;
        }

        if (request.Method != HttpMethod.Post || request.Path != "search/rebuild")
        {
            throw new InvalidOperationException($"No answer for {request.Method} {request.Path}.");
        }

        return new ApiResponse<T>(HttpStatusCode.Accepted, null, new JsonObject { ["jobId"] = SearchTestContext.RebuildJob }.Deserialize(answer)!);
    }

    public Task<ApiResponse> SendAsync(ApiRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException($"No answer for {request.Method} {request.Path}.");
}
