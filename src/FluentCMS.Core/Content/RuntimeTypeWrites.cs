using FluentCMS.Core.Storage;
using FluentCMS.Schema;

namespace FluentCMS.Core.Content;

// The newest definitions of the types defined at run time are not those the caller works with: this build cannot take them, as
// an older build in a rolling deployment, the instance has failed to follow them for too long, or the scope began long before
// them. No entry of any such type is written on the model of before: other instances would take its index rows for whole.
// Nothing was changed, and another instance or a new scope can do it.
internal sealed class RuntimeTypesNotTakenException() : Exception(
    "The content types defined at run time have a newer version than the one this save works with, so it was refused. Nothing was changed; try it again in a moment.")
{
    // The retry is for another instance, or for this one's successor.
    public const int RetryAfterSeconds = 5;
}

internal sealed class RuntimeTypeWrites(CmsDbContext context, RuntimeSchemaKeeper keeper)
{
    public async Task EnsureAsync(SchemaModel model, CancellationToken cancellationToken)
    {
        if (!await keeper.MayWriteAsync(context, model, cancellationToken))
        {
            throw new RuntimeTypesNotTakenException();
        }
    }
}
