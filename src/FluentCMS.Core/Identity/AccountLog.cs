using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Identity;

// 90xx, the event ids of the identity family (FCMS30xx); the hosted pages have 9004 and 9012, admin users 9007 and 9024, the lockout's count 9027.
internal static partial class AccountLog
{
    public const int ResetEmailFailedId = 9004;

    [LoggerMessage(EventId = ResetEmailFailedId, EventName = "ResetEmailFailed", Level = LogLevel.Error, Message = "Could not send the password reset email of user {UserId}; the page answered as it does for an unknown address.")]
    public static partial void ResetEmailFailed(ILogger logger, Guid userId, Exception exception);

    public const int CrossNameCollisionId = 9007;

    [LoggerMessage(EventId = CrossNameCollisionId, EventName = "CrossNameCollision", Level = LogLevel.Warning, Message = "The user name of user {NamedUserId} is the email address of user {AddressedUserId}, so a sign-in with it reaches the first; rename one of them.")]
    public static partial void CrossNameCollision(ILogger logger, Guid namedUserId, Guid addressedUserId);

    public const int SessionEndNotRecordedId = 9012;

    [LoggerMessage(EventId = SessionEndNotRecordedId, EventName = "SessionEndNotRecorded", Level = LogLevel.Error, Message = "The activity row of the end of a sign-in of {Pool} {Id} ({Reason}) could not be written ({ExceptionType}, SQLSTATE {SqlState}, error code {ErrorCode}); the sign-in ended without it, and this line is its only trace.")]
    public static partial void SessionEndNotRecorded(ILogger logger, string pool, Guid id, string reason, string? exceptionType, string? sqlState, int? errorCode);

    public const int FailureNotCountedId = 9024;

    [LoggerMessage(EventId = FailureNotCountedId, EventName = "FailureNotCounted", Level = LogLevel.Warning, Message = "A failed sign-in of user {UserId} was not counted towards the lockout: its save lost to other saves of the user on every try ({Errors}).")]
    public static partial void FailureNotCounted(ILogger logger, Guid userId, string errors);

    public const int UnsavedCopyDroppedId = 9027;

    [LoggerMessage(EventId = UnsavedCopyDroppedId, EventName = "UnsavedCopyDropped", Level = LogLevel.Warning, Message = "Another copy of user {UserId} that the request tracked was {State} when the lockout's count read the user again; it was detached, and its changes are not saved.")]
    public static partial void UnsavedCopyDropped(ILogger logger, Guid userId, string state);
}
