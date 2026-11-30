using Hearth.Application;
using Hearth.Application.Authorization;
using Hearth.Application.Exceptions;
using Hearth.Application.FixedIncomes.ConfirmFixedIncomeReceipt;
using Hearth.Application.FixedIncomes.CreateFixedIncome;
using Hearth.Application.FixedIncomes.DeleteFixedIncome;
using Hearth.Application.FixedIncomes.ListFixedIncomes;
using Hearth.Application.FixedIncomes.RevertFixedIncomeReceipt;
using Hearth.Application.FixedIncomes.StopFixedIncome;
using Hearth.Application.FixedIncomes.UpdateFixedIncome;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.Exceptions;
using Hearth.Domain.ValueObjects;
using Hearth.Tests.Application.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hearth.Tests.Application.FixedIncomes;

public sealed class FixedIncomeHandlersTests
{
    private static readonly DateOnly InitialDate = new(2026, 10, 1);

    private readonly InMemoryAccountRepository _accounts = new();
    private readonly FakeCurrentUser _currentUser = new();
    private readonly AccountAccessGuard _accountAccess;
    private readonly InMemoryPurchaseConditionRepository _conditions = new();
    private readonly InMemoryFixedIncomeRepository _fixedIncomes = new();
    private readonly FakeClock _clock = new(new DateOnly(2026, 11, 20));
    private readonly FakeUnitOfWork _unitOfWork = new();

    public FixedIncomeHandlersTests()
    {
        _accountAccess = new AccountAccessGuard(_accounts, _currentUser);
    }

    private async Task<Account> SeedAccountAsync()
    {
        var account = Account.Create(
            Guid.NewGuid(),
            FakeCurrentUser.DefaultUserId,
            "Conta Principal",
            Money.FromDecimal(1000m),
            TestTime.UtcOn(InitialDate));
        await _accounts.AddAsync(account);
        return account;
    }

    [Fact]
    public async Task CreateUpdateListConfirmRevertStopAndDelete_FullLifecycleWorksEndToEnd()
    {
        var account = await SeedAccountAsync();
        var pai = PurchaseCondition.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Pai");
        await _conditions.AddAsync(pai);

        // 1. Create
        var createHandler = new CreateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _unitOfWork);
        var id = await createHandler.ExecuteAsync(new CreateFixedIncomeCommand(
            account.Id, 2026, 10, null, null, 5, 5000m, "  Salário  "));

        Assert.NotEqual(Guid.Empty, id);

        // 2. Update details + salary adjustment starting Nov 2026
        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);
        await updateHandler.ExecuteAsync(new UpdateFixedIncomeCommand(
            id, "Salário CLT", 6, SystemPurchaseConditions.OwnId, NewAmount: 5500m, EffectiveFromYear: 2026, EffectiveFromMonth: 11));

        var listHandler = new ListFixedIncomesHandler(_accountAccess, _fixedIncomes, _conditions, _clock);

        // Oct still expects 5000 (history preserved), unconfirmed
        var octList = await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 10));
        var octItem = Assert.Single(octList);
        Assert.Equal("Salário CLT", octItem.Description);
        Assert.Equal(6, octItem.ExpectedDayOfMonth);
        Assert.Equal("Própria", octItem.ConditionName);
        Assert.True(octItem.IsOwn);
        Assert.True(octItem.IsActiveForMonth);
        Assert.Equal(5000m, octItem.ExpectedAmount);
        Assert.False(octItem.IsReceivedForMonth);
        Assert.Null(octItem.ReceivedOn);
        Assert.Null(octItem.ActualAmount);

        // 3. Confirm receipt in Nov with R$ 350 bonus (5850 vs 5500 expected)
        var confirmHandler = new ConfirmFixedIncomeReceiptHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork);
        var receipt = await confirmHandler.ExecuteAsync(new ConfirmFixedIncomeReceiptCommand(
            id, 2026, 11, new DateOnly(2026, 11, 6), 5850m));
        Assert.Equal(5850m, receipt.ActualAmount);
        Assert.Equal(new DateOnly(2026, 11, 6), receipt.ReceivedOn);

        // Duplicate month confirmation throws
        await Assert.ThrowsAsync<DomainException>(() => confirmHandler.ExecuteAsync(
            new ConfirmFixedIncomeReceiptCommand(id, 2026, 11, new DateOnly(2026, 11, 7), 5500m)));

        // List for Nov reflects receipt actual amount + date
        var novList = await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 11));
        var novItem = Assert.Single(novList);
        Assert.Equal(5500m, novItem.ExpectedAmount);
        Assert.True(novItem.IsReceivedForMonth);
        Assert.Equal(new DateOnly(2026, 11, 6), novItem.ReceivedOn);
        Assert.Equal(5850m, novItem.ActualAmount);

        // 4. Stop at Nov (protected against stopping before Nov confirmed receipt)
        var stopHandler = new StopFixedIncomeHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork);
        await Assert.ThrowsAsync<DomainException>(() => stopHandler.ExecuteAsync(
            new StopFixedIncomeCommand(id, 2026, 10)));

        await stopHandler.ExecuteAsync(new StopFixedIncomeCommand(id, 2026, 11));
        var decStopped = Assert.Single(await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 12)));
        Assert.False(decStopped.IsActiveForMonth);
        Assert.Null(decStopped.ExpectedAmount);

        // Reactivate (EndYear/EndMonth null)
        await stopHandler.ExecuteAsync(new StopFixedIncomeCommand(id, null, null));
        var decActive = Assert.Single(await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 12)));
        Assert.True(decActive.IsActiveForMonth);
        Assert.Equal(5500m, decActive.ExpectedAmount);

        // 5. Revert Nov receipt
        var revertHandler = new RevertFixedIncomeReceiptHandler(_accountAccess, _fixedIncomes, _unitOfWork);
        Assert.True(await revertHandler.ExecuteAsync(new RevertFixedIncomeReceiptCommand(id, 2026, 11)));
        Assert.False(await revertHandler.ExecuteAsync(new RevertFixedIncomeReceiptCommand(id, 2026, 11)));

        var novAfterRevert = Assert.Single(await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 11)));
        Assert.False(novAfterRevert.IsReceivedForMonth);
        Assert.Null(novAfterRevert.ActualAmount);

        // 6. Custom condition reflected in ConditionName / IsOwn
        await updateHandler.ExecuteAsync(new UpdateFixedIncomeCommand(id, "Repasse Pai", 10, pai.Id));
        var withCustomCondition = Assert.Single(await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 11)));
        Assert.Equal("Pai", withCustomCondition.ConditionName);
        Assert.False(withCustomCondition.IsOwn);

        // 7. Delete
        var deleteHandler = new DeleteFixedIncomeHandler(_accountAccess, _fixedIncomes, _unitOfWork);
        await deleteHandler.ExecuteAsync(new DeleteFixedIncomeCommand(id));
        Assert.Empty(await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id, 2026, 11)));
    }

    [Fact]
    public async Task Create_RejectsArchivedConditionAndPreTrackingStartMonth()
    {
        var account = await SeedAccountAsync();
        var archived = PurchaseCondition.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Antiga");
        archived.Archive();
        await _conditions.AddAsync(archived);

        var createHandler = new CreateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _unitOfWork);

        await Assert.ThrowsAsync<DomainException>(() => createHandler.ExecuteAsync(
            new CreateFixedIncomeCommand(account.Id, 2026, 10, null, null, 5, 1000m, "Teste", archived.Id)));

        await Assert.ThrowsAsync<DomainException>(() => createHandler.ExecuteAsync(
            new CreateFixedIncomeCommand(account.Id, 2026, 9, null, null, 5, 1000m, "Antes")));

        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task Handlers_PartialYearMonthOrOrphanEffectiveFrom_ThrowArgumentExceptionWithoutSaving()
    {
        var account = await SeedAccountAsync();
        var income = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 5, Money.FromDecimal(5000m), "Salário");
        await _fixedIncomes.AddAsync(income);

        var createHandler = new CreateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _unitOfWork);
        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);
        var stopHandler = new StopFixedIncomeHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork);
        var listHandler = new ListFixedIncomesHandler(_accountAccess, _fixedIncomes, _conditions, _clock);

        // Create: partial EndYear/EndMonth
        await Assert.ThrowsAsync<ArgumentException>(() => createHandler.ExecuteAsync(
            new CreateFixedIncomeCommand(account.Id, 2026, 10, 2026, null, 5, 1000m, "Parcial 1")));
        await Assert.ThrowsAsync<ArgumentException>(() => createHandler.ExecuteAsync(
            new CreateFixedIncomeCommand(account.Id, 2026, 10, null, 12, 5, 1000m, "Parcial 2")));

        // Update: partial EffectiveFromYear/EffectiveFromMonth and orphan EffectiveFrom without NewAmount
        await Assert.ThrowsAsync<ArgumentException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(income.Id, "Salário", 5, null, NewAmount: 5500m, EffectiveFromYear: 2026, EffectiveFromMonth: null)));
        await Assert.ThrowsAsync<ArgumentException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(income.Id, "Salário", 5, null, NewAmount: 5500m, EffectiveFromYear: null, EffectiveFromMonth: 11)));
        await Assert.ThrowsAsync<ArgumentException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(income.Id, "Salário", 5, null, NewAmount: null, EffectiveFromYear: 2026, EffectiveFromMonth: 11)));

        // Stop: partial EndYear/EndMonth
        await Assert.ThrowsAsync<ArgumentException>(() => stopHandler.ExecuteAsync(
            new StopFixedIncomeCommand(income.Id, 2026, null)));
        await Assert.ThrowsAsync<ArgumentException>(() => stopHandler.ExecuteAsync(
            new StopFixedIncomeCommand(income.Id, null, 12)));

        // List: partial Year/Month
        await Assert.ThrowsAsync<ArgumentException>(() => listHandler.ExecuteAsync(
            new ListFixedIncomesQuery(account.Id, 2026, null)));
        await Assert.ThrowsAsync<ArgumentException>(() => listHandler.ExecuteAsync(
            new ListFixedIncomesQuery(account.Id, null, 11)));

        Assert.Equal(0, _fixedIncomes.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task Update_FutureStartWithoutExplicitEffectiveFrom_ClampsToStartMonth()
    {
        var account = await SeedAccountAsync();
        // Today = 2026-11-20, StartMonth = 2027-01 (future)
        var futureIncome = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2027, 1), null, 5, Money.FromDecimal(5000m), "Contrato 2027");
        await _fixedIncomes.AddAsync(futureIncome);

        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);
        await updateHandler.ExecuteAsync(new UpdateFixedIncomeCommand(
            futureIncome.Id, "Contrato 2027 Reajustado", 10, null, NewAmount: 6200m));

        var reloaded = (await _fixedIncomes.GetByIdAsync(futureIncome.Id))!;
        Assert.Equal("Contrato 2027 Reajustado", reloaded.Description);
        Assert.Equal(10, reloaded.ExpectedDayOfMonth);
        var entry = Assert.Single(reloaded.AmountHistory);
        Assert.Equal(YearMonth.Of(2027, 1), entry.EffectiveFrom);
        Assert.Equal(Money.FromDecimal(6200m), entry.Amount);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task Update_WhenAmountOrDetailValidationFails_LeavesEntityCompletelyUntouchedAndDoesNotSave()
    {
        var account = await SeedAccountAsync();
        // Today = 2026-11-20 -> Oct 2026 is frozen
        var income = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 5, Money.FromDecimal(5000m), "Salário Original");
        await _fixedIncomes.AddAsync(income);

        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);

        // Frozen effectiveFrom fails -> description/day/condition must NOT be mutated
        await Assert.ThrowsAsync<DomainException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(
                income.Id, "Mutação Parcial", 15, SystemPurchaseConditions.OthersId,
                NewAmount: 5500m, EffectiveFromYear: 2026, EffectiveFromMonth: 10)));

        // Non-positive NewAmount fails -> details must NOT be mutated
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(
                income.Id, "Mutação Parcial", 15, SystemPurchaseConditions.OthersId,
                NewAmount: 0m, EffectiveFromYear: 2026, EffectiveFromMonth: 11)));

        // Invalid description with valid NewAmount fails -> AmountHistory must NOT be mutated
        await Assert.ThrowsAnyAsync<ArgumentException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(
                income.Id, "   ", 15, SystemPurchaseConditions.OwnId,
                NewAmount: 5500m, EffectiveFromYear: 2026, EffectiveFromMonth: 11)));

        var untouched = (await _fixedIncomes.GetByIdAsync(income.Id))!;
        Assert.Equal("Salário Original", untouched.Description);
        Assert.Equal(5, untouched.ExpectedDayOfMonth);
        Assert.Equal(SystemPurchaseConditions.OwnId, untouched.ConditionId);
        var entry = Assert.Single(untouched.AmountHistory);
        Assert.Equal(Money.FromDecimal(5000m), entry.Amount);
        Assert.Equal(0, _fixedIncomes.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task IdempotentRevertStopAndReactivate_SkipRepositoryUpdateAndSaveChanges()
    {
        var account = await SeedAccountAsync();
        var income = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 5, Money.FromDecimal(5000m), "Salário");
        await _fixedIncomes.AddAsync(income);

        var stopHandler = new StopFixedIncomeHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork);
        var revertHandler = new RevertFixedIncomeReceiptHandler(_accountAccess, _fixedIncomes, _unitOfWork);

        // Reactivating an already-ongoing income is a no-op -> 0 updates, 0 saves
        await stopHandler.ExecuteAsync(new StopFixedIncomeCommand(income.Id, null, null));
        Assert.Equal(0, _fixedIncomes.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);

        // Reverting a non-existent receipt returns false -> 0 updates, 0 saves
        Assert.False(await revertHandler.ExecuteAsync(new RevertFixedIncomeReceiptCommand(income.Id, 2026, 11)));
        Assert.Equal(0, _fixedIncomes.UpdateCount);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);

        // Stopping once saves; repeating StopAt with the exact same EndMonth is a no-op
        await stopHandler.ExecuteAsync(new StopFixedIncomeCommand(income.Id, 2026, 12));
        Assert.Equal(1, _fixedIncomes.UpdateCount);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);

        await stopHandler.ExecuteAsync(new StopFixedIncomeCommand(income.Id, 2026, 12));
        Assert.Equal(1, _fixedIncomes.UpdateCount);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);

        // Frozen stop/reactivate rejection leaves counts untouched
        var endedInPast = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), YearMonth.Of(2026, 10), 5, Money.FromDecimal(1000m), "Antiga");
        await _fixedIncomes.AddAsync(endedInPast);
        _clock.Today = new DateOnly(2026, 12, 5); // 2026-11 is now frozen

        await Assert.ThrowsAsync<DomainException>(() => stopHandler.ExecuteAsync(
            new StopFixedIncomeCommand(endedInPast.Id, null, null)));
        await Assert.ThrowsAsync<DomainException>(() => stopHandler.ExecuteAsync(
            new StopFixedIncomeCommand(income.Id, 2026, 10)));
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task Update_PreservesAlreadyAssignedArchivedCondition_AndRejectsSwitchingToAnotherArchivedCondition()
    {
        var account = await SeedAccountAsync();
        var archivedAssigned = PurchaseCondition.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Empresa Antiga");
        var archivedOther = PurchaseCondition.CreateForUser(Guid.NewGuid(), FakeCurrentUser.DefaultUserId, "Outra Arquivada");
        await _conditions.AddAsync(archivedAssigned);
        await _conditions.AddAsync(archivedOther);

        var income = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 5, Money.FromDecimal(5000m), "Salário", archivedAssigned.Id);
        await _fixedIncomes.AddAsync(income);

        archivedAssigned.Archive();
        archivedOther.Archive();

        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);

        // Keeping same archived condition (explicit or null) succeeds
        await updateHandler.ExecuteAsync(new UpdateFixedIncomeCommand(income.Id, "Salário Atual", 6, archivedAssigned.Id));
        await updateHandler.ExecuteAsync(new UpdateFixedIncomeCommand(income.Id, "Salário Atual 2", 7, ConditionId: null));
        Assert.Equal(archivedAssigned.Id, (await _fixedIncomes.GetByIdAsync(income.Id))!.ConditionId);
        Assert.Equal(2, _unitOfWork.SaveChangesCount);

        // Switching to a different archived condition is rejected without saving
        await Assert.ThrowsAsync<DomainException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(income.Id, "Troca", 7, archivedOther.Id)));
        Assert.Equal(2, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task CreateAndUpdate_RejectCrossUserConditionIdOnOwnAccount()
    {
        var userAId = Guid.NewGuid();
        var userBId = FakeCurrentUser.DefaultUserId;

        var userACondition = PurchaseCondition.CreateForUser(Guid.NewGuid(), userAId, "Condição Privada A");
        await _conditions.AddAsync(userACondition);

        var userBAccount = await SeedAccountAsync(); // owned by DefaultUserId (User B)
        var userBIncome = FixedIncome.Create(
            Guid.NewGuid(), userBAccount, YearMonth.Of(2026, 11), null, 5, Money.FromDecimal(4000m), "Minha Renda");
        await _fixedIncomes.AddAsync(userBIncome);

        var createHandler = new CreateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _unitOfWork);
        var updateHandler = new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork);

        await Assert.ThrowsAsync<NotFoundException>(() => createHandler.ExecuteAsync(
            new CreateFixedIncomeCommand(userBAccount.Id, 2026, 11, null, null, 5, 1000m, "Injeção", userACondition.Id)));

        await Assert.ThrowsAsync<NotFoundException>(() => updateHandler.ExecuteAsync(
            new UpdateFixedIncomeCommand(userBIncome.Id, "Injeção", 5, userACondition.Id)));

        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task List_DefaultsToCurrentMonth_OrdersDeterministically_AndNeverFallsBackToPropriaForThirdPartyCondition()
    {
        var account = await SeedAccountAsync();
        var missingCustomConditionId = Guid.NewGuid();

        // Intentionally not added to _conditions repository to verify non-own fallback behavior
        var thirdParty = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 10, Money.FromDecimal(900m), "Zebra Repasse", missingCustomConditionId);
        var ownSecond = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 10, Money.FromDecimal(2000m), "Aluguel", SystemPurchaseConditions.OwnId);
        var ownFirst = FixedIncome.Create(
            Guid.NewGuid(), account, YearMonth.Of(2026, 10), null, 5, Money.FromDecimal(5000m), "Salário", SystemPurchaseConditions.OwnId);

        await _fixedIncomes.AddAsync(thirdParty);
        await _fixedIncomes.AddAsync(ownSecond);
        await _fixedIncomes.AddAsync(ownFirst);

        var listHandler = new ListFixedIncomesHandler(_accountAccess, _fixedIncomes, _conditions, _clock);
        var items = await listHandler.ExecuteAsync(new ListFixedIncomesQuery(account.Id));

        Assert.Equal(3, items.Count);
        Assert.Equal(["Salário", "Aluguel", "Zebra Repasse"], items.Select(i => i.Description).ToArray());

        var thirdPartyDto = items[2];
        Assert.False(thirdPartyDto.IsOwn);
        Assert.NotEqual("Própria", thirdPartyDto.ConditionName);
        Assert.Equal("Outros", thirdPartyDto.ConditionName);
    }

    [Fact]
    public async Task Handlers_UnknownFixedIncome_ThrowNotFoundException()
    {
        var unknownId = Guid.NewGuid();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            new UpdateFixedIncomeHandler(_accountAccess, _fixedIncomes, _conditions, _clock, _unitOfWork)
                .ExecuteAsync(new UpdateFixedIncomeCommand(unknownId, "X", 5)));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            new StopFixedIncomeHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork)
                .ExecuteAsync(new StopFixedIncomeCommand(unknownId, 2026, 12)));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            new DeleteFixedIncomeHandler(_accountAccess, _fixedIncomes, _unitOfWork)
                .ExecuteAsync(new DeleteFixedIncomeCommand(unknownId)));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            new ConfirmFixedIncomeReceiptHandler(_accountAccess, _fixedIncomes, _clock, _unitOfWork)
                .ExecuteAsync(new ConfirmFixedIncomeReceiptCommand(unknownId, 2026, 11, new DateOnly(2026, 11, 5), 100m)));
        await Assert.ThrowsAsync<NotFoundException>(() =>
            new RevertFixedIncomeReceiptHandler(_accountAccess, _fixedIncomes, _unitOfWork)
                .ExecuteAsync(new RevertFixedIncomeReceiptCommand(unknownId, 2026, 11)));
    }

    [Fact]
    public void DependencyInjection_RegistersAllFixedIncomeHandlers()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        Assert.Contains(services, d => d.ServiceType == typeof(CreateFixedIncomeHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(UpdateFixedIncomeHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(StopFixedIncomeHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(DeleteFixedIncomeHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(ConfirmFixedIncomeReceiptHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(RevertFixedIncomeReceiptHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(ListFixedIncomesHandler));
    }
}
