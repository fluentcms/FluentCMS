using System.Diagnostics;

namespace FluentCMS.Plugins.Tests;

// Compiled into the AI assist tests too. A test that waits for what a call does on its way, such as its request reaching a
// stand-in, waits for the call as well: one that ended without it, refused or failed on a loaded machine, would otherwise
// leave the test waiting for ever, with no CPU and no name.
internal static class Waiting
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static async Task DuringAsync(this Task reached, Task call, CancellationToken cancellationToken)
    {
        await Task.WhenAny(reached, call).WaitAsync(Patience, cancellationToken);
        if (reached.IsCompleted)
        {
            await reached;
            return;
        }

        await call;
        var answer = call is Task<HttpResponseMessage> { Result: var response }
            ? $" It answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(cancellationToken)}"
            : "";
        throw new UnreachableException($"The call ended before it did what the test waits for.{answer}");
    }

    public static Task WithinPatienceAsync(this Task task, CancellationToken cancellationToken) => task.WaitAsync(Patience, cancellationToken);
}
