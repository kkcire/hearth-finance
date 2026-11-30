using Hearth.Domain.ValueObjects;

namespace Hearth.Domain.Entities;

/// <summary>
/// A stateless monthly spending warning threshold for one category of an account.
/// Budgets do not track active date ranges, history, or persisted exceeded state;
/// usage and exceeded status are derived on demand for any queried month.
/// Budgets are purely informational and never block expenses.
/// </summary>
public sealed class CategoryBudget
{
    private CategoryBudget()
    {
    }

    private CategoryBudget(
        Guid id,
        Guid accountId,
        Guid categoryId,
        Money limitAmount)
    {
        Id = id;
        AccountId = accountId;
        CategoryId = categoryId;
        LimitAmount = limitAmount;
    }

    public Guid Id { get; }

    public Guid AccountId { get; }

    public Guid CategoryId { get; }

    /// <summary>Monthly spending warning threshold for this category.</summary>
    public Money LimitAmount { get; private set; }

    public static CategoryBudget Create(
        Guid id,
        Guid accountId,
        Guid categoryId,
        Money limitAmount)
    {
        DomainValidation.EnsureNotEmpty(id, nameof(id));
        DomainValidation.EnsureNotEmpty(accountId, nameof(accountId), "account id");
        DomainValidation.EnsureNotEmpty(categoryId, nameof(categoryId), "category id");
        DomainValidation.EnsurePositiveAmount(limitAmount, nameof(limitAmount), "budget limit");

        return new CategoryBudget(id, accountId, categoryId, limitAmount);
    }

    /// <summary>
    /// Updates the monthly warning threshold. Returns <see langword="true"/> if the value changed,
    /// or <see langword="false"/> when <paramref name="newLimit"/> equals the current limit (no-op).
    /// </summary>
    public bool UpdateLimit(Money newLimit)
    {
        DomainValidation.EnsurePositiveAmount(newLimit, nameof(newLimit), "budget limit");

        if (LimitAmount == newLimit)
        {
            return false;
        }

        LimitAmount = newLimit;
        return true;
    }
}
