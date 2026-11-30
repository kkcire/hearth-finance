namespace Hearth.Domain.ValueObjects;

/// <summary>
/// Category of a purely time-derived domain notification.
/// </summary>
public enum NotificationKind
{
    PendingFixedIncome = 0,
    PendingFixedExpense = 1,
    CreditCardInvoiceDueSoon = 2,
    CreditCardCycleClosingSoon = 3,
    CategoryBudgetExceeded = 4,
    CategoryBudgetNearLimit = 5,
}
