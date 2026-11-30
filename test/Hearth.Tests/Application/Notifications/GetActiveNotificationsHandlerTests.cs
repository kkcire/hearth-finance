using Hearth.Application;
using Hearth.Application.Authorization;
using Hearth.Application.Notifications.GetActiveNotifications;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Tests.Application.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hearth.Tests.Application.Notifications;

public sealed class GetActiveNotificationsHandlerTests
{
    private readonly InMemoryAccountRepository _accounts = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly AccountAccessGuard _accountAccess;
    private readonly InMemoryFixedIncomeRepository _fixedIncomes = new();
    private readonly InMemoryFixedExpenseRepository _fixedExpenses = new();
    private readonly InMemoryDirectExpenseRepository _directExpenses = new();
    private readonly InMemoryCreditCardRepository _creditCards = new();
    private readonly InMemoryCreditCardPurchaseRepository _purchases = new();
    private readonly InMemoryCategoryBudgetRepository _budgets = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly FakeClock _clock = new(new DateOnly(2026, 11, 10));
    private readonly GetActiveNotificationsHandler _handler;

    public GetActiveNotificationsHandlerTests()
    {
        _accountAccess = new AccountAccessGuard(_accounts, _currentUser);
        _handler = new GetActiveNotificationsHandler(
            _accountAccess,
            _fixedIncomes,
            _fixedExpenses,
            _directExpenses,
            _creditCards,
            _purchases,
            _budgets,
            _categories,
            _clock);
    }

    [Fact]
    public async Task ExecuteAsync_MapsAllAlertKindsWithExpectedRoutesAndPtBrCopy_AndDropsResolvedAlertsImmediately()
    {
        var account = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Conta Principal",
            Money.FromDecimal(1000m),
            TestTime.UtcOn(new DateOnly(2026, 10, 1)),
            isInitialBalanceConfirmed: true);
        await _accounts.AddAsync(account);

        var salary = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 5, Money.FromDecimal(5000m), "Salário");
        await _fixedIncomes.AddAsync(salary);

        var internet = FixedExpense.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), YearMonth.Of(2026, 10), Money.FromDecimal(120m), "Internet", SystemCategories.ServicesId);
        await _fixedExpenses.AddAsync(internet);

        var card = CreditCard.Create(Guid.NewGuid(), account.Id, CardBillingRule.Of(12, 22), "Nubank", Money.FromDecimal(4000m));
        await _creditCards.AddAsync(card);

        var budget = CategoryBudget.Create(
            Guid.NewGuid(), account.Id, SystemCategories.FoodId, YearMonth.Of(2026, 11), null, Money.FromDecimal(1000m));
        await _budgets.AddAsync(budget);
        await _directExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), account.Id, new DateOnly(2026, 11, 4), Money.FromDecimal(900m), "Mercado", SystemCategories.FoodId));

        var alerts = await _handler.ExecuteAsync(new GetActiveNotificationsQuery(account.Id));

        Assert.Equal(4, alerts.Count);

        var fixedExpenseAlert = Assert.Single(alerts, a => a.Kind == NotificationKind.PendingFixedExpense);
        Assert.Equal(NotificationSeverity.Danger, fixedExpenseAlert.Severity);
        Assert.Equal("/despesas-fixas", fixedExpenseAlert.TargetUrl);
        Assert.Contains("Internet", fixedExpenseAlert.Title);

        var fixedIncomeAlert = Assert.Single(alerts, a => a.Kind == NotificationKind.PendingFixedIncome);
        Assert.Equal(NotificationSeverity.Danger, fixedIncomeAlert.Severity);
        Assert.Equal("/receitas-fixas", fixedIncomeAlert.TargetUrl);
        Assert.Contains("Salário", fixedIncomeAlert.Title);
        Assert.Contains("5 dias", fixedIncomeAlert.Description);

        var budgetAlert = Assert.Single(alerts, a => a.Kind == NotificationKind.CategoryBudgetNearLimit);
        Assert.Equal(NotificationSeverity.Warning, budgetAlert.Severity);
        Assert.Equal("/orcamentos", budgetAlert.TargetUrl);
        Assert.Contains("Alimentação", budgetAlert.Title);

        var cardAlert = Assert.Single(alerts, a => a.Kind == NotificationKind.CreditCardCycleClosingSoon);
        Assert.Equal(NotificationSeverity.Info, cardAlert.Severity);
        Assert.Equal("/cartao", cardAlert.TargetUrl);
        Assert.Contains("Nubank", cardAlert.Title);

        // Resolving the fixed income receipt immediately removes its alert on the next derived query
        salary.ConfirmReceipt(account, YearMonth.Of(2026, 11), new DateOnly(2026, 11, 10), Money.FromDecimal(5000m), _clock.Today);
        var afterConfirm = await _handler.ExecuteAsync(new GetActiveNotificationsQuery(account.Id));
        Assert.DoesNotContain(afterConfirm, a => a.Kind == NotificationKind.PendingFixedIncome);
        Assert.Equal(3, afterConfirm.Count);
    }

    [Fact]
    public async Task ExecuteAsync_PendingFixedIncome_MapsZeroOneAndMultiDayPtBrCopyIncludingPriorMonthOverdue()
    {
        var account = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Conta Principal",
            Money.FromDecimal(1000m),
            TestTime.UtcOn(new DateOnly(2026, 10, 1)),
            isInitialBalanceConfirmed: true);
        await _accounts.AddAsync(account);

        // Today = 2026-11-10:
        // 1) 0 days delta (expected Nov 10) -> Warning, "Prevista para hoje"
        var dueToday = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 10, Money.FromDecimal(1200m), "Aluguel Hoje");
        // 2) 1 day overdue (expected Nov 9) -> Danger, "Atrasada há 1 dia"
        var oneDayLate = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 9, Money.FromDecimal(800m), "Freela Ontem");
        // 3) Prior month (M-1) overdue (expected Oct 25 -> 16 days late) -> Danger, "Atrasada há 16 dias"
        var priorMonthLate = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 25, Money.FromDecimal(5000m), "Salário Out");

        await _fixedIncomes.AddAsync(dueToday);
        await _fixedIncomes.AddAsync(oneDayLate);
        await _fixedIncomes.AddAsync(priorMonthLate);

        var alerts = await _handler.ExecuteAsync(new GetActiveNotificationsQuery(account.Id));
        Assert.Equal(3, alerts.Count);

        var priorAlert = Assert.Single(alerts, a => a.Title.Contains("Salário Out"));
        Assert.Equal(NotificationSeverity.Danger, priorAlert.Severity);
        Assert.Equal(new DateOnly(2026, 10, 25), priorAlert.ReferenceDate);
        Assert.Contains("Atrasada há 16 dias", priorAlert.Description);
        Assert.Equal("/receitas-fixas", priorAlert.TargetUrl);

        var oneDayAlert = Assert.Single(alerts, a => a.Title.Contains("Freela Ontem"));
        Assert.Equal(NotificationSeverity.Danger, oneDayAlert.Severity);
        Assert.Equal(new DateOnly(2026, 11, 9), oneDayAlert.ReferenceDate);
        Assert.Contains("Atrasada há 1 dia ", oneDayAlert.Description.Replace("(", " ("));
        Assert.DoesNotContain("1 dias", oneDayAlert.Description);

        var todayAlert = Assert.Single(alerts, a => a.Title.Contains("Aluguel Hoje"));
        Assert.Equal(NotificationSeverity.Warning, todayAlert.Severity);
        Assert.Equal(new DateOnly(2026, 11, 10), todayAlert.ReferenceDate);
        Assert.Contains("Prevista para hoje", todayAlert.Description);
    }

    [Fact]
    public void DependencyInjection_RegistersGetActiveNotificationsHandler()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        Assert.Contains(services, d => d.ServiceType == typeof(GetActiveNotificationsHandler));
    }
}
