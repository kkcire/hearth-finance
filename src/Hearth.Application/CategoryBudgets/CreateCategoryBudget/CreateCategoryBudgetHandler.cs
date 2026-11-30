using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Application.Categories;
using Hearth.Domain.Entities;
using Hearth.Domain.Exceptions;
using Hearth.Domain.ValueObjects;

namespace Hearth.Application.CategoryBudgets.CreateCategoryBudget;

public sealed class CreateCategoryBudgetHandler
{
    private readonly AccountAccessGuard _accountAccess;
    private readonly ICategoryRepository _categories;
    private readonly ICategoryBudgetRepository _budgets;
    private readonly IUnitOfWork _unitOfWork;

    public CreateCategoryBudgetHandler(
        AccountAccessGuard accountAccess,
        ICategoryRepository categories,
        ICategoryBudgetRepository budgets,
        IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(accountAccess);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(budgets);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountAccess = accountAccess;
        _categories = categories;
        _budgets = budgets;
        _unitOfWork = unitOfWork;
    }

    public async Task<Guid> ExecuteAsync(
        CreateCategoryBudgetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var limitAmount = Money.FromDecimal(command.LimitAmount);

        var account = await _accountAccess.GetAuthorizedAccountAsync(command.AccountId, cancellationToken);

        await CategoryValidation.EnsureUsableForUserAsync(
            _categories, account.OwnerUserId, command.CategoryId, cancellationToken);

        var budget = CategoryBudget.Create(
            Guid.CreateVersion7(),
            account.Id,
            command.CategoryId,
            limitAmount);

        if (await _budgets.ExistsByAccountAndCategoryAsync(account.Id, command.CategoryId, cancellationToken))
        {
            throw new DomainException("A budget already exists for this category.");
        }

        await _budgets.AddAsync(budget, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return budget.Id;
    }
}
