using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.Services;
using Hearth.Domain.ValueObjects;
using Xunit;

namespace Hearth.Tests.Domain.Services;

public sealed class ActiveNotificationsCalculatorTests
{
    private static readonly Guid OwnerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AccountId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherAccountId = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly Guid CardId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static Money M(decimal amount) => Money.FromDecimal(amount);

    private static Account NewAccount(DateOnly? initialDate = null) =>
        Account.Create(
            AccountId,
            OwnerId,
            "Conta Principal",
            M(1000m),
            TestTime.UtcOn(initialDate ?? new DateOnly(2026, 10, 1)));

    // ---------- 1. FixedIncome ----------

    [Fact]
    public void Calculate_FixedIncome_AlertsOnExpectedDayAndWhenOverdue_ExcludesFutureAndConfirmed()
    {
        var today = new DateOnly(2026, 11, 10);
        var account = NewAccount();

        var overdue = FixedIncome.Create(Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 5, M(5000m), "Salário");
        var dueToday = FixedIncome.Create(Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 10, M(1200m), "Aluguel");
        var futureDay = FixedIncome.Create(Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 11, M(800m), "Freela futuro");
        var confirmed = FixedIncome.Create(Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 3, M(900m), "Dividendos");
        confirmed.ConfirmReceipt(account, YearMonth.Of(2026, 11), new DateOnly(2026, 11, 3), M(900m), today);
        var otherAccount = FixedIncome.Create(Guid.NewGuid(), OtherAccountId, YearMonth.Of(2026, 11), null, 2, M(7000m), "Outra conta");

        var alerts = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes: [overdue, dueToday, futureDay, confirmed, otherAccount],
            fixedExpenses: [],
            directExpenses: [],
            purchases: [],
            budgets: []);

        Assert.Equal(2, alerts.Count);

        // Overdue comes first (Danger, 5 days overdue)
        Assert.Equal(NotificationKind.PendingFixedIncome, alerts[0].Kind);
        Assert.Equal(NotificationSeverity.Danger, alerts[0].Severity);
        Assert.Equal("Salário", alerts[0].Subject);
        Assert.Equal(M(5000m), alerts[0].Amount);
        Assert.Equal(new DateOnly(2026, 11, 5), alerts[0].ReferenceDate);
        Assert.Equal(5, alerts[0].DaysDelta);

        // Due today comes second (Warning, 0 days delta)
        Assert.Equal(NotificationKind.PendingFixedIncome, alerts[1].Kind);
        Assert.Equal(NotificationSeverity.Warning, alerts[1].Severity);
        Assert.Equal("Aluguel", alerts[1].Subject);
        Assert.Equal(M(1200m), alerts[1].Amount);
        Assert.Equal(today, alerts[1].ReferenceDate);
        Assert.Equal(0, alerts[1].DaysDelta);
    }

    [Fact]
    public void Calculate_FixedIncome_PersistsOverdueAlertsFromPriorMonthsAcrossMonthBoundaries()
    {
        var today = new DateOnly(2026, 11, 5);
        var account = NewAccount(initialDate: new DateOnly(2026, 9, 1));

        // Ongoing salary expected day 28: Sep confirmed, Oct (M-1) unconfirmed -> must NOT vanish in Nov!
        // Nov 28 is in the future relative to Nov 5 so only Oct alerts.
        var salary = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 9), null, 28, M(5000m), "Salário");
        salary.ChangeAmountFrom(YearMonth.Of(2026, 10), M(5400m), new DateOnly(2026, 10, 1));
        salary.ConfirmReceipt(account, YearMonth.Of(2026, 9), new DateOnly(2026, 9, 28), M(5000m), today);

        // Ended M-1 contract (EndMonth = 2026-10) never confirmed -> still alerts in Nov!
        var endedContract = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), YearMonth.Of(2026, 10), 20, M(1500m), "Consultoria Out");

        // Future fixed income starting Dec 2026 -> ignored
        var futureContract = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 12), null, 5, M(2000m), "Projeto Dez");

        var alerts = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes: [salary, endedContract, futureContract],
            fixedExpenses: [],
            directExpenses: [],
            purchases: [],
            budgets: []);

        Assert.Equal(2, alerts.Count);

        // Earliest ReferenceDate first: Consultoria Out (Oct 20 -> 16 days overdue)
        Assert.Equal(NotificationKind.PendingFixedIncome, alerts[0].Kind);
        Assert.Equal(NotificationSeverity.Danger, alerts[0].Severity);
        Assert.Equal("Consultoria Out", alerts[0].Subject);
        Assert.Equal(new DateOnly(2026, 10, 20), alerts[0].ReferenceDate);
        Assert.Equal(M(1500m), alerts[0].Amount);
        Assert.Equal(16, alerts[0].DaysDelta);

        // Next: Salário M-1 (Oct 28 -> 8 days overdue, using Oct adjusted amount 5400)
        Assert.Equal(NotificationKind.PendingFixedIncome, alerts[1].Kind);
        Assert.Equal(NotificationSeverity.Danger, alerts[1].Severity);
        Assert.Equal("Salário", alerts[1].Subject);
        Assert.Equal(new DateOnly(2026, 10, 28), alerts[1].ReferenceDate);
        Assert.Equal(M(5400m), alerts[1].Amount);
        Assert.Equal(8, alerts[1].DaysDelta);

        // Confirming Oct salary immediately clears its M-1 alert
        salary.ConfirmReceipt(account, YearMonth.Of(2026, 10), new DateOnly(2026, 11, 2), M(5400m), today);
        var afterConfirm = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes: [salary, endedContract, futureContract],
            fixedExpenses: [],
            directExpenses: [],
            purchases: [],
            budgets: []);

        var remaining = Assert.Single(afterConfirm);
        Assert.Equal("Consultoria Out", remaining.Subject);
    }

    // ---------- 2. FixedExpense ----------

    [Fact]
    public void Calculate_FixedExpense_AlertsOverdueDueTodayAndWithin3Days_Excludes4DaysAndPaid()
    {
        var account = NewAccount();

        var unpaidFromOct = FixedExpense.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), YearMonth.Of(2026, 10), M(150m), "Internet Out", SystemCategories.ServicesId);
        var unpaidNov = FixedExpense.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, M(1800m), "Aluguel", SystemCategories.ServicesId);
        var paidNov = FixedExpense.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, M(100m), "Streaming", SystemCategories.EntertainmentId);
        paidNov.MarkAsPaid(YearMonth.Of(2026, 11), new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 30));

        // 4 days before Nov 30 (Nov 26): ONLY overdue Oct triggers (Danger); Nov is 4 days away (excluded)
        var onNov26 = ActiveNotificationsCalculator.Calculate(
            account,
            new DateOnly(2026, 11, 26),
            fixedIncomes: [],
            fixedExpenses: [unpaidFromOct, unpaidNov, paidNov],
            directExpenses: [],
            purchases: [],
            budgets: []);

        var onlyOverdue = Assert.Single(onNov26);
        Assert.Equal(NotificationKind.PendingFixedExpense, onlyOverdue.Kind);
        Assert.Equal(NotificationSeverity.Danger, onlyOverdue.Severity);
        Assert.Equal("Internet Out", onlyOverdue.Subject);
        Assert.Equal(new DateOnly(2026, 10, 31), onlyOverdue.ReferenceDate);
        Assert.Equal(26, onlyOverdue.DaysDelta);

        // 3 days before Nov 30 (Nov 27): overdue Oct (Danger) + Aluguel due in 3 days (Warning); paid excluded
        var onNov27 = ActiveNotificationsCalculator.Calculate(
            account,
            new DateOnly(2026, 11, 27),
            fixedIncomes: [],
            fixedExpenses: [unpaidFromOct, unpaidNov, paidNov],
            directExpenses: [],
            purchases: [],
            budgets: []);

        Assert.Equal(2, onNov27.Count);
        Assert.Equal(NotificationSeverity.Danger, onNov27[0].Severity);
        Assert.Equal("Internet Out", onNov27[0].Subject);
        Assert.Equal(NotificationSeverity.Warning, onNov27[1].Severity);
        Assert.Equal("Aluguel", onNov27[1].Subject);
        Assert.Equal(new DateOnly(2026, 11, 30), onNov27[1].ReferenceDate);
        Assert.Equal(3, onNov27[1].DaysDelta);

        // Exact due day (Nov 30): Aluguel due today (Warning, DaysDelta = 0)
        var onNov30 = ActiveNotificationsCalculator.Calculate(
            account,
            new DateOnly(2026, 11, 30),
            fixedIncomes: [],
            fixedExpenses: [unpaidNov, paidNov],
            directExpenses: [],
            purchases: [],
            budgets: []);

        var dueToday = Assert.Single(onNov30);
        Assert.Equal(NotificationSeverity.Warning, dueToday.Severity);
        Assert.Equal("Aluguel", dueToday.Subject);
        Assert.Equal(0, dueToday.DaysDelta);
    }

    // ---------- 3. Credit Card BillingCycle ----------

    [Fact]
    public void Calculate_CreditCardInvoiceDueSoon_AlertsWithin3DaysAndDangerOnDueDay_Excludes4DaysAndZeroBalance()
    {
        var account = NewAccount();
        var rule = CardBillingRule.Of(3, 12); // Closes Nov 3, due Nov 12
        var card = CreditCard.Create(CardId, AccountId, rule, "Nubank", M(5000m));

        // Purchase on Oct 20 -> closes Nov 3, due Nov 12 (R$ 450)
        var purchase = CreditCardPurchase.Create(
            Guid.NewGuid(), AccountId, CardId, new DateOnly(2026, 10, 20), M(450m), 1, 1, rule,
            SystemPurchaseConditions.OwnId, "Monitor", SystemCategories.ShoppingId);

        // 4 days before due (Nov 8): excluded
        var onNov8 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 8), [], [], [], [purchase], [], card);
        Assert.Empty(onNov8);

        // 3 days before due (Nov 9): Warning
        var onNov9 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 9), [], [], [], [purchase], [], card);
        var warn = Assert.Single(onNov9);
        Assert.Equal(NotificationKind.CreditCardInvoiceDueSoon, warn.Kind);
        Assert.Equal(NotificationSeverity.Warning, warn.Severity);
        Assert.Equal("Nubank", warn.Subject);
        Assert.Equal(M(450m), warn.Amount);
        Assert.Equal(new DateOnly(2026, 11, 12), warn.ReferenceDate);
        Assert.Equal(3, warn.DaysDelta);

        // Exact due day (Nov 12): Danger
        var onNov12 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 12), [], [], [], [purchase], [], card);
        var danger = Assert.Single(onNov12);
        Assert.Equal(NotificationKind.CreditCardInvoiceDueSoon, danger.Kind);
        Assert.Equal(NotificationSeverity.Danger, danger.Severity);
        Assert.Equal(0, danger.DaysDelta);

        // Zero-balance invoice (no purchases): excluded even on due day
        var zeroBalance = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 12), [], [], [], [], [], card);
        Assert.Empty(zeroBalance);
    }

    [Fact]
    public void Calculate_CreditCardCycleClosingSoon_AlertsWithin2Days_Excludes3Days()
    {
        var account = NewAccount();
        var rule = CardBillingRule.Of(10, 20); // Closes Nov 10
        var card = CreditCard.Create(CardId, AccountId, rule, "Cartão BB", M(4000m));

        // 3 days before closing (Nov 7): excluded
        var onNov7 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 7), [], [], [], [], [], card);
        Assert.Empty(onNov7);

        // 2 days before closing (Nov 8): Info
        var onNov8 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 8), [], [], [], [], [], card);
        var info = Assert.Single(onNov8);
        Assert.Equal(NotificationKind.CreditCardCycleClosingSoon, info.Kind);
        Assert.Equal(NotificationSeverity.Info, info.Severity);
        Assert.Equal("Cartão BB", info.Subject);
        Assert.Equal(new DateOnly(2026, 11, 10), info.ReferenceDate);
        Assert.Equal(2, info.DaysDelta);

        // Cross-month closing soon: Closes Dec 2, today is Nov 30 (2 days away)
        var crossMonthCard = CreditCard.Create(CardId, AccountId, CardBillingRule.Of(2, 12), "Inter", M(3000m));
        var onNov30 = ActiveNotificationsCalculator.Calculate(
            account, new DateOnly(2026, 11, 30), [], [], [], [], [], crossMonthCard);
        var crossInfo = Assert.Single(onNov30);
        Assert.Equal(NotificationKind.CreditCardCycleClosingSoon, crossInfo.Kind);
        Assert.Equal(NotificationSeverity.Info, crossInfo.Severity);
        Assert.Equal(new DateOnly(2026, 12, 2), crossInfo.ReferenceDate);
        Assert.Equal(2, crossInfo.DaysDelta);
    }

    // ---------- 4. Category Budgets ----------

    [Fact]
    public void Calculate_CategoryBudgets_Excludes84Percent_WarnsAt85Percent_DangerAt100PercentOrMore()
    {
        var today = new DateOnly(2026, 11, 15);
        var account = NewAccount();

        var foodBudget = CategoryBudget.Create(Guid.NewGuid(), AccountId, SystemCategories.FoodId, YearMonth.Of(2026, 11), null, M(1000m));
        var transportBudget = CategoryBudget.Create(Guid.NewGuid(), AccountId, SystemCategories.TransportId, YearMonth.Of(2026, 11), null, M(1000m));
        var shoppingBudget = CategoryBudget.Create(Guid.NewGuid(), AccountId, SystemCategories.ShoppingId, YearMonth.Of(2026, 11), null, M(1000m));

        // 84% (840) -> excluded; 85% (850) -> Warning; 105% (1050) -> Danger
        var foodSpend = DirectExpense.Create(Guid.NewGuid(), AccountId, new DateOnly(2026, 11, 5), M(840m), "Mercado", SystemCategories.FoodId);
        var transportSpend = DirectExpense.Create(Guid.NewGuid(), AccountId, new DateOnly(2026, 11, 6), M(850m), "Uber", SystemCategories.TransportId);
        var shoppingSpend = DirectExpense.Create(Guid.NewGuid(), AccountId, new DateOnly(2026, 11, 7), M(1050m), "Loja", SystemCategories.ShoppingId);

        Category[] categories =
        [
            Category.CreateSystem(SystemCategories.FoodId, "Alimentação"),
            Category.CreateSystem(SystemCategories.TransportId, "Transporte"),
            Category.CreateSystem(SystemCategories.ShoppingId, "Compras"),
        ];

        var alerts = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes: [],
            fixedExpenses: [],
            directExpenses: [foodSpend, transportSpend, shoppingSpend],
            purchases: [],
            budgets: [foodBudget, transportBudget, shoppingBudget],
            categories: categories);

        Assert.Equal(2, alerts.Count);

        Assert.Equal(NotificationKind.CategoryBudgetExceeded, alerts[0].Kind);
        Assert.Equal(NotificationSeverity.Danger, alerts[0].Severity);
        Assert.Equal("Compras", alerts[0].Subject);
        Assert.Equal(M(1050m), alerts[0].Amount);
        Assert.Equal(M(1000m), alerts[0].SecondaryAmount);
        Assert.Equal(105.0m, alerts[0].Percentage);

        Assert.Equal(NotificationKind.CategoryBudgetNearLimit, alerts[1].Kind);
        Assert.Equal(NotificationSeverity.Warning, alerts[1].Severity);
        Assert.Equal("Transporte", alerts[1].Subject);
        Assert.Equal(M(850m), alerts[1].Amount);
        Assert.Equal(M(1000m), alerts[1].SecondaryAmount);
        Assert.Equal(85.0m, alerts[1].Percentage);
    }

    // ---------- 5. Deterministic Ordering ----------

    [Fact]
    public void Calculate_OrdersDeterministically_BySeverityDangerWarningInfo_ThenByReferenceDateAscending()
    {
        var today = new DateOnly(2026, 11, 10);
        var account = NewAccount();

        // Info: card closes Nov 12 (2 days)
        var card = CreditCard.Create(CardId, AccountId, CardBillingRule.Of(12, 22), "Cartão", M(5000m));

        // Danger #1 (earliest date): FixedExpense overdue from Oct 31
        var overdueExpense = FixedExpense.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), YearMonth.Of(2026, 10), M(200m), "Luz Out", SystemCategories.ServicesId);

        // Danger #2 (later date): FixedIncome overdue from Nov 5
        var overdueIncome = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 5, M(5000m), "Salário");

        // Danger #3 (today): Budget exceeded on Nov 10
        var budget = CategoryBudget.Create(Guid.NewGuid(), AccountId, SystemCategories.FoodId, YearMonth.Of(2026, 11), null, M(500m));
        var spend = DirectExpense.Create(Guid.NewGuid(), AccountId, new DateOnly(2026, 11, 4), M(500m), "Mercado", SystemCategories.FoodId);

        // Warning: FixedIncome due today (Nov 10)
        var todayIncome = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 11), null, 10, M(1000m), "Aluguel");

        var alerts = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes: [todayIncome, overdueIncome],
            fixedExpenses: [overdueExpense],
            directExpenses: [spend],
            purchases: [],
            budgets: [budget],
            activeCard: card,
            categories: [Category.CreateSystem(SystemCategories.FoodId, "Alimentação")]);

        Assert.Equal(5, alerts.Count);

        // 1. Danger (2026-10-31)
        Assert.Equal(NotificationSeverity.Danger, alerts[0].Severity);
        Assert.Equal(new DateOnly(2026, 10, 31), alerts[0].ReferenceDate);

        // 2. Danger (2026-11-05)
        Assert.Equal(NotificationSeverity.Danger, alerts[1].Severity);
        Assert.Equal(new DateOnly(2026, 11, 5), alerts[1].ReferenceDate);

        // 3. Danger (2026-11-10)
        Assert.Equal(NotificationSeverity.Danger, alerts[2].Severity);
        Assert.Equal(new DateOnly(2026, 11, 10), alerts[2].ReferenceDate);

        // 4. Warning (2026-11-10)
        Assert.Equal(NotificationSeverity.Warning, alerts[3].Severity);
        Assert.Equal("Aluguel", alerts[3].Subject);

        // 5. Info (2026-11-12)
        Assert.Equal(NotificationSeverity.Info, alerts[4].Severity);
        Assert.Equal(new DateOnly(2026, 11, 12), alerts[4].ReferenceDate);
    }
}
