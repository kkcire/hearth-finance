using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Application.Exceptions;
using Hearth.Application.PurchaseConditions;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;

namespace Hearth.Application.FixedIncomes.UpdateFixedIncome;

public sealed class UpdateFixedIncomeHandler
{
    private readonly AccountAccessGuard _accountAccess;
    private readonly IFixedIncomeRepository _fixedIncomes;
    private readonly IPurchaseConditionRepository _conditions;
    private readonly IClock _clock;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateFixedIncomeHandler(
        AccountAccessGuard accountAccess,
        IFixedIncomeRepository fixedIncomes,
        IPurchaseConditionRepository conditions,
        IClock clock,
        IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(accountAccess);
        ArgumentNullException.ThrowIfNull(fixedIncomes);
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _accountAccess = accountAccess;
        _fixedIncomes = fixedIncomes;
        _conditions = conditions;
        _clock = clock;
        _unitOfWork = unitOfWork;
    }

    public async Task ExecuteAsync(
        UpdateFixedIncomeCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.EffectiveFromYear.HasValue != command.EffectiveFromMonth.HasValue)
        {
            throw new ArgumentException(
                "EffectiveFromYear and EffectiveFromMonth must either both be provided or both be null.",
                nameof(command));
        }

        if (!command.NewAmount.HasValue && command.EffectiveFromYear.HasValue)
        {
            throw new ArgumentException(
                "EffectiveFromYear and EffectiveFromMonth cannot be provided without NewAmount.",
                nameof(command));
        }

        Money? newAmount = command.NewAmount is { } rawAmount
            ? Money.FromDecimal(rawAmount)
            : null;
        YearMonth? explicitEffectiveFrom = command.EffectiveFromYear.HasValue
            ? YearMonth.Of(command.EffectiveFromYear.Value, command.EffectiveFromMonth!.Value)
            : null;

        _accountAccess.GetRequiredUserId();

        var income = await _fixedIncomes.GetByIdAsync(command.FixedIncomeId, cancellationToken)
                     ?? throw new NotFoundException(nameof(FixedIncome), command.FixedIncomeId);

        var account = await _accountAccess.EnsureCanAccessEntityAsync(
            income.AccountId, nameof(FixedIncome), income.Id, cancellationToken);

        var targetConditionId = command.ConditionId ?? income.ConditionId;
        if (targetConditionId != income.ConditionId)
        {
            await PurchaseConditionValidation.EnsureUsableForUserAsync(
                _conditions, account.OwnerUserId, targetConditionId, cancellationToken);
        }

        // Validate and apply details + optional amount change atomically so failures leave the entity untouched.
        YearMonth? effectiveFrom = null;
        if (newAmount.HasValue)
        {
            effectiveFrom = explicitEffectiveFrom
                ?? ClampDefaultEffectiveMonth(income.StartMonth, _clock.Today);
        }

        income.Update(
            command.Description,
            command.ExpectedDayOfMonth,
            targetConditionId,
            newAmount,
            effectiveFrom,
            _clock.Today);

        await _fixedIncomes.UpdateAsync(income, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static YearMonth ClampDefaultEffectiveMonth(YearMonth startMonth, DateOnly today)
    {
        var firstOpen = FixedIncome.FirstOpenMonth(today);
        return firstOpen > startMonth ? firstOpen : startMonth;
    }
}
