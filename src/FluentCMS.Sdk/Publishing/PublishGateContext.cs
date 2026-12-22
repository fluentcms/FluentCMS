using FluentCMS.Content;
using FluentCMS.Sites;

namespace FluentCMS.Publishing;

/// <summary>What an <see cref="IPublishGate"/> is asked about: one version of the draft of one locale of an entry.</summary>
/// <param name="Type">The name of the content type.</param>
/// <param name="EntryId">The id of the entry.</param>
/// <param name="Locale">The locale to publish, or <c>""</c> for a type that is not localized, as in its events.</param>
/// <param name="Site">The site of the operation.</param>
/// <param name="Version">The version of the draft to publish.</param>
/// <param name="Kind">What asks.</param>
/// <param name="Operation">
/// The operation that asks. In a scheduled run its principal is the system and its actor the principal that made the schedule,
/// or none when the system made it.
/// </param>
public sealed record PublishGateContext(string Type, Guid EntryId, string Locale, SiteId Site, int Version, PublishGateOperation Kind, OperationContext Operation);
