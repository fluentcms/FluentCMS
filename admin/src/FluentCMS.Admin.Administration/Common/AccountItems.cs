using System.Text.Json;
using FluentCMS.Admin.Api;

namespace FluentCMS.Admin.Administration.Common;

// A sign-in of a user or a member through a client, as SessionsCard lists it.
public sealed record SessionItem(Guid Id, string? ClientId, string? ClientName, DateTimeOffset? CreatedAt);

// An external login of a user or a member, as LoginsCard lists it, removed by its provider.
public sealed record LoginItem(string Provider, string? DisplayName);

internal static class CommonProblems
{
    // What a call may throw: a problem, or a server that did not answer or answered nonsense.
    public static bool IsFailure(Exception exception) =>
        exception is ApiProblemException or HttpRequestException or TaskCanceledException or JsonException;
}
