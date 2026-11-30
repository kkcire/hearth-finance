using Hearth.Application.Authorization;
using Hearth.Application.CategoryBudgets.UpdateCategoryBudget;
using Hearth.Application.Exceptions;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Tests.Application.Fakes;
using Xunit;

namespace Hearth.Tests.Application.CategoryBudgets;

public class UpdateCategoryBudgetHandlerTests
{
    private readonly Guid _accountId = Guid.NewGuid();
    private readonly InMemoryAccountRepository _accounts = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly AccountAccessGuard _accountAccess;
    private readonly InMemoryCategoryBudgetRepository _budgets = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly UpdateCategoryBudgetHandler _handler;

    public UpdateCategoryBudgetHandlerTests()
    {
        _accounts.AddAsync(Account.Create(
            _accountId,
            FakeCurrentUser.DefaultUserId,
            "Conta",
            Money.Zero,
            TestTime.UtcOn(new DateOnly(2026, 1, 1)))).GetAwaiter().GetResult();
        _accountAccess = new AccountAccessGuard(_accounts, _currentUser);
        _handler = new UpdateCategoryBudgetHandler(_accountAccess, _budgets, _unitOfWork);
    }

    [Fact]
    public async Task ExecuteAsync_ValidNewLimit_UpdatesPersistsAndSaves()
    {
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), _accountId, Guid.NewGuid(), Money.FromDecimal(160.00m));
        await _budgets.AddAsync(budget);

        await _handler.ExecuteAsync(new UpdateCategoryBudgetCommand(budget.Id, 250.50m));

        var saved = await _budgets.GetByIdAsync(budget.Id);
        Assert.NotNull(saved);
        Assert.Equal(Money.FromDecimal(250.50m), saved.LimitAmount);
        Assert.Equal(1, _budgets.UpdateCount);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_SameLimit_IsIdempotentNoOpWithoutUpdateOrSave()
    {
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), _accountId, Guid.NewGuid(), Money.FromDecimal(160.00m));
        await _budgets.AddAsync(budget);

        await _handler.ExecuteAsync(new UpdateCategoryBudgetCommand(budget.Id, 160.00m));

        var saved = await _budgets.GetByIdAsync(budget.Id);
        Assert.NotNull(saved);
        Assert.Equal(Money.FromDecimal(160.00m), saved.LimitAmount);
        Assert.Equal(0, _budgets.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public async Task ExecuteAsync_NonPositiveLimit_ThrowsArgumentOutOfRangeWithoutUpdatingOrSaving(double rawLimit)
    {
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), _accountId, Guid.NewGuid(), Money.FromDecimal(160.00m));
        await _budgets.AddAsync(budget);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _handler.ExecuteAsync(new UpdateCategoryBudgetCommand(budget.Id, (decimal)rawLimit)));

        Assert.Equal(Money.FromDecimal(160.00m), budget.LimitAmount);
        Assert.Equal(0, _budgets.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_LimitWithMoreThanTwoDecimalPlaces_ThrowsArgumentExceptionWithoutUpdatingOrSaving()
    {
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), _accountId, Guid.NewGuid(), Money.FromDecimal(160.00m));
        await _budgets.AddAsync(budget);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _handler.ExecuteAsync(new UpdateCategoryBudgetCommand(budget.Id, 200.123m)));

        Assert.Equal(Money.FromDecimal(160.00m), budget.LimitAmount);
        Assert.Equal(0, _budgets.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownBudget_ThrowsNotFound()
    {
        var unknownId = Guid.NewGuid();

        var exception = await Assert.ThrowsAsync<NotFoundException>(() =>
            _handler.ExecuteAsync(new UpdateCategoryBudgetCommand(unknownId, 250.00m)));

        Assert.Equal(nameof(CategoryBudget), exception.ResourceName);
        Assert.Equal(unknownId, exception.ResourceId);
        Assert.Equal(0, _budgets.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_BudgetOwnedByAnotherUser_ThrowsNotFoundWithoutMutating()
    {
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), _accountId, Guid.NewGuid(), Money.FromDecimal(160.00m));
        await _budgets.AddAsync(budget);

        var otherUserGuard = new AccountAccessGuard(
            _accounts, new FakeCurrentUser(Guid.NewGuid(), "Other", "other@hearth.app"));
        var otherUserHandler = new UpdateCategoryBudgetHandler(otherUserGuard, _budgets, _unitOfWork);

        var exception = await Assert.ThrowsAsync<NotFoundException>(() =>
            otherUserHandler.ExecuteAsync(new UpdateCategoryBudgetCommand(budget.Id, 999.00m)));

        Assert.Equal(nameof(CategoryBudget), exception.ResourceName);
        Assert.Equal(budget.Id, exception.ResourceId);
        Assert.Equal(Money.FromDecimal(160.00m), budget.LimitAmount);
        Assert.Equal(0, _budgets.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_NullCommand_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _handler.ExecuteAsync(null!));
    }

    [Fact]
    public void Constructor_NullDependencies_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => new UpdateCategoryBudgetHandler(null!, _budgets, _unitOfWork));
        Assert.Throws<ArgumentNullException>(() => new UpdateCategoryBudgetHandler(_accountAccess, null!, _unitOfWork));
        Assert.Throws<ArgumentNullException>(() => new UpdateCategoryBudgetHandler(_accountAccess, _budgets, null!));
    }
}
