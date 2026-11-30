using Hearth.Domain.Exceptions;
using Hearth.Domain.ValueObjects;

namespace Hearth.Domain.Entities;

/// <summary>
/// A monthly recurring income (salary, retainer, rental income), active from a start month until
/// an optional end month. Keeps an effective-dated baseline amount history (<see cref="AmountChange"/>)
/// and monthly receipt confirmations (<see cref="FixedIncomeReceipt"/>) whose actual amount may differ
/// from the expected baseline (bonuses/deductions).
/// </summary>
public sealed class FixedIncome
{
    public const int MinExpectedDay = 1;
    public const int MaxExpectedDay = 31;

    private readonly List<AmountChange> _amountHistory;
    private readonly List<FixedIncomeReceipt> _receipts = [];

    private FixedIncome()
    {
        StartMonth = null!;
        Description = null!;
        _amountHistory = [];
    }

    private FixedIncome(
        Guid id,
        Guid accountId,
        YearMonth startMonth,
        YearMonth? endMonth,
        int expectedDayOfMonth,
        Money amount,
        string description,
        Guid conditionId)
    {
        Id = id;
        AccountId = accountId;
        StartMonth = startMonth;
        EndMonth = endMonth;
        ExpectedDayOfMonth = expectedDayOfMonth;
        Description = description;
        ConditionId = conditionId;
        _amountHistory = [new AmountChange(startMonth, amount)];
    }

    public Guid Id { get; }

    /// <summary>The account this fixed income belongs to.</summary>
    public Guid AccountId { get; }

    public string Description { get; private set; }

    /// <summary>
    /// Attribution condition (e.g., "Própria" for personal salary, or a third-party condition).
    /// Defaults to <see cref="SystemPurchaseConditions.OwnId"/>.
    /// </summary>
    public Guid ConditionId { get; private set; }

    /// <summary>True when this fixed income represents personal/own income.</summary>
    public bool IsOwn => ConditionId == SystemPurchaseConditions.OwnId;

    /// <summary>Expected calendar day of the month (1..31) when the income usually arrives.</summary>
    public int ExpectedDayOfMonth { get; private set; }

    /// <summary>The first month in which the fixed income is active (inclusive).</summary>
    public YearMonth StartMonth { get; }

    /// <summary>The last month in which the fixed income is active (inclusive). Null while ongoing.</summary>
    public YearMonth? EndMonth { get; private set; }

    /// <summary>Baseline amounts ordered by effective month. The first entry always starts at <see cref="StartMonth"/>.</summary>
    public IReadOnlyList<AmountChange> AmountHistory =>
        MonthlyAmountSchedule.OrderHistory(_amountHistory);

    /// <summary>Confirmed monthly receipts ordered by competence month (at most one per month).</summary>
    public IReadOnlyCollection<FixedIncomeReceipt> Receipts =>
        _receipts.OrderBy(receipt => receipt.Month).ToList().AsReadOnly();

    /// <summary>Allocation-free internal read access to receipts for domain calculators.</summary>
    internal IReadOnlyList<FixedIncomeReceipt> GetReceiptEntries() => _receipts;

    public static FixedIncome Create(
        Guid id,
        Account account,
        YearMonth startMonth,
        YearMonth? endMonth,
        int expectedDayOfMonth,
        Money amount,
        string description,
        Guid? conditionId = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        account.EnsureCanRegisterInMonth(startMonth);

        return Create(id, account.Id, startMonth, endMonth, expectedDayOfMonth, amount, description, conditionId);
    }

    public static FixedIncome Create(
        Guid id,
        Guid accountId,
        YearMonth startMonth,
        YearMonth? endMonth,
        int expectedDayOfMonth,
        Money amount,
        string description,
        Guid? conditionId = null)
    {
        DomainValidation.EnsureNotEmpty(id, nameof(id));
        DomainValidation.EnsureNotEmpty(accountId, nameof(accountId), "account id");
        MonthlyAmountSchedule.ValidatePeriod(startMonth, endMonth);
        ValidateExpectedDay(expectedDayOfMonth);
        DomainValidation.EnsurePositiveAmount(amount, nameof(amount), "income amount");
        var validDescription = DomainValidation.ValidateRequiredText(
            description, nameof(description), DomainValidation.MaxDescriptionLength);

        var resolvedConditionId = conditionId ?? SystemPurchaseConditions.OwnId;
        DomainValidation.EnsureNotEmpty(resolvedConditionId, nameof(conditionId), "income condition id");

        return new FixedIncome(
            id,
            accountId,
            startMonth,
            endMonth,
            expectedDayOfMonth,
            amount,
            validDescription,
            resolvedConditionId);
    }

    /// <summary>
    /// The first month that can still be changed: the current calendar month.
    /// Past calendar months are frozen and never change.
    /// </summary>
    public static YearMonth FirstOpenMonth(DateOnly today) => MonthlyAmountSchedule.FirstOpenMonth(today);

    public bool IsActiveIn(YearMonth month) =>
        MonthlyAmountSchedule.IsActiveIn(StartMonth, EndMonth, month);

    /// <summary>Returns the expected calendar date for the given month, clamped to the month's last day.</summary>
    public DateOnly ExpectedDateIn(YearMonth month)
    {
        ArgumentNullException.ThrowIfNull(month);

        var day = Math.Min(ExpectedDayOfMonth, DateTime.DaysInMonth(month.Year, month.Month));
        return new DateOnly(month.Year, month.Month, day);
    }

    /// <summary>Returns the expected baseline amount for an active month.</summary>
    /// <exception cref="DomainException">The fixed income is not active in <paramref name="month"/>.</exception>
    public Money GetExpectedAmountFor(YearMonth month) =>
        MonthlyAmountSchedule.AmountIn(StartMonth, EndMonth, _amountHistory, month)
        ?? throw new DomainException("The fixed income is not active in this month.");

    /// <summary>Returns the confirmed receipt for <paramref name="month"/>, or null if not yet received.</summary>
    public FixedIncomeReceipt? GetReceiptFor(YearMonth month)
    {
        ArgumentNullException.ThrowIfNull(month);

        return _receipts.FirstOrDefault(receipt => receipt.Month == month);
    }

    public bool IsReceivedIn(YearMonth month)
    {
        ArgumentNullException.ThrowIfNull(month);

        return _receipts.Any(receipt => receipt.Month == month);
    }

    public void UpdateDetails(string description, int expectedDayOfMonth, Guid conditionId)
    {
        var validDescription = DomainValidation.ValidateRequiredText(
            description, nameof(description), DomainValidation.MaxDescriptionLength);
        ValidateExpectedDay(expectedDayOfMonth);
        DomainValidation.EnsureNotEmpty(conditionId, nameof(conditionId), "income condition id");

        Description = validDescription;
        ExpectedDayOfMonth = expectedDayOfMonth;
        ConditionId = conditionId;
    }

    /// <summary>
    /// Atomically validates and updates details plus an optional baseline amount change so that
    /// any validation or domain failure leaves the entity untouched. When <paramref name="newAmount"/>
    /// is provided without <paramref name="effectiveFrom"/>, applies from
    /// <c>max(FirstOpenMonth(today), StartMonth)</c>.
    /// </summary>
    public void Update(
        string description,
        int expectedDayOfMonth,
        Guid conditionId,
        Money? newAmount,
        YearMonth? effectiveFrom,
        DateOnly today)
    {
        var validDescription = DomainValidation.ValidateRequiredText(
            description, nameof(description), DomainValidation.MaxDescriptionLength);
        ValidateExpectedDay(expectedDayOfMonth);
        DomainValidation.EnsureNotEmpty(conditionId, nameof(conditionId), "income condition id");

        if (newAmount is { } amount)
        {
            var firstOpen = MonthlyAmountSchedule.FirstOpenMonth(today);
            var resolvedEffectiveFrom = effectiveFrom
                ?? (firstOpen > StartMonth ? firstOpen : StartMonth);

            ValidateAmountChange(resolvedEffectiveFrom, amount, today);
            MonthlyAmountSchedule.ApplyAmountChange(_amountHistory, resolvedEffectiveFrom, amount);
        }

        Description = validDescription;
        ExpectedDayOfMonth = expectedDayOfMonth;
        ConditionId = conditionId;
    }

    /// <summary>
    /// Updates the baseline expected amount from <paramref name="effectiveFrom"/> onward without
    /// rewriting the history of earlier months. Past closed months (before
    /// <see cref="FirstOpenMonth(DateOnly)"/>) are frozen and cannot be changed. Replaces any
    /// existing scheduled entries at or after <paramref name="effectiveFrom"/>.
    /// </summary>
    public void ChangeAmountFrom(YearMonth effectiveFrom, Money newAmount, DateOnly today)
    {
        ValidateAmountChange(effectiveFrom, newAmount, today);
        MonthlyAmountSchedule.ApplyAmountChange(_amountHistory, effectiveFrom, newAmount);
    }

    private void ValidateAmountChange(YearMonth effectiveFrom, Money newAmount, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(effectiveFrom);
        DomainValidation.EnsurePositiveAmount(newAmount, nameof(newAmount), "income amount");

        if (effectiveFrom < StartMonth)
        {
            throw new DomainException("The effective month cannot be before the fixed income's start month.");
        }

        if (EndMonth is not null && effectiveFrom > EndMonth)
        {
            throw new DomainException("The fixed income has already ended before the effective month.");
        }

        if (effectiveFrom < MonthlyAmountSchedule.FirstOpenMonth(today))
        {
            throw new DomainException("Months that are already frozen cannot be changed.");
        }
    }

    /// <summary>
    /// Sets the last active month (inclusive). Only months that are still open can start or stop
    /// being active. Rejects stopping before <see cref="StartMonth"/> or before any month that
    /// already has a confirmed receipt, and prunes future amount changes past <paramref name="endMonth"/>.
    /// </summary>
    /// <returns>True if <see cref="EndMonth"/> changed; false if it was already <paramref name="endMonth"/>.</returns>
    public bool StopAt(YearMonth endMonth, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(endMonth);

        if (endMonth < StartMonth)
        {
            throw new DomainException("The end month cannot be before the start month.");
        }

        var hasChange = MonthlyAmountSchedule.ValidateEndChange(
            StartMonth,
            EndMonth,
            endMonth,
            today,
            "Months that are already frozen cannot be changed.");

        if (!hasChange)
        {
            return false;
        }

        if (_receipts.Any(receipt => receipt.Month > endMonth))
        {
            throw new DomainException(
                "A month after the new end month already has a confirmed receipt. Revert the receipt first.");
        }

        EndMonth = endMonth;
        _amountHistory.RemoveAll(change => change.EffectiveFrom > endMonth);
        return true;
    }

    /// <summary>
    /// Clears <see cref="EndMonth"/> so the fixed income becomes ongoing again, provided reactivation
    /// does not retroactively reopen past frozen months. Idempotent.
    /// </summary>
    public bool Reactivate(DateOnly today)
    {
        var hasChange = MonthlyAmountSchedule.ValidateReactivate(
            EndMonth,
            today,
            "Months that are already frozen cannot be changed.");

        if (!hasChange)
        {
            return false;
        }

        EndMonth = null;
        return true;
    }

    public FixedIncomeReceipt ConfirmReceipt(
        Account account,
        YearMonth month,
        DateOnly receivedOn,
        Money actualAmount,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Id != AccountId)
        {
            throw new DomainException("The fixed income does not belong to this account.");
        }

        account.EnsureCanRegisterInMonth(month);
        account.EnsureCanRegisterOn(receivedOn);

        return ConfirmReceipt(month, receivedOn, actualAmount, today);
    }

    /// <summary>
    /// Records the actual receipt for an active competence month, supporting bonuses or deductions
    /// (<paramref name="actualAmount"/> may differ from the expected baseline).
    /// </summary>
    /// <exception cref="DomainException">
    /// The receipt date is in the future, the fixed income is inactive in <paramref name="month"/>,
    /// or a receipt for <paramref name="month"/> is already confirmed.
    /// </exception>
    public FixedIncomeReceipt ConfirmReceipt(
        YearMonth month,
        DateOnly receivedOn,
        Money actualAmount,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(month);
        DomainValidation.EnsurePositiveAmount(actualAmount, nameof(actualAmount), "income amount");

        if (receivedOn > today)
        {
            throw new DomainException("A fixed income receipt cannot be confirmed on a future date.");
        }

        if (!IsActiveIn(month))
        {
            throw new DomainException("The fixed income is not active in this month.");
        }

        if (_receipts.Any(receipt => receipt.Month == month))
        {
            throw new DomainException("A receipt for this month is already confirmed. Revert it first.");
        }

        var receipt = new FixedIncomeReceipt(month, receivedOn, actualAmount);
        _receipts.Add(receipt);
        return receipt;
    }

    /// <summary>
    /// Removes the confirmed receipt for <paramref name="month"/> so it returns to expected/pending state.
    /// Idempotent.
    /// </summary>
    public bool RevertReceipt(YearMonth month)
    {
        ArgumentNullException.ThrowIfNull(month);

        return _receipts.RemoveAll(receipt => receipt.Month == month) > 0;
    }

    private static void ValidateExpectedDay(int expectedDayOfMonth)
    {
        if (expectedDayOfMonth < MinExpectedDay || expectedDayOfMonth > MaxExpectedDay)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedDayOfMonth),
                expectedDayOfMonth,
                $"The expected day of month must be between {MinExpectedDay} and {MaxExpectedDay}.");
        }
    }
}
