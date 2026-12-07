namespace FluentCMS.Admin.Administration.Common;

// Where the read of the page of one record stands, as RecordPageState draws it.
public enum RecordState
{
    Loading,
    Ready,
    NotFound,
    Failed,

    // The caller may not see the record, as a key above its reach.
    Forbidden,
}
