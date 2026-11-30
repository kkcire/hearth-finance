namespace Hearth.Domain.ValueObjects;

/// <summary>
/// Immutable, purely derived domain alert evaluated against a reference date (<c>today</c>).
/// Never persisted; disappears automatically once the underlying domain state is resolved.
/// </summary>
public sealed record DomainNotification(
    NotificationKind Kind,
    NotificationSeverity Severity,
    DateOnly ReferenceDate,
    Guid? EntityId,
    string Subject,
    Money? Amount = null,
    Money? SecondaryAmount = null,
    decimal? Percentage = null,
    int DaysDelta = 0);
