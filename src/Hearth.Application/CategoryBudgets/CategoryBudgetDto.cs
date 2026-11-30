namespace Hearth.Application.CategoryBudgets;

public sealed record CategoryBudgetDto(
    Guid Id,
    Guid AccountId,
    Guid CategoryId,
    string CategoryName,
    decimal LimitAmount,
    decimal SpentAmount,
    decimal FillPercentage,
    decimal UsagePercentage,
    bool IsExceeded,
    decimal ExcessAmount);
