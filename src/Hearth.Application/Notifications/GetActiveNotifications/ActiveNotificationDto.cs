using Hearth.Domain.ValueObjects;

namespace Hearth.Application.Notifications.GetActiveNotifications;

public sealed record ActiveNotificationDto(
    NotificationKind Kind,
    NotificationSeverity Severity,
    string Title,
    string Description,
    string TargetUrl,
    DateOnly ReferenceDate);
