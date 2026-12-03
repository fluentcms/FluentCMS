using FluentCMS.Components;

namespace FluentCMS.Admin.Accessibility;

// Hands announcements to the live regions of the component library's toast region, the one pair the app has. Without a
// region, as on the configuration error page, nothing reads them.
internal sealed class Announcer(IFlToastService toasts) : IAnnouncer
{
    public void Announce(string message, AnnouncementPoliteness politeness = AnnouncementPoliteness.Polite)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        toasts.Announce(message, politeness == AnnouncementPoliteness.Assertive);
    }
}
