using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;

namespace Hearth.Domain.Services;

/// <summary>
/// Pure domain service that derives active notifications for an account on a given <c>today</c>.
/// Evaluates pending fixed incomes, pending fixed expenses, upcoming credit card invoice due/closing
/// dates, and monthly category budget thresholds without reading the system clock or persisting state.
/// </summary>
public static class ActiveNotificationsCalculator
{
    public const int FixedExpenseDueSoonDays = 3;
    public const int InvoiceDueSoonDays = 3;
    public const int CycleClosingSoonDays = 2;
    public const decimal BudgetWarningThresholdPercent = 85m;
    public const decimal BudgetExceededThresholdPercent = 100m;

    public static IReadOnlyList<DomainNotification> Calculate(
        Account account,
        DateOnly today,
        IEnumerable<FixedIncome> fixedIncomes,
        IEnumerable<FixedExpense> fixedExpenses,
        IEnumerable<DirectExpense> directExpenses,
        IEnumerable<CreditCardPurchase> purchases,
        IEnumerable<CategoryBudget> budgets,
        CreditCard? activeCard = null,
        IEnumerable<Category>? categories = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(fixedIncomes);
        ArgumentNullException.ThrowIfNull(fixedExpenses);
        ArgumentNullException.ThrowIfNull(directExpenses);
        ArgumentNullException.ThrowIfNull(purchases);
        ArgumentNullException.ThrowIfNull(budgets);

        var currentMonth = YearMonth.From(today);
        var accountId = account.Id;
        var notifications = new List<DomainNotification>();

        var accountFixedIncomes = fixedIncomes.Where(i => i.AccountId == accountId).ToList();
        var accountFixedExpenses = fixedExpenses.Where(e => e.AccountId == accountId).ToList();
        var accountDirectExpenses = directExpenses.Where(d => d.AccountId == accountId).ToList();
        var accountPurchases = purchases.Where(p => p.AccountId == accountId).ToList();
        var accountBudgets = budgets.Where(b => b.AccountId == accountId).ToList();

        EvaluatePendingFixedIncomes(account, currentMonth, today, accountFixedIncomes, notifications);
        EvaluatePendingFixedExpenses(account, currentMonth, today, accountFixedExpenses, notifications);
        EvaluateCreditCardAlerts(account, currentMonth, today, activeCard, accountPurchases, notifications);
        EvaluateBudgetAlerts(
            account,
            currentMonth,
            today,
            accountBudgets,
            accountDirectExpenses,
            accountFixedExpenses,
            accountPurchases,
            categories,
            notifications);

        return notifications
            .OrderBy(n => n.Severity)
            .ThenBy(n => n.ReferenceDate)
            .ThenBy(n => n.Kind)
            .ThenBy(n => n.Subject, StringComparer.OrdinalIgnoreCase)
            .ToList()
            .AsReadOnly();
    }

    private static void EvaluatePendingFixedIncomes(
        Account account,
        YearMonth currentMonth,
        DateOnly today,
        IReadOnlyCollection<FixedIncome> fixedIncomes,
        List<DomainNotification> notifications)
    {
        if (!account.CanRegisterInMonth(currentMonth))
        {
            return;
        }

        foreach (var income in fixedIncomes)
        {
            var start = income.StartMonth < account.TrackingStartPeriod
                ? account.TrackingStartPeriod
                : income.StartMonth;
            var end = income.EndMonth is { } endMonth && endMonth < currentMonth
                ? endMonth
                : currentMonth;

            if (start > end)
            {
                continue;
            }

            var month = start;
            while (true)
            {
                if (income.IsActiveIn(month) && !income.IsReceivedIn(month))
                {
                    var expectedDate = income.ExpectedDateIn(month);
                    if (expectedDate <= today)
                    {
                        var overdueDays = today.DayNumber - expectedDate.DayNumber;
                        var severity = overdueDays > 0
                            ? NotificationSeverity.Danger
                            : NotificationSeverity.Warning;

                        notifications.Add(new DomainNotification(
                            NotificationKind.PendingFixedIncome,
                            severity,
                            expectedDate,
                            income.Id,
                            income.Description,
                            Amount: income.GetExpectedAmountFor(month),
                            DaysDelta: overdueDays));
                    }
                }

                if (month == end)
                {
                    break;
                }

                month = month.AddMonths(1);
            }
        }
    }

    private static void EvaluatePendingFixedExpenses(
        Account account,
        YearMonth currentMonth,
        DateOnly today,
        IReadOnlyCollection<FixedExpense> fixedExpenses,
        List<DomainNotification> notifications)
    {
        if (!account.CanRegisterInMonth(currentMonth))
        {
            return;
        }

        var dueSoonCutoff = today.AddDays(FixedExpenseDueSoonDays);

        foreach (var expense in fixedExpenses)
        {
            var start = expense.StartMonth < account.TrackingStartPeriod
                ? account.TrackingStartPeriod
                : expense.StartMonth;
            var end = expense.EndMonth is { } endMonth && endMonth < currentMonth
                ? endMonth
                : currentMonth;

            if (start > end)
            {
                continue;
            }

            var month = start;
            while (true)
            {
                if (!expense.IsPaid(month) && expense.AmountIn(month) is { } amount)
                {
                    var dueDate = month.LastDay;
                    if (dueDate <= dueSoonCutoff)
                    {
                        var isOverdue = dueDate < today;
                        var severity = isOverdue
                            ? NotificationSeverity.Danger
                            : NotificationSeverity.Warning;
                        var daysDelta = isOverdue
                            ? today.DayNumber - dueDate.DayNumber
                            : dueDate.DayNumber - today.DayNumber;

                        notifications.Add(new DomainNotification(
                            NotificationKind.PendingFixedExpense,
                            severity,
                            dueDate,
                            expense.Id,
                            expense.Description,
                            Amount: amount,
                            DaysDelta: daysDelta));
                    }
                }

                if (month == end)
                {
                    break;
                }

                month = month.AddMonths(1);
            }
        }
    }

    private static void EvaluateCreditCardAlerts(
        Account account,
        YearMonth currentMonth,
        DateOnly today,
        CreditCard? activeCard,
        IReadOnlyCollection<CreditCardPurchase> purchases,
        List<DomainNotification> notifications)
    {
        var validActiveCard = activeCard is not null
            && activeCard.AccountId == account.Id
            && !activeCard.IsArchived
            ? activeCard
            : null;

        var defaultCardLabel = string.IsNullOrWhiteSpace(validActiveCard?.Name)
            ? "Cartão de crédito"
            : validActiveCard.Name;

        // 1. Closed/unsettled billing cycles with positive balance due within [today, today + 3 days]
        var dueSoonCutoff = today.AddDays(InvoiceDueSoonDays);
        var cycleTotals = purchases
            .SelectMany(purchase => purchase.GetTrackedInstallments(account.TrackingStartDate))
            .GroupBy(installment => (installment.Cycle.ClosingDate, installment.Cycle.DueDate))
            .Select(group => (
                group.Key.ClosingDate,
                group.Key.DueDate,
                Total: Money.Sum(group.Select(i => i.Amount))))
            .Where(item => item.Total > Money.Zero
                           && item.ClosingDate <= today
                           && item.DueDate >= today
                           && item.DueDate <= dueSoonCutoff)
            .OrderBy(item => item.DueDate)
            .ToList();

        foreach (var cycle in cycleTotals)
        {
            var daysUntilDue = cycle.DueDate.DayNumber - today.DayNumber;
            var severity = daysUntilDue == 0
                ? NotificationSeverity.Danger
                : NotificationSeverity.Warning;

            notifications.Add(new DomainNotification(
                NotificationKind.CreditCardInvoiceDueSoon,
                severity,
                cycle.DueDate,
                validActiveCard?.Id,
                defaultCardLabel,
                Amount: cycle.Total,
                DaysDelta: daysUntilDue));
        }

        // 2. Open cycle on active card closing within [today, today + 2 days]
        if (validActiveCard is null)
        {
            return;
        }

        var closingSoonCutoff = today.AddDays(CycleClosingSoonDays);
        var candidateClosingMonths = new List<YearMonth> { currentMonth };
        if (currentMonth < YearMonth.Of(YearMonth.MaxYear, 12))
        {
            candidateClosingMonths.Add(currentMonth.AddMonths(1));
        }

        foreach (var closingMonth in candidateClosingMonths)
        {
            if (!TryCreateClosingCycle(closingMonth, validActiveCard.BillingRule, out var cycle))
            {
                continue;
            }

            if (cycle.ClosingDate < today || cycle.ClosingDate > closingSoonCutoff)
            {
                continue;
            }

            var accumulated = InvoiceCalculator.CalculateByDueMonth(
                account.Id,
                cycle.DueMonth,
                purchases,
                minDueDate: account.TrackingStartDate);

            var daysUntilClose = cycle.ClosingDate.DayNumber - today.DayNumber;

            notifications.Add(new DomainNotification(
                NotificationKind.CreditCardCycleClosingSoon,
                NotificationSeverity.Info,
                cycle.ClosingDate,
                validActiveCard.Id,
                defaultCardLabel,
                Amount: accumulated,
                DaysDelta: daysUntilClose));
        }
    }

    private static void EvaluateBudgetAlerts(
        Account account,
        YearMonth currentMonth,
        DateOnly today,
        IReadOnlyCollection<CategoryBudget> budgets,
        IReadOnlyCollection<DirectExpense> directExpenses,
        IReadOnlyCollection<FixedExpense> fixedExpenses,
        IReadOnlyCollection<CreditCardPurchase> purchases,
        IEnumerable<Category>? categories,
        List<DomainNotification> notifications)
    {
        if (budgets.Count == 0 || !account.CanRegisterInMonth(currentMonth))
        {
            return;
        }

        var categoryNames = categories?.ToDictionary(c => c.Id, c => c.Name)
            ?? new Dictionary<Guid, string>();

        var spending = MonthlyCategorySpendingCalculator.Calculate(
            account,
            currentMonth,
            budgets,
            directExpenses,
            fixedExpenses,
            purchases);

        foreach (var item in spending.Items)
        {
            if (item.BudgetAmount is not { Amount: > 0m } limit)
            {
                continue;
            }

            var spent = item.AmountSpent;
            var isExceeded = spent.Amount >= limit.Amount;
            var isNearLimit = !isExceeded && (spent.Amount * 100m >= limit.Amount * BudgetWarningThresholdPercent);

            if (!isExceeded && !isNearLimit)
            {
                continue;
            }

            var categoryName = categoryNames.TryGetValue(item.CategoryId, out var name)
                ? name
                : "Categoria";

            notifications.Add(new DomainNotification(
                isExceeded ? NotificationKind.CategoryBudgetExceeded : NotificationKind.CategoryBudgetNearLimit,
                isExceeded ? NotificationSeverity.Danger : NotificationSeverity.Warning,
                today,
                item.CategoryId,
                categoryName,
                Amount: spent,
                SecondaryAmount: limit,
                Percentage: item.BudgetUsagePercentage));
        }
    }

    private static bool TryCreateClosingCycle(
        YearMonth closingMonth,
        CardBillingRule rule,
        out BillingCycle cycle)
    {
        try
        {
            cycle = BillingCycle.Closing(closingMonth, rule);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            cycle = null!;
            return false;
        }
    }
}
