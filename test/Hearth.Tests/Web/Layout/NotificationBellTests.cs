using Bunit;
using Hearth.Application.FixedIncomes;
using Hearth.Application.FixedIncomes.ConfirmFixedIncomeReceipt;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Web.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Hearth.Tests.Web.Layout;

public sealed class NotificationBellTests : WebTestBase
{
    [Fact]
    public async Task NotificationBell_WhenNoAlerts_HidesBadgeAndShowsEmptyState()
    {
        Clock.Today = new DateOnly(2026, 11, 10);
        await SeedAccountAsync("Conta Erick");

        var popoverProvider = Render<MudPopoverProvider>();
        var cut = Render<NotificationBell>();

        var badge = cut.FindComponent<MudBadge>();
        Assert.False(badge.Instance.Visible);

        await cut.Find("[data-testid='navbar-notifications-button']").ClickAsync();

        popoverProvider.WaitForAssertion(() =>
        {
            var empty = popoverProvider.Find("[data-testid='notifications-empty-state']");
            Assert.Contains("Tudo em dia — nenhuma pendência no momento.", empty.TextContent);
        });
    }

    [Fact]
    public async Task NotificationBell_WhenAlertsExist_ShowsBadgeCountSeverityClassesNavigatesAndRefreshesAfterMutation()
    {
        Clock.Today = new DateOnly(2026, 11, 10);
        var accountId = await SeedAccountAsync("Conta Erick", initialBalanceDate: new DateOnly(2026, 10, 1));
        var account = (await Accounts.GetByIdAsync(accountId))!;

        // 1. Danger: overdue FixedIncome (expected Nov 5, today Nov 10)
        var salary = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 5, Money.FromDecimal(5000m), "Salário");
        await FixedIncomes.AddAsync(salary);

        // 2. Warning: budget at 90%
        await CategoryBudgets.AddAsync(CategoryBudget.Create(
            Guid.NewGuid(), accountId, SystemCategories.FoodId, YearMonth.Of(2026, 11), null, Money.FromDecimal(1000m)));
        await DirectExpenses.AddAsync(DirectExpense.Create(
            Guid.NewGuid(), accountId, new DateOnly(2026, 11, 4), Money.FromDecimal(900m), "Mercado", SystemCategories.FoodId));

        // 3. Info: card closing in 2 days (Nov 12)
        await CreditCards.AddAsync(CreditCard.Create(
            Guid.NewGuid(), accountId, CardBillingRule.Of(12, 22), "Nubank", Money.FromDecimal(5000m)));

        var popoverProvider = Render<MudPopoverProvider>();
        var cut = Render<NotificationBell>();

        // Badge is visible with count = 3 and Error color (highest severity is Danger)
        cut.WaitForAssertion(() =>
        {
            var badge = cut.FindComponent<MudBadge>();
            Assert.True(badge.Instance.Visible);
            Assert.Equal(3, badge.Instance.Content);
            Assert.Equal(Color.Error, badge.Instance.Color);
        });

        // Open popover -> lists all 3 alerts in Danger -> Warning -> Info order
        await cut.Find("[data-testid='navbar-notifications-button']").ClickAsync();

        popoverProvider.WaitForAssertion(() =>
        {
            var items = popoverProvider.FindAll("[data-testid='notification-item']");
            Assert.Equal(3, items.Count);

            Assert.Contains("is-danger", items[0].ClassList);
            Assert.Contains("Salário", items[0].TextContent);

            Assert.Contains("is-warning", items[1].ClassList);
            Assert.Contains("Alimentação", items[1].TextContent);

            Assert.Contains("is-info", items[2].ClassList);
            Assert.Contains("Nubank", items[2].TextContent);
        });

        // Clicking the FixedIncome alert navigates to /receitas-fixas and closes popover
        var navigation = Services.GetRequiredService<NavigationManager>();
        await popoverProvider.FindAll("[data-testid='notification-item']")[0].ClickAsync();
        Assert.EndsWith("/receitas-fixas", navigation.Uri, StringComparison.OrdinalIgnoreCase);
        Assert.False(cut.FindComponent<MudPopover>().Instance.Open);

        // Confirming the receipt via UseCaseExecutor (with successMessage) triggers automatic refresh -> count drops to 2
        var confirmResult = await Executor.ExecuteAsync<ConfirmFixedIncomeReceiptHandler, FixedIncomeReceiptDto>(
            (handler, ct) => handler.ExecuteAsync(
                new ConfirmFixedIncomeReceiptCommand(salary.Id, 2026, 11, Clock.Today, 5000m), ct),
            successMessage: "Recebimento confirmado.");
        Assert.True(confirmResult.IsSuccess);

        cut.WaitForAssertion(() =>
        {
            var badge = cut.FindComponent<MudBadge>();
            Assert.True(badge.Instance.Visible);
            Assert.Equal(2, badge.Instance.Content);
            Assert.Equal(Color.Warning, badge.Instance.Color);
        });
    }
}
