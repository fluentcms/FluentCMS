using FluentCMS.Core.Storage;

namespace FluentCMS.Core.Content;

// The newest definitions of the types defined at run time are not in force here: this build cannot take them, as an older build
// in a rolling deployment, or the instance has failed to follow them for too long. What changed in them cannot be known, so no
// entry of any such type is written on the model of before: other instances would take its index rows for whole. Nothing was
// changed, and another instance can do it.
internal sealed class RuntimeTypesNotTakenException() : Exception(
    "This instance works with an older version of the content types than the newest one, so it cannot save entries of the types defined at run time. Nothing was changed; try it again in a moment.")
{
    // The retry is for another instance, or for this one's successor.
    public const int RetryAfterSeconds = 5;
}

internal sealed class RuntimeTypeWrites(CmsDbContext context, RuntimeSchemaKeeper keeper)
{
    public async Task EnsureAsync(CancellationToken cancellationToken)
    {
        if (!await keeper.MayWriteAsync(context, cancellationToken))
        {
            throw new RuntimeTypesNotTakenException();
        }
    }
}
