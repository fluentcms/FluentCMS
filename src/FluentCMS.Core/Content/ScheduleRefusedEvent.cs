using FluentCMS.Events;

namespace FluentCMS.Core.Content;

// A schedule came due and was refused, by a closed gate for one, so nothing changed and it will not run again. It is for the
// activity log and is not in the SDK, as PublishGateBypassedEvent.
internal sealed record ScheduleRefusedEvent(string Type, Guid EntryId, string Locale, int Version, string Action, IReadOnlyList<string> Codes) : EntryEvent(Type, EntryId, Locale, Version);
