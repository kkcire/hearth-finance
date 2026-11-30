using Hearth.Application.Authorization;
using Hearth.Application.CategoryBudgets.ListCategoryBudgets;
using Hearth.Application.Exceptions;
using Hearth.Application.Reports.GetMonthlyDashboard;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Tests.Application.Fakes;
using Xunit;

namespace Hearth.Tests.Application.CategoryBudgets;

public class ListCategoryBudgetsHandlerTests
{
    private readonly InMemoryAccountRepository _accounts = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly AccountAccessGuard _accountAccess;
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly InMemoryCategoryBudgetRepository _budgets = new();
    private readonly InMemoryDirectExpenseRepository _directExpenses = new();
    private readonly InMemoryFixedExpenseRepository _fixedExpenses = new();
    private readonly InMemoryCreditCardPurchaseRepository _purchases = new();
    private readonly FakeClock _clock = new(new DateOnly(2026, 11, 20));
    private readonly ListCategoryBudgetsHandler _handler;

    public ListCategoryBudgetsHandlerTests()
    {
        _accountAccess = new AccountAccessGuard(_accounts, _currentUser);
        _handler = new ListCategoryBudgetsHandler(
            _accountAccess,
            _categories,
            _budgets,
            _directExpenses,
            _fixedExpenses,
            _purchases,
            _clock);
    }

    private async Task<Account> SeedAccountAsync(DateOnly? initialDate = null)
    {
        var account = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Conta Principal",
            Money.FromDecimal(1000.00m),
            TestTime.UtcOn(initialDate ?? new DateOnly(2026, 1, 1)),
            isInitialBalanceConfirmed: true);
        await _accounts.AddAsync(account);
        return account;
    }

    [Fact]
    public async Task ExecuteAsync_WhenNoBudgetsExist_ReturnsEmptyList()
    {
        var account = await SeedAccountAsync();

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id));

        Assert.Empty(result);
    }

    [Fact]
    public async Task ExecuteAsync_DefaultMonthNull_UsesClockTodayMonth()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(500.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 10, 15), Money.FromDecimal(200.00m), "Mercado Out", SystemCategories.FoodId));
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 10), Money.FromDecimal(125.00m), "Mercado Nov", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id));

        var dto = Assert.Single(result);
        Assert.Equal(budget.Id, dto.Id);
        Assert.Equal(account.Id, dto.AccountId);
        Assert.Equal(SystemCategories.FoodId, dto.CategoryId);
        Assert.Equal("Alimentação", dto.CategoryName);
        Assert.Equal(500.00m, dto.LimitAmount);
        Assert.Equal(125.00m, dto.SpentAmount);
        Assert.Equal(25.0m, dto.UsagePercentage);
        Assert.Equal(25.0m, dto.FillPercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_ExplicitMonth_ComputesSpendForQueriedMonthOnly()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(500.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 10, 15), Money.FromDecimal(200.00m), "Mercado Out", SystemCategories.FoodId));
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 10), Money.FromDecimal(125.00m), "Mercado Nov", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 10)));

        var dto = Assert.Single(result);
        Assert.Equal(200.00m, dto.SpentAmount);
        Assert.Equal(40.0m, dto.UsagePercentage);
        Assert.Equal(40.0m, dto.FillPercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_ZeroSpent_ReturnsZeroMetricsAndNotExceeded()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(250.00m));
        await _budgets.AddAsync(budget);

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 11)));

        var dto = Assert.Single(result);
        Assert.Equal(250.00m, dto.LimitAmount);
        Assert.Equal(0m, dto.SpentAmount);
        Assert.Equal(0m, dto.FillPercentage);
        Assert.Equal(0m, dto.UsagePercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_PartialSpend_ComputesExactPercentageAndFill()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(250.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 5), Money.FromDecimal(180.00m), "Supermercado", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 11)));

        var dto = Assert.Single(result);
        Assert.Equal(250.00m, dto.LimitAmount);
        Assert.Equal(180.00m, dto.SpentAmount);
        Assert.Equal(72.0m, dto.FillPercentage);
        Assert.Equal(72.0m, dto.UsagePercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_ExactLimitSpend_ReturnsHundredPercentAndNotExceeded()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(250.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 5), Money.FromDecimal(250.00m), "Supermercado", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 11)));

        var dto = Assert.Single(result);
        Assert.Equal(250.00m, dto.LimitAmount);
        Assert.Equal(250.00m, dto.SpentAmount);
        Assert.Equal(100m, dto.FillPercentage);
        Assert.Equal(100m, dto.UsagePercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_ExceededSpend_CapsFillAtHundredAndReportsUsageAndExcess()
    {
        var account = await SeedAccountAsync();
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(250.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 5), Money.FromDecimal(264.75m), "Supermercado", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 11)));

        var dto = Assert.Single(result);
        Assert.Equal(250.00m, dto.LimitAmount);
        Assert.Equal(264.75m, dto.SpentAmount);
        Assert.Equal(100m, dto.FillPercentage);
        Assert.Equal(105.9m, dto.UsagePercentage);
        Assert.True(dto.IsExceeded);
        Assert.Equal(14.75m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_SpendParityWithMonthlyDashboard_MatchesExactSpentAndUsagePercentage()
    {
        // Account created Nov 20, 2026 -> TrackingStartDate = 2026-11-01, TrackingStartPeriod = 2026-11
        var account = await SeedAccountAsync(new DateOnly(2026, 11, 20));
        var rule = CardBillingRule.Of(2, 14);
        var creditCards = new InMemoryCreditCardRepository();
        var card = CreditCard.Create(Guid.NewGuid(), account.Id, rule, "Cartão BB", Money.FromDecimal(5000.00m));
        await creditCards.AddAsync(card);

        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(400.00m));
        await _budgets.AddAsync(budget);

        // 1. Direct expense in Nov 2026 -> INCLUDED (120.50)
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 8), Money.FromDecimal(120.50m), "Mercado Nov", SystemCategories.FoodId));

        // 2. Active fixed expense in Nov 2026 -> INCLUDED (80.00)
        await _fixedExpenses.AddAsync(FixedExpense.Create(
            Guid.NewGuid(), account.Id, YearMonth.Of(2026, 11), null, Money.FromDecimal(80.00m), "Assinatura Café", SystemCategories.FoodId));

        // 3. Tracked credit card installment due Nov 14 -> INCLUDED (90.00)
        // Purchased Sep 10 (2x of 90.00): Installment 1 due Oct 14 (< Nov 1 -> excluded), Installment 2 due Nov 14 (>= Nov 1 -> included)
        await _purchases.AddAsync(CreditCardPurchase.Create(
            Guid.NewGuid(), account.Id, card.Id, new DateOnly(2026, 9, 10), Money.FromDecimal(180.00m), 2, 1, rule,
            SystemPurchaseConditions.OwnId, "Feira Parcelada", SystemCategories.FoodId));

        // 4. Expense in another month (Dec 2026) -> EXCLUDED from Nov 2026
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 12, 5), Money.FromDecimal(50.00m), "Mercado Dez", SystemCategories.FoodId));

        // 5. Pre-TrackingStartDate expenses (Oct 2026 < 2026-11-01) -> EXCLUDED
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 10, 20), Money.FromDecimal(75.00m), "Mercado Out Antigo", SystemCategories.FoodId));
        await _purchases.AddAsync(CreditCardPurchase.Create(
            Guid.NewGuid(), account.Id, card.Id, new DateOnly(2026, 9, 10), Money.FromDecimal(60.00m), 1, 1, rule,
            SystemPurchaseConditions.OwnId, "Padaria Antiga", SystemCategories.FoodId));

        var month = YearMonth.Of(2026, 11);

        var budgetsResult = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, month));
        var budgetDto = Assert.Single(budgetsResult);

        var dashboardHandler = new GetMonthlyDashboardHandler(
            _accountAccess,
            creditCards,
            _categories,
            _budgets,
            new InMemoryIncomeRepository(),
            new InMemoryFixedIncomeRepository(),
            _directExpenses,
            _fixedExpenses,
            _purchases,
            _clock);
        var dashboard = await dashboardHandler.ExecuteAsync(new GetMonthlyDashboardQuery(account.Id, month));
        var dashboardFood = Assert.Single(dashboard.CategorySpending, item => item.CategoryId == SystemCategories.FoodId);

        // Total Nov 2026 Food spend: 120.50 + 80.00 + 90.00 = 290.50 -> 290.50 / 400.00 = 72.625% -> 72.6%
        Assert.Equal(290.50m, budgetDto.SpentAmount);
        Assert.Equal(72.6m, budgetDto.UsagePercentage);
        Assert.Equal(72.6m, budgetDto.FillPercentage);
        Assert.False(budgetDto.IsExceeded);
        Assert.Equal(0m, budgetDto.ExcessAmount);

        Assert.Equal(dashboardFood.AmountSpent, budgetDto.SpentAmount);
        Assert.Equal(dashboardFood.BudgetAmount, budgetDto.LimitAmount);
        Assert.Equal(dashboardFood.BudgetUsagePercentage, budgetDto.UsagePercentage);
    }

    [Fact]
    public async Task ExecuteAsync_MonthBeforeTrackingStartPeriod_ReturnsZeroSpent()
    {
        var account = await SeedAccountAsync(new DateOnly(2026, 11, 10));
        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, Money.FromDecimal(300.00m));
        await _budgets.AddAsync(budget);

        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 10, 20), Money.FromDecimal(150.00m), "Mercado Out", SystemCategories.FoodId));
        await _fixedExpenses.AddAsync(FixedExpense.Create(
            Guid.NewGuid(), account.Id, YearMonth.Of(2026, 10), null, Money.FromDecimal(100.00m), "Clube Out", SystemCategories.FoodId));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id, YearMonth.Of(2026, 10)));

        var dto = Assert.Single(result);
        Assert.Equal(300.00m, dto.LimitAmount);
        Assert.Equal(0m, dto.SpentAmount);
        Assert.Equal(0m, dto.FillPercentage);
        Assert.Equal(0m, dto.UsagePercentage);
        Assert.False(dto.IsExceeded);
        Assert.Equal(0m, dto.ExcessAmount);
    }

    [Fact]
    public async Task ExecuteAsync_OrdersDeterministicallyByCategoryNameCaseInsensitive()
    {
        var account = await SeedAccountAsync();

        var zebra = Category.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Zebra");
        var academia = Category.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "academia");
        var mobilidade = Category.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Mobilidade");
        await _categories.AddAsync(zebra);
        await _categories.AddAsync(academia);
        await _categories.AddAsync(mobilidade);

        await _budgets.AddAsync(CategoryBudget.Create(Guid.NewGuid(), account.Id, zebra.Id, Money.FromDecimal(100.00m)));
        await _budgets.AddAsync(CategoryBudget.Create(Guid.NewGuid(), account.Id, mobilidade.Id, Money.FromDecimal(200.00m)));
        await _budgets.AddAsync(CategoryBudget.Create(Guid.NewGuid(), account.Id, academia.Id, Money.FromDecimal(300.00m)));

        var result = await _handler.ExecuteAsync(new ListCategoryBudgetsQuery(account.Id));

        Assert.Equal(3, result.Count);
        Assert.Equal("academia", result[0].CategoryName);
        Assert.Equal("Mobilidade", result[1].CategoryName);
        Assert.Equal("Zebra", result[2].CategoryName);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownAccount_ThrowsNotFound()
    {
        var unknownId = Guid.NewGuid();

        var exception = await Assert.ThrowsAsync<NotFoundException>(() =>
            _handler.ExecuteAsync(new ListCategoryBudgetsQuery(unknownId)));

        Assert.Equal(nameof(Account), exception.ResourceName);
        Assert.Equal(unknownId, exception.ResourceId);
    }

    [Fact]
    public async Task ExecuteAsync_NullQuery_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _handler.ExecuteAsync(null!));
    }

    [Fact]
    public void Constructor_NullDependencies_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(null!, _categories, _budgets, _directExpenses, _fixedExpenses, _purchases, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, null!, _budgets, _directExpenses, _fixedExpenses, _purchases, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, _categories, null!, _directExpenses, _fixedExpenses, _purchases, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, _categories, _budgets, null!, _fixedExpenses, _purchases, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, _categories, _budgets, _directExpenses, null!, _purchases, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, _categories, _budgets, _directExpenses, _fixedExpenses, null!, _clock));
        Assert.Throws<ArgumentNullException>(() => new ListCategoryBudgetsHandler(_accountAccess, _categories, _budgets, _directExpenses, _fixedExpenses, _purchases, null!));
    }
}
