using Hearth.Application.Authorization;
using Hearth.Application.CategoryBudgets.CreateCategoryBudget;
using Hearth.Application.Exceptions;
using Hearth.Domain.Entities;
using Hearth.Domain.Exceptions;
using Hearth.Domain.ValueObjects;
using Hearth.Tests.Application.Fakes;
using Xunit;

namespace Hearth.Tests.Application.CategoryBudgets;

public class CreateCategoryBudgetHandlerTests
{
    private static readonly DateOnly InitialDate = new(2026, 10, 15);

    private readonly InMemoryAccountRepository _accounts = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly AccountAccessGuard _accountAccess;
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly InMemoryCategoryBudgetRepository _budgets = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly CreateCategoryBudgetHandler _handler;

    public CreateCategoryBudgetHandlerTests()
    {
        _accountAccess = new AccountAccessGuard(_accounts, _currentUser);
        _handler = new CreateCategoryBudgetHandler(_accountAccess, _categories, _budgets, _unitOfWork);
    }

    private async Task<(Account Account, Category Category)> SeedAsync()
    {
        var account = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Conta",
            Money.Zero,
            TestTime.UtcOn(InitialDate));
        await _accounts.AddAsync(account);

        var category = Category.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Faculdade");
        await _categories.AddAsync(category);

        return (account, category);
    }

    [Fact]
    public async Task ExecuteAsync_ValidCommand_CreatesPersistsAndReturnsId()
    {
        var (account, category) = await SeedAsync();

        var id = await _handler.ExecuteAsync(new CreateCategoryBudgetCommand(
            account.Id, category.Id, 160.00m));

        var saved = await _budgets.GetByIdAsync(id);
        Assert.NotNull(saved);
        Assert.Equal(account.Id, saved.AccountId);
        Assert.Equal(category.Id, saved.CategoryId);
        Assert.Equal(Money.FromDecimal(160.00m), saved.LimitAmount);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateAccountAndCategory_ThrowsDomainExceptionAndDoesNotSave()
    {
        var (account, category) = await SeedAsync();

        await _handler.ExecuteAsync(new CreateCategoryBudgetCommand(
            account.Id, category.Id, 160.00m));

        var exception = await Assert.ThrowsAsync<DomainException>(() => _handler.ExecuteAsync(
            new CreateCategoryBudgetCommand(account.Id, category.Id, 200.00m)));

        Assert.Equal("A budget already exists for this category.", exception.Message);
        Assert.Single(_budgets.Budgets);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_SameCategoryOnDifferentAccount_IsAllowed()
    {
        var (account, category) = await SeedAsync();
        var secondAccount = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Segunda Conta",
            Money.Zero,
            TestTime.UtcOn(InitialDate));
        await _accounts.AddAsync(secondAccount);

        var firstId = await _handler.ExecuteAsync(new CreateCategoryBudgetCommand(
            account.Id, category.Id, 160.00m));
        var secondId = await _handler.ExecuteAsync(new CreateCategoryBudgetCommand(
            secondAccount.Id, category.Id, 300.00m));

        Assert.NotEqual(firstId, secondId);
        Assert.NotNull(await _budgets.GetByIdAsync(firstId));
        Assert.NotNull(await _budgets.GetByIdAsync(secondId));
        Assert.Equal(2, _budgets.Budgets.Count);
        Assert.Equal(2, _unitOfWork.SaveChangesCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public async Task ExecuteAsync_NonPositiveLimit_ThrowsArgumentOutOfRangeAndDoesNotSave(double rawLimit)
    {
        var (account, category) = await SeedAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _handler.ExecuteAsync(
            new CreateCategoryBudgetCommand(account.Id, category.Id, (decimal)rawLimit)));

        Assert.Empty(_budgets.Budgets);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_LimitWithMoreThanTwoDecimalPlaces_ThrowsArgumentExceptionAndDoesNotSave()
    {
        var (account, category) = await SeedAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => _handler.ExecuteAsync(
            new CreateCategoryBudgetCommand(account.Id, category.Id, 160.005m)));

        Assert.Empty(_budgets.Budgets);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_ArchivedCategory_ThrowsDomainException()
    {
        var (account, category) = await SeedAsync();
        category.Archive();

        await Assert.ThrowsAsync<DomainException>(() => _handler.ExecuteAsync(
            new CreateCategoryBudgetCommand(account.Id, category.Id, 160.00m)));

        Assert.Empty(_budgets.Budgets);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownAccount_ThrowsNotFound()
    {
        var unknownId = Guid.NewGuid();

        var exception = await Assert.ThrowsAsync<NotFoundException>(() => _handler.ExecuteAsync(
            new CreateCategoryBudgetCommand(unknownId, Guid.NewGuid(), 160.00m)));

        Assert.Equal(nameof(Account), exception.ResourceName);
        Assert.Equal(unknownId, exception.ResourceId);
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
        Assert.Throws<ArgumentNullException>(() => new CreateCategoryBudgetHandler(null!, _categories, _budgets, _unitOfWork));
        Assert.Throws<ArgumentNullException>(() => new CreateCategoryBudgetHandler(_accountAccess, null!, _budgets, _unitOfWork));
        Assert.Throws<ArgumentNullException>(() => new CreateCategoryBudgetHandler(_accountAccess, _categories, null!, _unitOfWork));
        Assert.Throws<ArgumentNullException>(() => new CreateCategoryBudgetHandler(_accountAccess, _categories, _budgets, null!));
    }
}
