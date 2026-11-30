using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.Exceptions;
using Hearth.Domain.ValueObjects;
using Xunit;

namespace Hearth.Tests.Domain.Entities;

public sealed class FixedIncomeTests
{
    private static readonly DateOnly DefaultToday = new(2026, 12, 31);

    private static Money M(decimal amount) => Money.FromDecimal(amount);

    private static YearMonth YM(int year, int month) => YearMonth.Of(year, month);

    private static FixedIncome NewFixedIncome(
        YearMonth? startMonth = null,
        YearMonth? endMonth = null,
        int expectedDayOfMonth = 5,
        decimal amount = 5000m,
        string description = "Salário",
        Guid? conditionId = null) =>
        FixedIncome.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            startMonth ?? YM(2026, 10),
            endMonth,
            expectedDayOfMonth,
            M(amount),
            description,
            conditionId);

    // ---------- 1. Creation invariants ----------

    [Fact]
    public void Create_StoresGivenValues_TrimsDescription_AndUsesSharedAmountChange()
    {
        var id = Guid.NewGuid();
        var accountId = Guid.NewGuid();

        var income = FixedIncome.Create(
            id, accountId, YM(2026, 10), YM(2027, 3), 5, M(5000m), "  Salário CLT  ");

        Assert.Equal(id, income.Id);
        Assert.Equal(accountId, income.AccountId);
        Assert.Equal(YM(2026, 10), income.StartMonth);
        Assert.Equal(YM(2027, 3), income.EndMonth);
        Assert.Equal(5, income.ExpectedDayOfMonth);
        Assert.Equal("Salário CLT", income.Description);
        Assert.Equal(SystemPurchaseConditions.OwnId, income.ConditionId);
        Assert.True(income.IsOwn);

        AmountChange entry = Assert.Single(income.AmountHistory);
        Assert.Equal(YM(2026, 10), entry.EffectiveFrom);
        Assert.Equal(M(5000m), entry.Amount);
        Assert.Empty(income.Receipts);
    }

    [Fact]
    public void Create_WithAccount_EnforcesTrackingStartMonthBoundary()
    {
        var account = Account.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Conta", M(1000m), TestTime.UtcOn(2026, 11, 15));

        Assert.Throws<DomainException>(() => FixedIncome.Create(
            Guid.NewGuid(), account, YM(2026, 10), null, 5, M(5000m), "Antes"));

        var valid = FixedIncome.Create(
            Guid.NewGuid(), account, YM(2026, 11), null, 5, M(5000m), "Válida");

        Assert.Equal(account.Id, valid.AccountId);
        Assert.Equal(YM(2026, 11), valid.StartMonth);
    }

    [Fact]
    public void Create_EmptyIdAccountIdOrConditionId_Throws()
    {
        Assert.Throws<ArgumentException>(() => FixedIncome.Create(
            Guid.Empty, Guid.NewGuid(), YM(2026, 10), null, 5, M(5000m), "Salário"));
        Assert.Throws<ArgumentException>(() => FixedIncome.Create(
            Guid.NewGuid(), Guid.Empty, YM(2026, 10), null, 5, M(5000m), "Salário"));
        Assert.Throws<ArgumentException>(() => FixedIncome.Create(
            Guid.NewGuid(), Guid.NewGuid(), YM(2026, 10), null, 5, M(5000m), "Salário", Guid.Empty));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(32)]
    public void Create_InvalidExpectedDayOfMonth_Throws(int invalidDay)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewFixedIncome(expectedDayOfMonth: invalidDay));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(31)]
    public void Create_BoundaryExpectedDayOfMonth_IsAccepted(int validDay)
    {
        var income = NewFixedIncome(expectedDayOfMonth: validDay);
        Assert.Equal(validDay, income.ExpectedDayOfMonth);
    }

    [Fact]
    public void Create_EndMonthBeforeStartMonth_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NewFixedIncome(startMonth: YM(2026, 10), endMonth: YM(2026, 9)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Create_NonPositiveAmount_Throws(decimal amount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewFixedIncome(amount: amount));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_BlankDescription_Throws(string? description)
    {
        Assert.ThrowsAny<ArgumentException>(() => NewFixedIncome(description: description!));
    }

    // ---------- 2. Default vs. custom condition ----------

    [Fact]
    public void Create_ConditionIdNullDefaultsToOwn_AndCustomConditionSetsIsOwnFalse()
    {
        var own = NewFixedIncome(conditionId: null);
        Assert.Equal(SystemPurchaseConditions.OwnId, own.ConditionId);
        Assert.True(own.IsOwn);

        var customId = Guid.NewGuid();
        var thirdParty = NewFixedIncome(conditionId: customId);
        Assert.Equal(customId, thirdParty.ConditionId);
        Assert.False(thirdParty.IsOwn);
    }

    // ---------- 3. Active window & StopAt ----------

    [Fact]
    public void IsActiveIn_RespectsInclusiveStartAndEndMonths()
    {
        var income = NewFixedIncome(startMonth: YM(2026, 5), endMonth: YM(2026, 8), amount: 5000m);

        Assert.False(income.IsActiveIn(YM(2026, 4)));
        Assert.True(income.IsActiveIn(YM(2026, 5)));
        Assert.True(income.IsActiveIn(YM(2026, 6)));
        Assert.True(income.IsActiveIn(YM(2026, 8)));
        Assert.False(income.IsActiveIn(YM(2026, 9)));

        Assert.Throws<DomainException>(() => income.GetExpectedAmountFor(YM(2026, 4)));
        Assert.Throws<DomainException>(() => income.GetExpectedAmountFor(YM(2026, 9)));
    }

    [Fact]
    public void StopAt_BeforeStartMonth_ThrowsDomainException()
    {
        var income = NewFixedIncome(startMonth: YM(2026, 10), amount: 5000m);

        Assert.Throws<DomainException>(() => income.StopAt(YM(2026, 9), new DateOnly(2026, 10, 15)));
        Assert.Null(income.EndMonth);
    }

    [Fact]
    public void StopAt_AndReactivate_ProtectConfirmedReceiptsAndSupportResuming()
    {
        var today = new DateOnly(2026, 11, 20);
        var income = NewFixedIncome(startMonth: YM(2026, 10), amount: 5000m);
        income.ConfirmReceipt(YM(2026, 11), new DateOnly(2026, 11, 5), M(5000m), today);

        // Cannot stop before a month with a confirmed receipt
        Assert.Throws<DomainException>(() => income.StopAt(YM(2026, 10), today));
        Assert.Null(income.EndMonth);

        // Stopping at Nov (inclusive) succeeds; repeating is idempotent (false)
        Assert.True(income.StopAt(YM(2026, 11), today));
        Assert.False(income.StopAt(YM(2026, 11), today));
        Assert.Equal(YM(2026, 11), income.EndMonth);
        Assert.False(income.IsActiveIn(YM(2026, 12)));

        // Reactivate clears EndMonth idempotently (Dec onward are open)
        Assert.True(income.Reactivate(today));
        Assert.False(income.Reactivate(today));
        Assert.Null(income.EndMonth);
        Assert.True(income.IsActiveIn(YM(2026, 12)));
    }

    [Fact]
    public void StopAt_AndReactivate_RejectMutatingPastFrozenMonths_AndPruneFutureHistoryOnStop()
    {
        var today = new DateOnly(2026, 11, 15); // FirstOpenMonth = 2026-11
        var income = NewFixedIncome(startMonth: YM(2026, 1), amount: 5000m);

        // Schedule future changes at 2026-12 and 2027-02
        income.ChangeAmountFrom(YM(2026, 12), M(5500m), today);
        income.ChangeAmountFrom(YM(2027, 2), M(6000m), today);
        Assert.Equal(3, income.AmountHistory.Count);

        // Stopping at 2026-09 would flip frozen month 2026-10 from active to inactive -> rejected
        Assert.Throws<DomainException>(() => income.StopAt(YM(2026, 9), today));
        Assert.Null(income.EndMonth);
        Assert.Equal(3, income.AmountHistory.Count);

        // Stopping at 2026-10 changes only open months (2026-11 onward) -> allowed AND prunes 2026-12 & 2027-02
        Assert.True(income.StopAt(YM(2026, 10), today));
        Assert.Equal(YM(2026, 10), income.EndMonth);
        var remaining = Assert.Single(income.AmountHistory);
        Assert.Equal(YM(2026, 1), remaining.EffectiveFrom);
        Assert.Equal(M(5000m), remaining.Amount);

        // Reactivating in 2026-11 succeeds (only 2026-11 onward become active) and pruned future changes stay gone
        Assert.True(income.Reactivate(today));
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2027, 2)));

        // If ended in 2026-09 when today was 2026-10-10, reactivating or extending later in 2026-11 is rejected
        var stoppedEarlier = NewFixedIncome(startMonth: YM(2026, 1), amount: 5000m);
        Assert.True(stoppedEarlier.StopAt(YM(2026, 9), new DateOnly(2026, 10, 10)));
        Assert.Throws<DomainException>(() => stoppedEarlier.Reactivate(today));
        Assert.Throws<DomainException>(() => stoppedEarlier.StopAt(YM(2026, 12), today));
        Assert.Equal(YM(2026, 9), stoppedEarlier.EndMonth);
    }

    // ---------- 4. Amount history ----------

    [Fact]
    public void ChangeAmountFrom_PreservesPreviousMonths_AppliesFromMOnward_AndReplacesSameMonthWithoutDuplicating()
    {
        var income = NewFixedIncome(startMonth: YM(2026, 1), amount: 5000m);

        // First adjustment at month M = Apr 2026 (while Apr is open)
        income.ChangeAmountFrom(YM(2026, 4), M(5500m), new DateOnly(2026, 4, 1));
        Assert.Equal(2, income.AmountHistory.Count);
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2026, 3))); // M - 1 preserved
        Assert.Equal(M(5500m), income.GetExpectedAmountFor(YM(2026, 4))); // M updated
        Assert.Equal(M(5500m), income.GetExpectedAmountFor(YM(2026, 5))); // M + 1 updated

        // Second adjustment for the EXACT SAME effectiveFrom (Apr 2026) replaces in place without duplicating
        income.ChangeAmountFrom(YM(2026, 4), M(5800m), new DateOnly(2026, 4, 20));
        Assert.Equal(2, income.AmountHistory.Count);
        Assert.Single(income.AmountHistory, change => change.EffectiveFrom == YM(2026, 4));
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2026, 3)));
        Assert.Equal(M(5800m), income.GetExpectedAmountFor(YM(2026, 4)));
        Assert.Equal(M(5800m), income.GetExpectedAmountFor(YM(2026, 5)));

        // Subsequent adjustment at Sep 2026 preserves Apr..Aug
        income.ChangeAmountFrom(YM(2026, 9), M(6200m), new DateOnly(2026, 9, 10));
        Assert.Equal(3, income.AmountHistory.Count);
        Assert.Equal(M(5800m), income.GetExpectedAmountFor(YM(2026, 8)));
        Assert.Equal(M(6200m), income.GetExpectedAmountFor(YM(2026, 9)));
        Assert.Equal(M(6200m), income.GetExpectedAmountFor(YM(2027, 1)));
    }

    [Fact]
    public void ChangeAmountFrom_BeforeStartAfterEndOrInClosedPastMonth_ThrowsDomainException()
    {
        var income = NewFixedIncome(startMonth: YM(2026, 5), endMonth: YM(2026, 10), amount: 5000m);
        var today = new DateOnly(2026, 8, 15); // FirstOpenMonth = 2026-08

        Assert.Throws<DomainException>(() => income.ChangeAmountFrom(YM(2026, 4), M(5500m), new DateOnly(2026, 4, 1)));
        Assert.Throws<DomainException>(() => income.ChangeAmountFrom(YM(2026, 11), M(5500m), today));
        Assert.Throws<DomainException>(() => income.ChangeAmountFrom(YM(2026, 7), M(5500m), today));
        Assert.Throws<ArgumentOutOfRangeException>(() => income.ChangeAmountFrom(YM(2026, 8), Money.Zero, today));
        Assert.Throws<ArgumentOutOfRangeException>(() => income.ChangeAmountFrom(YM(2026, 8), M(-10m), today));

        // Exact FirstOpenMonth (2026-08) succeeds
        income.ChangeAmountFrom(YM(2026, 8), M(5500m), today);
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2026, 7)));
        Assert.Equal(M(5500m), income.GetExpectedAmountFor(YM(2026, 8)));
    }

    // ---------- 5. Expected date clamping ----------

    [Fact]
    public void ExpectedDateIn_ClampsDay31ToLastDayOfShorterAndLeapMonths()
    {
        var income = NewFixedIncome(expectedDayOfMonth: 31);

        Assert.Equal(new DateOnly(2026, 2, 28), income.ExpectedDateIn(YM(2026, 2)));
        Assert.Equal(new DateOnly(2028, 2, 29), income.ExpectedDateIn(YM(2028, 2)));
        Assert.Equal(new DateOnly(2026, 4, 30), income.ExpectedDateIn(YM(2026, 4)));
        Assert.Equal(new DateOnly(2026, 10, 31), income.ExpectedDateIn(YM(2026, 10)));
    }

    // ---------- 6 & 7. Receipt confirmation & reversion ----------

    [Fact]
    public void ConfirmReceipt_SupportsBonusAndDiscountWithoutMutatingHistory_PreventsDuplicateMonth_AndRevertsCleanly()
    {
        var income = NewFixedIncome(startMonth: YM(2026, 10), amount: 5000m);

        // Oct: received with R$ 450 bonus
        var octReceipt = income.ConfirmReceipt(YM(2026, 10), new DateOnly(2026, 10, 5), M(5450m), DefaultToday);
        Assert.Equal(YM(2026, 10), octReceipt.Month);
        Assert.Equal(new DateOnly(2026, 10, 5), octReceipt.ReceivedOn);
        Assert.Equal(M(5450m), octReceipt.ActualAmount);
        Assert.True(income.IsReceivedIn(YM(2026, 10)));

        // Nov: received with R$ 200 discount
        var novReceipt = income.ConfirmReceipt(YM(2026, 11), new DateOnly(2026, 11, 6), M(4800m), DefaultToday);
        Assert.Equal(M(4800m), novReceipt.ActualAmount);

        // AmountHistory remains untouched by receipts
        var baseline = Assert.Single(income.AmountHistory);
        Assert.Equal(M(5000m), baseline.Amount);
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2026, 10)));
        Assert.Equal(M(5000m), income.GetExpectedAmountFor(YM(2026, 11)));

        // Duplicate month rejected
        Assert.Throws<DomainException>(() =>
            income.ConfirmReceipt(YM(2026, 10), new DateOnly(2026, 10, 7), M(5000m), DefaultToday));

        // Revert removes existing receipt (true) and returns false when none exists
        Assert.True(income.RevertReceipt(YM(2026, 10)));
        Assert.False(income.RevertReceipt(YM(2026, 10)));
        Assert.False(income.RevertReceipt(YM(2026, 12)));
        Assert.False(income.IsReceivedIn(YM(2026, 10)));
        Assert.Null(income.GetReceiptFor(YM(2026, 10)));

        var corrected = income.ConfirmReceipt(YM(2026, 10), new DateOnly(2026, 10, 6), M(5300m), DefaultToday);
        Assert.Equal(M(5300m), corrected.ActualAmount);
    }

    [Fact]
    public void ConfirmReceipt_RejectsFutureDateInactiveMonthNonPositiveAmountAndPreTrackingAccountDate()
    {
        var account = Account.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Conta", M(1000m), TestTime.UtcOn(2026, 10, 15));
        var income = FixedIncome.Create(
            Guid.NewGuid(), account, YM(2026, 10), YM(2026, 11), 5, M(5000m), "Salário");
        var today = new DateOnly(2026, 11, 10);

        Assert.Throws<DomainException>(() =>
            income.ConfirmReceipt(account, YM(2026, 11), today.AddDays(1), M(5000m), today));
        Assert.Throws<DomainException>(() =>
            income.ConfirmReceipt(account, YM(2026, 12), today, M(5000m), today));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            income.ConfirmReceipt(account, YM(2026, 11), today, Money.Zero, today));
        Assert.Throws<DomainException>(() =>
            income.ConfirmReceipt(account, YM(2026, 10), new DateOnly(2026, 9, 30), M(5000m), today));
    }

    [Fact]
    public void UpdateDetails_UpdatesDescriptionDayAndCondition_AndRejectsInvalidValuesWithoutMutating()
    {
        var income = NewFixedIncome();
        var otherCondition = Guid.NewGuid();

        income.UpdateDetails("  Aluguel sala  ", 15, otherCondition);

        Assert.Equal("Aluguel sala", income.Description);
        Assert.Equal(15, income.ExpectedDayOfMonth);
        Assert.Equal(otherCondition, income.ConditionId);
        Assert.False(income.IsOwn);

        Assert.ThrowsAny<ArgumentException>(() => income.UpdateDetails("   ", 10, SystemPurchaseConditions.OwnId));
        Assert.Throws<ArgumentException>(() => income.UpdateDetails(new string('A', DomainValidation.MaxDescriptionLength + 1), 10, SystemPurchaseConditions.OwnId));
        Assert.Throws<ArgumentOutOfRangeException>(() => income.UpdateDetails("Ok", 0, SystemPurchaseConditions.OwnId));
        Assert.Throws<ArgumentOutOfRangeException>(() => income.UpdateDetails("Ok", 32, SystemPurchaseConditions.OwnId));
        Assert.Throws<ArgumentException>(() => income.UpdateDetails("Ok", 10, Guid.Empty));

        // State preserved after rejected updates
        Assert.Equal("Aluguel sala", income.Description);
        Assert.Equal(15, income.ExpectedDayOfMonth);
        Assert.Equal(otherCondition, income.ConditionId);
    }

    [Fact]
    public void CreateAndMethods_ValidateNullGuardsDescriptionLengthPreTrackingMonthAndAccountMismatch()
    {
        var maxDesc = new string('X', DomainValidation.MaxDescriptionLength);
        var atLimit = NewFixedIncome(description: maxDesc);
        Assert.Equal(maxDesc, atLimit.Description);

        Assert.Throws<ArgumentException>(() => NewFixedIncome(description: new string('X', DomainValidation.MaxDescriptionLength + 1)));
        Assert.Throws<ArgumentNullException>(() => FixedIncome.Create(Guid.NewGuid(), (Account)null!, YM(2026, 10), null, 5, M(5000m), "Salário"));
        Assert.Throws<ArgumentNullException>(() => FixedIncome.Create(Guid.NewGuid(), Guid.NewGuid(), null!, null, 5, M(5000m), "Salário"));

        var account = Account.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Conta", M(1000m), TestTime.UtcOn(2026, 11, 15));
        var otherAccount = Account.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Outra", M(1000m), TestTime.UtcOn(2026, 10, 1));

        // Entity created by raw accountId starting before account's TrackingStartPeriod -> ConfirmReceipt(account, ...) blocks pre-tracking month
        var preTrackingIncome = FixedIncome.Create(
            Guid.NewGuid(), account.Id, YM(2026, 10), null, 5, M(5000m), "Salário");
        var today = new DateOnly(2026, 11, 20);

        Assert.Throws<DomainException>(() =>
            preTrackingIncome.ConfirmReceipt(account, YM(2026, 10), new DateOnly(2026, 11, 5), M(5000m), today));
        Assert.Throws<DomainException>(() =>
            preTrackingIncome.ConfirmReceipt(otherAccount, YM(2026, 11), new DateOnly(2026, 11, 5), M(5000m), today));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            preTrackingIncome.ConfirmReceipt(account, YM(2026, 11), new DateOnly(2026, 11, 5), M(-50m), today));

        Assert.Throws<ArgumentNullException>(() => atLimit.ExpectedDateIn(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.IsActiveIn(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.GetExpectedAmountFor(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.GetReceiptFor(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.IsReceivedIn(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.RevertReceipt(null!));
        Assert.Throws<ArgumentNullException>(() => atLimit.ChangeAmountFrom(null!, M(5000m), today));
        Assert.Throws<ArgumentNullException>(() => atLimit.StopAt(null!, today));
        Assert.Throws<ArgumentNullException>(() => atLimit.ConfirmReceipt((Account)null!, YM(2026, 10), today, M(5000m), today));
        Assert.Throws<ArgumentNullException>(() => atLimit.ConfirmReceipt(null!, today, M(5000m), today));
    }

    [Fact]
    public void Update_IsAtomicAndClampsDefaultEffectiveMonthForFutureStart()
    {
        var today = new DateOnly(2026, 11, 20);
        var futureIncome = NewFixedIncome(startMonth: YM(2027, 1), amount: 5000m, description: "Contrato");

        // Failure in amount (frozen past month) leaves details completely untouched
        var currentIncome = NewFixedIncome(startMonth: YM(2026, 1), amount: 5000m, description: "Salário");
        Assert.Throws<DomainException>(() => currentIncome.Update(
            "Novo Nome", 12, SystemPurchaseConditions.OthersId, M(6000m), YM(2026, 10), today));
        Assert.Equal("Salário", currentIncome.Description);
        Assert.Equal(5, currentIncome.ExpectedDayOfMonth);
        Assert.Equal(SystemPurchaseConditions.OwnId, currentIncome.ConditionId);
        Assert.Equal(M(5000m), currentIncome.GetExpectedAmountFor(YM(2026, 11)));

        // Failure in description leaves amount history completely untouched
        Assert.ThrowsAny<ArgumentException>(() => currentIncome.Update(
            "   ", 12, SystemPurchaseConditions.OwnId, M(6000m), YM(2026, 11), today));
        Assert.Single(currentIncome.AmountHistory);

        // Future start with null effectiveFrom clamps cleanly to StartMonth (2027-01)
        futureIncome.Update("Contrato Reajustado", 10, SystemPurchaseConditions.OwnId, M(6500m), null, today);
        Assert.Equal("Contrato Reajustado", futureIncome.Description);
        Assert.Equal(10, futureIncome.ExpectedDayOfMonth);
        var entry = Assert.Single(futureIncome.AmountHistory);
        Assert.Equal(YM(2027, 1), entry.EffectiveFrom);
        Assert.Equal(M(6500m), entry.Amount);
    }
}
