namespace FluentCMS.Publishing;

/// <summary>
/// Decides whether a draft may be published, such as only after a review. Every registered gate is asked, in the order of
/// registration, wherever an entry can be published: a publish, each item of a bulk publish, a schedule of a publish when it
/// is made or moved, and the job that runs it. A closed gate refuses the publish with <see cref="PublishGateClosedException"/>.
/// It is not asked for an unpublish, a discard, a restore, a delete or an import. The Management read of one entry asks too, to
/// tell the caller whether a publish would be let through.
/// </summary>
/// <remarks>
/// Register a gate as a service, usually scoped. It belongs to the plugin whose assembly defines it, as a hook does, and is not
/// asked in a site where that plugin is disabled. It runs inside the transaction of the publish and is held to the time limit of
/// a hook, so it reads what it needs and writes nothing. It is not asked again for a change that a before-publish hook makes.
/// </remarks>
public interface IPublishGate
{
    /// <summary>Answers for one version of the draft of one locale.</summary>
    /// <param name="context">What would be published, and by whom.</param>
    /// <param name="cancellationToken">A token to cancel the work, also cancelled when the gate runs past its time.</param>
    /// <returns><see cref="PublishGateResult.Open"/>, or a result of <see cref="PublishGateResult.Closed"/>.</returns>
    ValueTask<PublishGateResult> CheckAsync(PublishGateContext context, CancellationToken cancellationToken);
}
