using Microsoft.Extensions.Logging;

namespace FluentCMS.Core.Settings;

// Nothing here takes a value of a setting: a log line names the area, the scope and the actor.
internal static partial class SettingsLog
{
    [LoggerMessage(EventId = 9801, Level = LogLevel.Warning, Message = "The stored settings of area '{Area}' for {Scope} cannot be read by the class as it is now; the next level is used instead.")]
    public static partial void Unreadable(ILogger logger, string area, string scope);

    [LoggerMessage(EventId = 9802, Level = LogLevel.Warning, Message = "The stored value of the secret key {Key} of area '{Area}' for {Scope} can no longer be read by the class and was not kept; it takes its code default, or a site inherits it from the instance defaults.")]
    public static partial void SecretDropped(ILogger logger, string area, string key, string scope);

    [LoggerMessage(EventId = 9803, Level = LogLevel.Information, Message = "The settings of area '{Area}' for {Scope} were {Change} by {Actor}.")]
    public static partial void Changed(ILogger logger, string area, string scope, string change, Guid actor);

    [LoggerMessage(EventId = 9804, Level = LogLevel.Warning, Message = "The stored value of the secret key {Key} of area '{Area}' for {Scope} cannot be unprotected with the Data Protection key ring; it takes its code default, and the row keeps it until a write sets the key.")]
    public static partial void SecretNotUnprotected(ILogger logger, string area, string key, string scope);

    [LoggerMessage(EventId = 9805, Level = LogLevel.Warning, Message = "The stored settings could not be checked for secrets that are not protected or that the key ring cannot unprotect ({ExceptionType}).")]
    public static partial void SecretsNotChecked(ILogger logger, string exceptionType);

    [LoggerMessage(EventId = 9806, Level = LogLevel.Information, Message = "The command settings remove-area removed the {Count} stored rows of the settings area '{Area}', which no settings class of the host registers.")]
    public static partial void AreaRemoved(ILogger logger, string area, int count);
}
