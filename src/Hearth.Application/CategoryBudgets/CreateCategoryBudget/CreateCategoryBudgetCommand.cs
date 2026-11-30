namespace Hearth.Application.CategoryBudgets.CreateCategoryBudget;

public sealed record CreateCategoryBudgetCommand(
    Guid AccountId,
    Guid CategoryId,
    decimal LimitAmount);
