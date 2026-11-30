using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Domain.Services;
using Hearth.Domain.ValueObjects;

namespace Hearth.Application.CategoryBudgets.ListCategoryBudgets;

public sealed class ListCategoryBudgetsHandler
{
    private readonly AccountAccessGuard _accountAccess;
    private readonly ICategoryRepository _categories;
    private readonly ICategoryBudgetRepository _budgets;
    private readonly IDirectExpenseRepository _directExpenses;
    private readonly IFixedExpenseRepository _fixedExpenses;
    private readonly ICreditCardPurchaseRepository _purchases;
    private readonly IClock _clock;

    public ListCategoryBudgetsHandler(
        AccountAccessGuard accountAccess,
        ICategoryRepository categories,
        ICategoryBudgetRepository budgets,
        IDirectExpenseRepository directExpenses,
        IFixedExpenseRepository fixedExpenses,
        ICreditCardPurchaseRepository purchases,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(accountAccess);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(budgets);
        ArgumentNullException.ThrowIfNull(directExpenses);
        ArgumentNullException.ThrowIfNull(fixedExpenses);
        ArgumentNullException.ThrowIfNull(purchases);
        ArgumentNullException.ThrowIfNull(clock);

        _accountAccess = accountAccess;
        _categories = categories;
        _budgets = budgets;
        _directExpenses = directExpenses;
        _fixedExpenses = fixedExpenses;
        _purchases = purchases;
        _clock = clock;
    }

    public async Task<IReadOnlyList<CategoryBudgetDto>> ExecuteAsync(
        ListCategoryBudgetsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var account = await _accountAccess.GetAuthorizedAccountAsync(query.AccountId, cancellationToken);
        var month = query.Month ?? YearMonth.From(_clock.Today);

        var budgets = await _budgets.GetByAccountAsync(account.Id, cancellationToken);
        if (budgets.Count == 0)
        {
            return [];
        }

        var categories = await _categories.GetVisibleForUserAsync(account.OwnerUserId, cancellationToken);
        var categoryNames = categories.ToDictionary(category => category.Id, category => category.Name);

        var directExpenses = await _directExpenses.GetByAccountAsync(account.Id, cancellationToken);
        var fixedExpenses = await _fixedExpenses.GetByAccountAsync(account.Id, cancellationToken);
        var purchases = await _purchases.GetByAccountAsync(account.Id, cancellationToken);

        var spentByCategory = MonthlyCategorySpendingCalculator.CalculateSpentByCategory(
            account,
            month,
            directExpenses,
            fixedExpenses,
            purchases);

        return budgets
            .Select(budget =>
            {
                var limitAmount = budget.LimitAmount.Amount;
                var spentAmount = spentByCategory.GetValueOrDefault(budget.CategoryId, Money.Zero).Amount;
                var usagePercentage = Math.Round(
                    (spentAmount / limitAmount) * 100m, 1, MidpointRounding.AwayFromZero);
                var fillPercentage = Math.Clamp(usagePercentage, 0m, 100m);
                var isExceeded = spentAmount > limitAmount;
                var excessAmount = Math.Max(0m, spentAmount - limitAmount);

                return new CategoryBudgetDto(
                    budget.Id,
                    budget.AccountId,
                    budget.CategoryId,
                    categoryNames.GetValueOrDefault(budget.CategoryId, string.Empty),
                    limitAmount,
                    spentAmount,
                    fillPercentage,
                    usagePercentage,
                    isExceeded,
                    excessAmount);
            })
            .OrderBy(dto => dto.CategoryName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(dto => dto.Id)
            .ToList();
    }
}
