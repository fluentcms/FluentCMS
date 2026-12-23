using FluentCMS.Events;

namespace FluentCMS.Core.Content;

// A publish or a schedule of one went past a closed gate. It is for the activity log and is not in the SDK, so no plugin or
// webhook subscribes to it. Permission is null when the gate names none, which only the system principal gets past.
internal sealed record PublishGateBypassedEvent(string Type, Guid EntryId, string Locale, int Version, string Gate, string? Permission, string Operation) : EntryEvent(Type, EntryId, Locale, Version);
