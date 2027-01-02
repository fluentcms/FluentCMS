namespace FluentCMS.Core.Storage;

// Filled by a data provider whose database has schemas and says of a table that it does not exist. SQLite has none.
internal interface IMissingTableErrors
{
    bool IsMissingTable(Exception exception);
}
