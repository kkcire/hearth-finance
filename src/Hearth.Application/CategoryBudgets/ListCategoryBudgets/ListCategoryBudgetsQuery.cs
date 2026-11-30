using Hearth.Domain.ValueObjects;

namespace Hearth.Application.CategoryBudgets.ListCategoryBudgets;

public sealed record ListCategoryBudgetsQuery(Guid AccountId, YearMonth? Month = null);
