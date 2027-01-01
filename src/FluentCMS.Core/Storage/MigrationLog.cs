using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Storage;

internal static partial class MigrationLog
{
    [LoggerMessage(EventId = 9301, Level = LogLevel.Information, Message = "Applying {Count} migrations of the {Stream} stream.")]
    public static partial void ApplyingStream(ILogger logger, int count, string stream);

    [LoggerMessage(EventId = 9302, Level = LogLevel.Information, Message = "Schema sync applied: {Change}.")]
    public static partial void SchemaSyncApplied(ILogger logger, string change);

    [LoggerMessage(EventId = 9303, Level = LogLevel.Warning, Message = "Schema sync did not apply: {Change}. Use a migration, or recreate the development database.")]
    public static partial void SchemaSyncNotApplied(ILogger logger, string change);

    [LoggerMessage(EventId = 9304, Level = LogLevel.Warning, Message = "{Key} is Auto, but schema sync runs only in Development on SQLite, or where the host allows it with AllowSchemaSyncOutsideDevelopment; the content stream applies instead.")]
    public static partial void SchemaSyncRefused(ILogger logger, string key);

    [LoggerMessage(EventId = 9305, Level = LogLevel.Warning, Message = "The {Stream} stream waits for {Lock}; this is logged once, and the wait fails after {Minutes} minutes; {Fix}.")]
    public static partial void WaitingForMigrationsLock(ILogger logger, string stream, string @lock, double minutes, string fix);

    [LoggerMessage(EventId = 9306, Level = LogLevel.Warning, Message = "The {Stream} stream has applied {Migrations} but lacks the indexes {Indexes}. The host starts and its content is whole, but what they serve reads more rows. An applied migration does not run again, so to get them back, run on the database, as the host's database user: {Statements}")]
    public static partial void IndexesMissing(ILogger logger, string stream, string migrations, string indexes, string statements);

    [LoggerMessage(EventId = 9307, Level = LogLevel.Warning, Message = "The release of a migrations lock failed ({ExceptionType}); the outcome of the migration stands, and the lock ends with its database session.")]
    public static partial void MigrationsLockNotReleased(ILogger logger, string exceptionType, Exception exception);

    [LoggerMessage(EventId = 9308, Level = LogLevel.Warning, Message = "The check of the {Stream} stream for missing tables, columns and indexes failed ({ExceptionType}), so the stream is not checked until nothing is pending.")]
    public static partial void PendingStreamCheckFailed(ILogger logger, string stream, string exceptionType, Exception exception);

    [LoggerMessage(EventId = 9309, Level = LogLevel.Information, Message = "The {Stream} stream seems to lack {Names}, but its migration {Migration} {Reason}, so the stream is not checked until nothing is pending.")]
    public static partial void PendingStreamLeft(ILogger logger, string stream, string names, string migration, string reason);

    [LoggerMessage(EventId = 9310, Level = LogLevel.Information, Message = "The database seems to lack a part of its migrations while EF Core's migrations lock is held, the row of __EFMigrationsLock written at {Written}. Another process may be applying a migration, so the check waits for the row to go, up to {Seconds} seconds, and looks again.")]
    public static partial void CheckWaitsForMigration(ILogger logger, string written, double seconds);
}
