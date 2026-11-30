namespace Hearth.Domain.ValueObjects;

/// <summary>
/// Severity level for a derived domain notification, ordered from most urgent to informational.
/// </summary>
public enum NotificationSeverity
{
    Danger = 0,
    Warning = 1,
    Info = 2,
}
