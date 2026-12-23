namespace FluentCMS.Plugins.Workflows.Admin;

// The unread notifications among those read so far. More says that older ones may be unread too.
public sealed record UnreadCount(int Count, bool More);
