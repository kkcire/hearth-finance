using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Xunit;

namespace Hearth.Tests.Domain.Entities;

public sealed class CategoryBudgetTests
{
    private static Money M(decimal amount) => Money.FromDecimal(amount);

    private static CategoryBudget NewBudget(
        decimal limit = 400.00m,
        Guid? id = null,
        Guid? accountId = null,
        Guid? categoryId = null) =>
        CategoryBudget.Create(
            id ?? Guid.NewGuid(),
            accountId ?? Guid.NewGuid(),
            categoryId ?? Guid.NewGuid(),
            M(limit));

    [Fact]
    public void Create_ValidArguments_SetsAllProperties()
    {
        var id = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();

        var budget = CategoryBudget.Create(id, accountId, categoryId, M(450.50m));

        Assert.Equal(id, budget.Id);
        Assert.Equal(accountId, budget.AccountId);
        Assert.Equal(categoryId, budget.CategoryId);
        Assert.Equal(M(450.50m), budget.LimitAmount);
    }

    [Fact]
    public void Create_EmptyGuids_ThrowArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            CategoryBudget.Create(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), M(100m)));
        Assert.Throws<ArgumentException>(() =>
            CategoryBudget.Create(Guid.NewGuid(), Guid.Empty, Guid.NewGuid(), M(100m)));
        Assert.Throws<ArgumentException>(() =>
            CategoryBudget.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, M(100m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-50)]
    public void Create_NonPositiveLimit_ThrowsArgumentOutOfRangeException(decimal invalidLimit)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => NewBudget(limit: invalidLimit));
        Assert.Contains("The budget limit must be greater than zero.", ex.Message);
    }

    [Fact]
    public void UpdateLimit_DifferentPositiveValue_UpdatesLimitAndReturnsTrue()
    {
        var budget = NewBudget(limit: 400.00m);

        var increased = budget.UpdateLimit(M(650.25m));

        Assert.True(increased);
        Assert.Equal(M(650.25m), budget.LimitAmount);

        var decreased = budget.UpdateLimit(M(150.00m));

        Assert.True(decreased);
        Assert.Equal(M(150.00m), budget.LimitAmount);
    }

    [Fact]
    public void UpdateLimit_SameValue_IsIdempotentNoOpReturningFalse()
    {
        var budget = NewBudget(limit: 400.00m);

        Assert.False(budget.UpdateLimit(M(400.00m)));
        Assert.False(budget.UpdateLimit(M(400m)));
        Assert.Equal(M(400.00m), budget.LimitAmount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-250)]
    public void UpdateLimit_NonPositiveValue_ThrowsWithoutAlteringExistingLimit(decimal invalidLimit)
    {
        var budget = NewBudget(limit: 400.00m);

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => budget.UpdateLimit(M(invalidLimit)));
        Assert.Contains("The budget limit must be greater than zero.", ex.Message);
        Assert.Equal(M(400.00m), budget.LimitAmount);
    }
}
