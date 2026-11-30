namespace Hearth.Application.CategoryBudgets.UpdateCategoryBudget;

public sealed record UpdateCategoryBudgetCommand(
    Guid CategoryBudgetId,
    decimal NewLimit);
