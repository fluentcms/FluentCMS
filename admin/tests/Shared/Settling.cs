using Bunit;
using Microsoft.AspNetCore.Components;

namespace FluentCMS.Admin.Testing;

// Compiled into every admin test project that references bUnit (admin/tests/Directory.Build.targets).
internal static class Settling
{
    // A wait of bUnit lets the test go on from inside the renderer's work, before the renderer has finished it, and an
    // event raised meanwhile is queued: Click returns before the page has handled it, and a handler found in the markup
    // may be gone once the renderer is done. The page is read and acted on once the renderer is idle.
    public static void Settle<T>(this IRenderedComponent<T> cut)
        where T : IComponent =>
        cut.InvokeAsync(() => { }).GetAwaiter().GetResult();
}
