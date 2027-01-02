namespace FluentCMS.Core.Content;

internal static class ContentErrorCodes
{
    public const string DuplicateBlockId = "FCMS1407";
    public const string SingletonExists = "FCMS2401";
    public const string NotPublished = "FCMS2402";
    public const string DraftMovedByHook = "FCMS2405";
    public const string NotScheduled = "FCMS2406";
    public const string ScheduleNotInFuture = "FCMS2407";
    public const string NonexistentLocalTime = "FCMS2408";
    public const string ScheduledDraftChanged = "FCMS2409";
    public const string HookTimedOut = "FCMS2410";
    public const string EntryBusy = "FCMS2411";
    public const string EntryGone = "FCMS2412";
    public const string PublishGateClosed = "FCMS2413";
    public const string PublishGateNotAsked = "FCMS2414";
    public const string AutosaveOff = "FCMS2415";
    public const string RuntimeTypesNotTaken = "FCMS2416";
}
