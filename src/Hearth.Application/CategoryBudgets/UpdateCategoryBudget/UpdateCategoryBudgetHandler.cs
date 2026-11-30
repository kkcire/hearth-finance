using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Application.Exceptions;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;

namespace Hearth.Application.CategoryBudgets.UpdateCategoryBudget;

public sealed class UpdateCategoryBudgetHandler
{
    private readonly AccountAccessGuard _accountAccess;
    private readonly ICategoryBudgetRepository _budgets;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateCategoryBudgetHandler(
        AccountAccessGuard accountAccess,
        ICategoryBudgetRepository budgets,
        IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(accountAccess);
        ArgumentNullException.ThrowIfNull(budgets);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountAccess = accountAccess;
        _budgets = budgets;
        _unitOfWork = unitOfWork;
    }

    public async Task ExecuteAsync(
        UpdateCategoryBudgetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        _accountAccess.GetRequiredUserId();

        var newLimit = Money.FromDecimal(command.NewLimit);

        var budget = await _budgets.GetByIdAsync(command.CategoryBudgetId, cancellationToken)
                     ?? throw new NotFoundException(nameof(CategoryBudget), command.CategoryBudgetId);

        await _accountAccess.EnsureCanAccessEntityAsync(
            budget.AccountId, nameof(CategoryBudget), budget.Id, cancellationToken);

        if (!budget.UpdateLimit(newLimit))
        {
            return;
        }

        await _budgets.UpdateAsync(budget, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
