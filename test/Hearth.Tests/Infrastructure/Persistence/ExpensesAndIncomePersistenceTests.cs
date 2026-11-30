using Hearth.Application.Abstractions;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hearth.Tests.Infrastructure.Persistence;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ExpensesAndIncomePersistenceTests : IAsyncLifetime
{
    private readonly PostgresFixture _fixture;

    public ExpensesAndIncomePersistenceTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(Guid AccountId, Guid CardId, Guid CategoryId, Guid ConditionId)> SeedAccountCardAndCategoryAsync()
    {
        var userId = Guid.CreateVersion7();
        var accountId = Guid.CreateVersion7();
        var cardId = Guid.CreateVersion7();
        var categoryId = Guid.CreateVersion7();
        var conditionId = Guid.CreateVersion7();

        await using var scope = _fixture.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountRepository>();
        var cards = scope.ServiceProvider.GetRequiredService<ICreditCardRepository>();
        var categories = scope.ServiceProvider.GetRequiredService<ICategoryRepository>();
        var conditions = scope.ServiceProvider.GetRequiredService<IPurchaseConditionRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await users.AddAsync(User.Create(
            userId, "Erick", $"erick-{userId:N}@hearth.app", "hash-placeholder", new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)));
        await accounts.AddAsync(Account.Create(
            accountId, userId, "Conta", Money.FromDecimal(1000.00m), TestTime.UtcOn(new DateOnly(2026, 1, 1))));
        await cards.AddAsync(CreditCard.Create(
            cardId, accountId, CardBillingRule.Of(3, 12), "Nubank", Money.FromDecimal(3000.00m)));
        await categories.AddAsync(Category.CreateForUser(categoryId, userId, "Geral"));
        await conditions.AddAsync(PurchaseCondition.CreateForUser(conditionId, userId, "Viagem"));
        await uow.SaveChangesAsync();

        return (accountId, cardId, categoryId, conditionId);
    }

    [Fact]
    public async Task FixedExpenseRepository_PersistsAmountHistoryPaymentsUpdatesAndCascadeDelete()
    {
        var (accountId, _, categoryId, _) = await SeedAccountCardAndCategoryAsync();
        var expenseId = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var expense = FixedExpense.Create(
                expenseId, accountId, YearMonth.Of(2026, 1), null, Money.FromDecimal(1000.00m), "Aluguel", categoryId);
            expense.MarkAsPaid(YearMonth.Of(2026, 1), new DateOnly(2026, 1, 5), new DateOnly(2026, 12, 31));

            await repo.AddAsync(expense);
            await uow.SaveChangesAsync();
        }

        // Mutate tracked entity: add amount change, pay another month, revert first month, set EndMonth.
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var loaded = await repo.GetByIdAsync(expenseId);
            Assert.NotNull(loaded);
            Assert.True(loaded.IsPaid(YearMonth.Of(2026, 1)));

            loaded.ChangeAmount(Money.FromDecimal(1250.00m), new DateOnly(2026, 7, 10)); // effective 2026-07
            loaded.MarkAsPaid(YearMonth.Of(2026, 7), new DateOnly(2026, 7, 4), new DateOnly(2026, 12, 31));
            loaded.RevertPayment(YearMonth.Of(2026, 1));
            loaded.End(YearMonth.Of(2026, 12), new DateOnly(2026, 7, 10));

            await repo.UpdateAsync(loaded);
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            Assert.True(await repo.AnyByCategoryAsync(categoryId));

            var reloaded = await repo.GetByIdAsync(expenseId);
            Assert.NotNull(reloaded);
            Assert.Equal(YearMonth.Of(2026, 12), reloaded.EndMonth);
            Assert.Equal(2, reloaded.AmountHistory.Count);
            Assert.Equal(Money.FromDecimal(1000.00m), reloaded.AmountIn(YearMonth.Of(2026, 6)));
            Assert.Equal(Money.FromDecimal(1250.00m), reloaded.AmountIn(YearMonth.Of(2026, 7)));
            Assert.False(reloaded.IsPaid(YearMonth.Of(2026, 1)));
            Assert.Equal(new DateOnly(2026, 7, 4), reloaded.PaidOn(YearMonth.Of(2026, 7)));

            await repo.DeleteAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>();
            Assert.Null(await repo.GetByIdAsync(expenseId));
            Assert.False(await repo.AnyByCategoryAsync(categoryId));
        }
    }

    [Fact]
    public async Task DirectExpenseIncomeAndCreditCardPurchase_RoundTripAllFieldsAndConditions()
    {
        var (accountId, cardId, categoryId, conditionId) = await SeedAccountCardAndCategoryAsync();
        var directId = Guid.CreateVersion7();
        var incomeId = Guid.CreateVersion7();
        var purchaseId = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var directs = scope.ServiceProvider.GetRequiredService<IDirectExpenseRepository>();
            var incomes = scope.ServiceProvider.GetRequiredService<IIncomeRepository>();
            var purchases = scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await directs.AddAsync(DirectExpense.Create(
                directId, accountId, new DateOnly(2026, 10, 15), Money.FromDecimal(89.90m), "Mercado", categoryId));

            var income = Income.Create(
                incomeId, accountId, new DateOnly(2026, 11, 2), Money.FromDecimal(5000.00m), "Salário", conditionId);
            await incomes.AddAsync(income);

            await purchases.AddAsync(CreditCardPurchase.Create(
                purchaseId,
                accountId,
                cardId,
                new DateOnly(2026, 10, 10),
                Money.FromDecimal(300.00m),
                3,
                2,
                CardBillingRule.Of(3, 12),
                conditionId,
                "Hotel",
                categoryId));

            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var directs = scope.ServiceProvider.GetRequiredService<IDirectExpenseRepository>();
            var incomes = scope.ServiceProvider.GetRequiredService<IIncomeRepository>();
            var purchases = scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>();

            var direct = await directs.GetByIdAsync(directId);
            Assert.NotNull(direct);
            Assert.Equal(Money.FromDecimal(89.90m), direct.Amount);
            Assert.True(await directs.AnyByCategoryAsync(categoryId));

            var income = await incomes.GetByIdAsync(incomeId);
            Assert.NotNull(income);
            Assert.Equal(new DateOnly(2026, 11, 2), income.Date);
            Assert.Equal(YearMonth.Of(2026, 11), income.Month);
            Assert.True(income.IsReceivedOn(new DateOnly(2026, 11, 2)));
            Assert.False(income.IsReceivedOn(new DateOnly(2026, 11, 1)));
            Assert.Equal(conditionId, income.ConditionId);
            Assert.False(income.IsOwn);

            var purchase = await purchases.GetByIdAsync(purchaseId);
            Assert.NotNull(purchase);
            Assert.Equal(cardId, purchase.CreditCardId);
            Assert.Equal(conditionId, purchase.ConditionId);
            Assert.Equal(CardBillingRule.Of(3, 12), purchase.Rule);
            Assert.Equal(2, purchase.InitialInstallment);
            Assert.True(await purchases.AnyByCategoryAsync(categoryId));
            Assert.True(await purchases.AnyByCreditCardAsync(cardId));
        }
    }

    [Fact]
    public async Task FixedIncomeRepository_PersistsAmountHistoryReceiptsUpdatesAndCascadeDeleteViaSplitQuery()
    {
        var (accountId, _, _, conditionId) = await SeedAccountCardAndCategoryAsync();
        var incomeId = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var fixedIncome = FixedIncome.Create(
                incomeId, accountId, YearMonth.Of(2026, 1), null, 5, Money.FromDecimal(4000.00m), "Salário", conditionId);
            fixedIncome.ChangeAmountFrom(YearMonth.Of(2026, 7), Money.FromDecimal(4500.00m), new DateOnly(2026, 1, 15));
            fixedIncome.ConfirmReceipt(YearMonth.Of(2026, 1), new DateOnly(2026, 1, 5), Money.FromDecimal(4200.00m), new DateOnly(2026, 12, 31));

            await repo.AddAsync(fixedIncome);
            await uow.SaveChangesAsync();
        }

        // Reload via split query, mutate collections (add receipt, revert old receipt, update details & stop)
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var loaded = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(loaded);
            Assert.Equal(2, loaded.AmountHistory.Count);
            Assert.Single(loaded.Receipts);
            Assert.Equal(Money.FromDecimal(4200.00m), loaded.GetReceiptFor(YearMonth.Of(2026, 1))!.ActualAmount);

            loaded.UpdateDetails("Salário CLT", 6, conditionId);
            loaded.ConfirmReceipt(YearMonth.Of(2026, 7), new DateOnly(2026, 7, 6), Money.FromDecimal(4800.00m), new DateOnly(2026, 12, 31));
            loaded.RevertReceipt(YearMonth.Of(2026, 1));
            loaded.StopAt(YearMonth.Of(2026, 12), new DateOnly(2026, 7, 10));

            await repo.UpdateAsync(loaded);
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var byAccount = await repo.GetByAccountAsync(accountId);
            var reloaded = Assert.Single(byAccount);
            Assert.Equal("Salário CLT", reloaded.Description);
            Assert.Equal(6, reloaded.ExpectedDayOfMonth);
            Assert.Equal(YearMonth.Of(2026, 12), reloaded.EndMonth);
            Assert.Equal(2, reloaded.AmountHistory.Count);
            Assert.Equal(Money.FromDecimal(4000.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 6)));
            Assert.Equal(Money.FromDecimal(4500.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 7)));
            Assert.False(reloaded.IsReceivedIn(YearMonth.Of(2026, 1)));
            var julReceipt = reloaded.GetReceiptFor(YearMonth.Of(2026, 7));
            Assert.NotNull(julReceipt);
            Assert.Equal(new DateOnly(2026, 7, 6), julReceipt.ReceivedOn);
            Assert.Equal(Money.FromDecimal(4800.00m), julReceipt.ActualAmount);

            await repo.DeleteAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var db = scope.ServiceProvider.GetRequiredService<HearthDbContext>();
            Assert.Null(await repo.GetByIdAsync(incomeId));

            var remainingChanges = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM fixed_income_amount_changes WHERE fixed_income_id = {0}", incomeId)
                .SingleAsync();
            var remainingReceipts = await db.Database
                .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM fixed_income_receipts WHERE fixed_income_id = {0}", incomeId)
                .SingleAsync();
            Assert.Equal(0, remainingChanges);
            Assert.Equal(0, remainingReceipts);
        }
    }

    [Fact]
    public async Task FixedIncomeRepository_TrackedSameMonthAndNewMonthChangeAmountFrom_SavesWithoutCompositeKeyConflictAndSupportsReactivateAndPruning()
    {
        var (accountId, _, _, conditionId) = await SeedAccountCardAndCategoryAsync();
        var incomeId = Guid.CreateVersion7();

        // Scope 1: Persist initial FixedIncome (StartMonth = 2026-01, amount = 4000)
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var income = FixedIncome.Create(
                incomeId, accountId, YearMonth.Of(2026, 1), null, 5, Money.FromDecimal(4000.00m), "Salário", conditionId);

            await repo.AddAsync(income);
            await uow.SaveChangesAsync();
        }

        // Scope 2: Load tracked entity, replace SAME EffectiveFrom (2026-01) AND add a NEW EffectiveFrom (2026-06)
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var tracked = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(tracked);

            tracked.ChangeAmountFrom(YearMonth.Of(2026, 1), Money.FromDecimal(4300.00m), new DateOnly(2026, 1, 15));
            tracked.ChangeAmountFrom(YearMonth.Of(2026, 6), Money.FromDecimal(4800.00m), new DateOnly(2026, 6, 10));

            await repo.UpdateAsync(tracked);
            await uow.SaveChangesAsync();
        }

        // Scope 3: Reload in fresh DbContext, verify persisted values, then replace SAME 2026-06 AND add future 2026-10
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var reloaded = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(reloaded);
            Assert.Equal(2, reloaded.AmountHistory.Count);
            Assert.Equal(Money.FromDecimal(4300.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 1)));
            Assert.Equal(Money.FromDecimal(4800.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 6)));

            reloaded.ChangeAmountFrom(YearMonth.Of(2026, 6), Money.FromDecimal(5100.00m), new DateOnly(2026, 6, 20));
            reloaded.ChangeAmountFrom(YearMonth.Of(2026, 10), Money.FromDecimal(5500.00m), new DateOnly(2026, 6, 20));

            await repo.UpdateAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        // Scope 4: Reload, verify 3 entries, StopAt(2026-08) pruning future 2026-10 from PostgreSQL
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var reloaded = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(reloaded);
            Assert.Equal(3, reloaded.AmountHistory.Count);
            Assert.Equal(Money.FromDecimal(5100.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 6)));
            Assert.Equal(Money.FromDecimal(5500.00m), reloaded.GetExpectedAmountFor(YearMonth.Of(2026, 10)));

            Assert.True(reloaded.StopAt(YearMonth.Of(2026, 8), new DateOnly(2026, 8, 15)));

            await repo.UpdateAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        // Scope 5: Reload, verify EndMonth = 2026-08 and 2026-10 pruned, then Reactivate() -> EndMonth = NULL
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var reloaded = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(reloaded);
            Assert.Equal(YearMonth.Of(2026, 8), reloaded.EndMonth);
            Assert.Equal(2, reloaded.AmountHistory.Count);
            Assert.DoesNotContain(reloaded.AmountHistory, c => c.EffectiveFrom == YearMonth.Of(2026, 10));

            Assert.True(reloaded.Reactivate(new DateOnly(2026, 8, 20)));

            await repo.UpdateAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        // Scope 6: Final reload confirms EndMonth is NULL and pruned 2026-10 never resurfaced
        await using (var scope = _fixture.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();

            var final = await repo.GetByIdAsync(incomeId);
            Assert.NotNull(final);
            Assert.Null(final.EndMonth);
            Assert.Equal(2, final.AmountHistory.Count);
            Assert.Equal(Money.FromDecimal(5100.00m), final.GetExpectedAmountFor(YearMonth.Of(2026, 10)));
        }
    }

    [Fact]
    public async Task FixedIncomeRepository_EnforcesMultiAccountIsolationAndForeignKeyRestrictConstraints()
    {
        var userId = Guid.CreateVersion7();
        var accountAId = Guid.CreateVersion7();
        var accountBId = Guid.CreateVersion7();
        var conditionId = Guid.CreateVersion7();
        var incomeAId = Guid.CreateVersion7();
        var incomeBId = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountRepository>();
            var conditions = scope.ServiceProvider.GetRequiredService<IPurchaseConditionRepository>();
            var fixedIncomes = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await users.AddAsync(User.Create(
                userId, "Erick", $"isolation-{userId:N}@hearth.app", "hash-placeholder", new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)));
            await accounts.AddAsync(Account.Create(
                accountAId, userId, "Conta A", Money.FromDecimal(1000m), TestTime.UtcOn(new DateOnly(2026, 1, 1))));
            await accounts.AddAsync(Account.Create(
                accountBId, userId, "Conta B", Money.FromDecimal(2000m), TestTime.UtcOn(new DateOnly(2026, 1, 1))));
            await conditions.AddAsync(PurchaseCondition.CreateForUser(conditionId, userId, "Cliente X"));

            await fixedIncomes.AddAsync(FixedIncome.Create(
                incomeAId, accountAId, YearMonth.Of(2026, 1), null, 5, Money.FromDecimal(5000m), "Salário A", conditionId));
            await fixedIncomes.AddAsync(FixedIncome.Create(
                incomeBId, accountBId, YearMonth.Of(2026, 1), null, 10, Money.FromDecimal(3000m), "Salário B"));

            await uow.SaveChangesAsync();
        }

        // Verify multi-account isolation in GetByAccountAsync
        await using (var scope = _fixture.CreateScope())
        {
            var fixedIncomes = scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>();

            var fromA = await fixedIncomes.GetByAccountAsync(accountAId);
            var fromB = await fixedIncomes.GetByAccountAsync(accountBId);

            Assert.Equal(incomeAId, Assert.Single(fromA).Id);
            Assert.Equal(incomeBId, Assert.Single(fromB).Id);
        }

        // Verify FK DeleteBehavior.Restrict on accounts
        await using (var scope = _fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HearthDbContext>();
            var accountA = await db.Accounts.SingleAsync(a => a.Id == accountAId);
            db.Accounts.Remove(accountA);

            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        // Verify FK DeleteBehavior.Restrict on purchase_conditions
        await using (var scope = _fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HearthDbContext>();
            var condition = await db.PurchaseConditions.SingleAsync(c => c.Id == conditionId);
            db.PurchaseConditions.Remove(condition);

            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }
}
