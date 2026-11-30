using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Application.CategoryBudgets.ListCategoryBudgets;
using Hearth.Application.Invoices.GetInvoiceSummary;
using Hearth.Application.Reports.GetMonthlyDashboard;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Infrastructure;
using Hearth.Infrastructure.Persistence;
using Hearth.Tests.Application.Fakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Hearth.Tests.Infrastructure.Persistence;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class InvoiceAndBudgetPersistenceTests : IAsyncLifetime
{
    private readonly PostgresFixture _fixture;

    public InvoiceAndBudgetPersistenceTests(PostgresFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(Guid UserId, Guid AccountId)> SeedUserAndAccountAsync()
    {
        var userId = Guid.CreateVersion7();
        var accountId = Guid.CreateVersion7();

        await using var scope = _fixture.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await users.AddAsync(User.Create(
            userId, "Erick", $"erick-{userId:N}@hearth.app", "hash-placeholder", new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)));
        await accounts.AddAsync(Account.Create(
            accountId, userId, "Conta", Money.FromDecimal(1000.00m), TestTime.UtcOn(new DateOnly(2026, 1, 1))));
        await uow.SaveChangesAsync();

        return (userId, accountId);
    }

    [Fact]
    public async Task GetInvoiceSummaryHandler_DerivesInvoiceDirectlyFromPersistedCardsAndPurchases()
    {
        var (userId, accountId) = await SeedUserAndAccountAsync();
        var cardId = Guid.CreateVersion7();
        var rule = CardBillingRule.Of(3, 12);

        await using (var scope = _fixture.CreateScope())
        {
            var cards = scope.ServiceProvider.GetRequiredService<ICreditCardRepository>();
            var purchases = scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await cards.AddAsync(CreditCard.Create(cardId, accountId, rule, "Nubank", Money.FromDecimal(3000.00m)));
            await purchases.AddAsync(CreditCardPurchase.Create(
                Guid.CreateVersion7(),
                accountId,
                cardId,
                new DateOnly(2026, 10, 10),
                Money.FromDecimal(300.00m),
                3,
                1,
                rule,
                SystemPurchaseConditions.OwnId,
                "Passagem",
                SystemCategories.TransportId));
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var guard = new AccountAccessGuard(
                scope.ServiceProvider.GetRequiredService<IAccountRepository>(),
                new FakeCurrentUser(userId));
            var handler = new GetInvoiceSummaryHandler(
                guard,
                scope.ServiceProvider.GetRequiredService<ICreditCardRepository>(),
                scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>(),
                new FakeClock(new DateOnly(2026, 11, 15)));

            var summary = await handler.ExecuteAsync(new GetInvoiceSummaryQuery(accountId, 2026, 11));

            Assert.True(summary.HasActiveCard);
            Assert.False(summary.IsEmptyWithoutCard);
            Assert.Equal(100.00m, summary.CalculatedAmount);
            Assert.Equal(InvoiceStatus.Paid, summary.Status);
            Assert.Equal(new DateOnly(2026, 11, 12), summary.DueDate);
            Assert.Single(summary.Installments);
        }
    }

    [Fact]
    public async Task CategoryBudgetRepository_PersistsUpdatesLookupsAndDeletesAcrossFreshScopes()
    {
        var (_, accountId) = await SeedUserAndAccountAsync();
        var categoryId = SystemCategories.TransportId;
        var budgetId = Guid.CreateVersion7();

        // Scope 1: Persist stateless CategoryBudget
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await budgets.AddAsync(CategoryBudget.Create(
                budgetId, accountId, categoryId, Money.FromDecimal(160.00m)));
            await uow.SaveChangesAsync();
        }

        // Scope 2: Reload via all lookup queries, update LimitAmount, and save
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            Assert.True(await budgets.ExistsByAccountAndCategoryAsync(accountId, categoryId));
            Assert.False(await budgets.ExistsByAccountAndCategoryAsync(accountId, SystemCategories.FoodId));
            Assert.True(await budgets.AnyByCategoryAsync(categoryId));
            Assert.False(await budgets.AnyByCategoryAsync(SystemCategories.FoodId));

            var byPair = await budgets.GetByAccountAndCategoryAsync(accountId, categoryId);
            Assert.NotNull(byPair);
            Assert.Equal(budgetId, byPair.Id);
            Assert.Equal(Money.FromDecimal(160.00m), byPair.LimitAmount);
            Assert.Null(await budgets.GetByAccountAndCategoryAsync(accountId, SystemCategories.FoodId));

            var loaded = await budgets.GetByIdAsync(budgetId);
            Assert.NotNull(loaded);
            Assert.True(loaded.UpdateLimit(Money.FromDecimal(200.00m)));
            Assert.False(loaded.UpdateLimit(Money.FromDecimal(200.00m)));

            await budgets.UpdateAsync(loaded);
            await uow.SaveChangesAsync();
        }

        // Scope 3: Verify persisted LimitAmount in fresh DbContext, then delete
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var reloaded = await budgets.GetByIdAsync(budgetId);
            Assert.NotNull(reloaded);
            Assert.Equal(Money.FromDecimal(200.00m), reloaded.LimitAmount);

            var byAccount = await budgets.GetByAccountAsync(accountId);
            var single = Assert.Single(byAccount);
            Assert.Equal(budgetId, single.Id);
            Assert.Equal(Money.FromDecimal(200.00m), single.LimitAmount);

            await budgets.DeleteAsync(reloaded);
            await uow.SaveChangesAsync();
        }

        // Scope 4: Verify deletion persisted cleanly
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();

            Assert.Null(await budgets.GetByIdAsync(budgetId));
            Assert.Null(await budgets.GetByAccountAndCategoryAsync(accountId, categoryId));
            Assert.False(await budgets.ExistsByAccountAndCategoryAsync(accountId, categoryId));
            Assert.False(await budgets.AnyByCategoryAsync(categoryId));
            Assert.Empty(await budgets.GetByAccountAsync(accountId));
        }
    }

    [Fact]
    public async Task CategoryBudget_IntegratesWithGetMonthlyDashboardHandlerAndListCategoryBudgetsHandler()
    {
        var (userId, accountId) = await SeedUserAndAccountAsync();
        var transportBudgetId = Guid.CreateVersion7();
        var foodBudgetId = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var directs = scope.ServiceProvider.GetRequiredService<IDirectExpenseRepository>();
            var fixedExpenses = scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await budgets.AddAsync(CategoryBudget.Create(
                transportBudgetId, accountId, SystemCategories.TransportId, Money.FromDecimal(200.00m)));
            await budgets.AddAsync(CategoryBudget.Create(
                foodBudgetId, accountId, SystemCategories.FoodId, Money.FromDecimal(400.00m)));

            // Nov 2026: Transport = 150 (75%), Food = 300 direct + 200 fixed = 500 (125%, exceeded by 100)
            await directs.AddAsync(DirectExpense.Create(
                Guid.CreateVersion7(), accountId, new DateOnly(2026, 11, 10), Money.FromDecimal(150.00m), "Ônibus", SystemCategories.TransportId));
            await directs.AddAsync(DirectExpense.Create(
                Guid.CreateVersion7(), accountId, new DateOnly(2026, 11, 5), Money.FromDecimal(300.00m), "Supermercado", SystemCategories.FoodId));
            await fixedExpenses.AddAsync(FixedExpense.Create(
                Guid.CreateVersion7(), accountId, YearMonth.Of(2026, 11), null, Money.FromDecimal(200.00m), "Marmitas", SystemCategories.FoodId));

            // Dec 2026: Transport = 50 (25%), Food = 200 fixed (50%)
            await directs.AddAsync(DirectExpense.Create(
                Guid.CreateVersion7(), accountId, new DateOnly(2026, 12, 8), Money.FromDecimal(50.00m), "Metrô", SystemCategories.TransportId));

            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var guard = new AccountAccessGuard(
                scope.ServiceProvider.GetRequiredService<IAccountRepository>(),
                new FakeCurrentUser(userId));
            var clock = new FakeClock(new DateOnly(2026, 11, 15));

            var dashboardHandler = new GetMonthlyDashboardHandler(
                guard,
                scope.ServiceProvider.GetRequiredService<ICreditCardRepository>(),
                scope.ServiceProvider.GetRequiredService<ICategoryRepository>(),
                scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>(),
                scope.ServiceProvider.GetRequiredService<IIncomeRepository>(),
                scope.ServiceProvider.GetRequiredService<IFixedIncomeRepository>(),
                scope.ServiceProvider.GetRequiredService<IDirectExpenseRepository>(),
                scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>(),
                scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>(),
                clock);

            var novDashboard = await dashboardHandler.ExecuteAsync(
                new GetMonthlyDashboardQuery(accountId, YearMonth.Of(2026, 11)));
            Assert.Equal(2, novDashboard.CategorySpending.Count);

            var novFood = Assert.Single(novDashboard.CategorySpending, c => c.CategoryId == SystemCategories.FoodId);
            Assert.Equal("Alimentação", novFood.CategoryName);
            Assert.Equal(400.00m, novFood.BudgetAmount);
            Assert.Equal(500.00m, novFood.AmountSpent);
            Assert.Equal(125.0m, novFood.BudgetUsagePercentage);

            var novTransport = Assert.Single(novDashboard.CategorySpending, c => c.CategoryId == SystemCategories.TransportId);
            Assert.Equal("Transporte", novTransport.CategoryName);
            Assert.Equal(200.00m, novTransport.BudgetAmount);
            Assert.Equal(150.00m, novTransport.AmountSpent);
            Assert.Equal(75.0m, novTransport.BudgetUsagePercentage);

            var decDashboard = await dashboardHandler.ExecuteAsync(
                new GetMonthlyDashboardQuery(accountId, YearMonth.Of(2026, 12)));
            var decTransport = Assert.Single(decDashboard.CategorySpending, c => c.CategoryId == SystemCategories.TransportId);
            Assert.Equal(200.00m, decTransport.BudgetAmount);
            Assert.Equal(50.00m, decTransport.AmountSpent);
            Assert.Equal(25.0m, decTransport.BudgetUsagePercentage);

            var listHandler = new ListCategoryBudgetsHandler(
                guard,
                scope.ServiceProvider.GetRequiredService<ICategoryRepository>(),
                scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>(),
                scope.ServiceProvider.GetRequiredService<IDirectExpenseRepository>(),
                scope.ServiceProvider.GetRequiredService<IFixedExpenseRepository>(),
                scope.ServiceProvider.GetRequiredService<ICreditCardPurchaseRepository>(),
                clock);

            // Default month (null -> clock.Today = Nov 2026), ordered by CategoryName
            var novBudgets = await listHandler.ExecuteAsync(new ListCategoryBudgetsQuery(accountId));
            Assert.Equal(2, novBudgets.Count);

            Assert.Equal(foodBudgetId, novBudgets[0].Id);
            Assert.Equal(accountId, novBudgets[0].AccountId);
            Assert.Equal(SystemCategories.FoodId, novBudgets[0].CategoryId);
            Assert.Equal("Alimentação", novBudgets[0].CategoryName);
            Assert.Equal(400.00m, novBudgets[0].LimitAmount);
            Assert.Equal(500.00m, novBudgets[0].SpentAmount);
            Assert.Equal(100.0m, novBudgets[0].FillPercentage);
            Assert.Equal(125.0m, novBudgets[0].UsagePercentage);
            Assert.True(novBudgets[0].IsExceeded);
            Assert.Equal(100.00m, novBudgets[0].ExcessAmount);

            Assert.Equal(transportBudgetId, novBudgets[1].Id);
            Assert.Equal("Transporte", novBudgets[1].CategoryName);
            Assert.Equal(200.00m, novBudgets[1].LimitAmount);
            Assert.Equal(150.00m, novBudgets[1].SpentAmount);
            Assert.Equal(75.0m, novBudgets[1].FillPercentage);
            Assert.Equal(75.0m, novBudgets[1].UsagePercentage);
            Assert.False(novBudgets[1].IsExceeded);
            Assert.Equal(0.00m, novBudgets[1].ExcessAmount);

            // Explicit month (Dec 2026) reuses the exact same stateless budgets
            var decBudgets = await listHandler.ExecuteAsync(
                new ListCategoryBudgetsQuery(accountId, YearMonth.Of(2026, 12)));
            Assert.Equal(2, decBudgets.Count);
            Assert.Equal(200.00m, decBudgets[0].SpentAmount);
            Assert.Equal(50.0m, decBudgets[0].UsagePercentage);
            Assert.False(decBudgets[0].IsExceeded);
            Assert.Equal(50.00m, decBudgets[1].SpentAmount);
            Assert.Equal(25.0m, decBudgets[1].UsagePercentage);
        }
    }

    [Fact]
    public async Task CategoryBudgetRepository_EnforcesUniqueConstraintPerAccountAndCategory_AllowsSameCategoryOnDifferentAccount()
    {
        var (userId, account1Id) = await SeedUserAndAccountAsync();
        var account2Id = Guid.CreateVersion7();

        await using (var scope = _fixture.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountRepository>();
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await accounts.AddAsync(Account.Create(
                account2Id, userId, "Conta 2", Money.Zero, TestTime.UtcOn(new DateOnly(2026, 1, 1))));
            await budgets.AddAsync(CategoryBudget.Create(
                Guid.CreateVersion7(), account1Id, SystemCategories.FoodId, Money.FromDecimal(500.00m)));
            await uow.SaveChangesAsync();
        }

        // Duplicate (AccountId, CategoryId) must fail via PostgreSQL unique index ux_category_budgets_account_id_category_id
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await budgets.AddAsync(CategoryBudget.Create(
                Guid.CreateVersion7(), account1Id, SystemCategories.FoodId, Money.FromDecimal(750.00m)));

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => uow.SaveChangesAsync());
            var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
            Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
            Assert.Equal("ux_category_budgets_account_id_category_id", pgEx.ConstraintName);
        }

        // Same CategoryId on a different AccountId succeeds
        var account2BudgetId = Guid.CreateVersion7();
        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            await budgets.AddAsync(CategoryBudget.Create(
                account2BudgetId, account2Id, SystemCategories.FoodId, Money.FromDecimal(750.00m)));
            await uow.SaveChangesAsync();
        }

        await using (var scope = _fixture.CreateScope())
        {
            var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();

            var b1 = await budgets.GetByAccountAndCategoryAsync(account1Id, SystemCategories.FoodId);
            var b2 = await budgets.GetByAccountAndCategoryAsync(account2Id, SystemCategories.FoodId);
            Assert.NotNull(b1);
            Assert.NotNull(b2);
            Assert.Equal(Money.FromDecimal(500.00m), b1.LimitAmount);
            Assert.Equal(account2BudgetId, b2.Id);
            Assert.Equal(Money.FromDecimal(750.00m), b2.LimitAmount);
        }
    }

    [Fact]
    public async Task SimplifyBudgetsToThresholdMigration_BackfillsLatestLimitDeduplicatesLegacyRowsAndEnforcesUniqueConstraint()
    {
        var upgradeDbName = $"hearth_budget_upgrade_{Guid.NewGuid():N}";
        var baseCsb = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString);
        var upgradeCsb = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = upgradeDbName };

        await using (var adminConn = new NpgsqlConnection(baseCsb.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{upgradeDbName}\";", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        try
        {
            var services = new ServiceCollection();
            services.AddInfrastructure(upgradeCsb.ConnectionString);
            await using var provider = services.BuildServiceProvider(validateScopes: true);

            var userId = Guid.CreateVersion7();
            var accountId = Guid.CreateVersion7();
            var multiChangeFoodId = Guid.CreateVersion7();
            var endedTransportId = Guid.CreateVersion7();
            var openTransportId = Guid.CreateVersion7();
            var earlierShoppingId = Guid.CreateVersion7();
            var laterShoppingId = Guid.CreateVersion7();

            // 1. Migrate up to the previous migration (AddFixedIncomes) and seed legacy budget tables
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HearthDbContext>();
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync("20261128045921_AddFixedIncomes");

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO users (id, name, email, password_hash, created_at_utc)
                    VALUES ({userId}, 'Erick', 'budget-migration@hearth.app', 'hash', TIMESTAMPTZ '2026-11-28 12:00:00+00');

                    INSERT INTO accounts (id, owner_user_id, name, initial_balance, tracking_start_date, is_initial_balance_confirmed, created_at)
                    VALUES ({accountId}, {userId}, 'Conta Principal', 1000.00, DATE '2026-01-01', true, TIMESTAMPTZ '2026-11-28 12:00:00+00');

                    INSERT INTO category_budgets (id, account_id, category_id, start_month, end_month)
                    VALUES
                        ({multiChangeFoodId}, {accountId}, {SystemCategories.FoodId}, 202601, NULL),
                        ({endedTransportId}, {accountId}, {SystemCategories.TransportId}, 202601, 202605),
                        ({openTransportId}, {accountId}, {SystemCategories.TransportId}, 202606, NULL),
                        ({earlierShoppingId}, {accountId}, {SystemCategories.ShoppingId}, 202601, 202603),
                        ({laterShoppingId}, {accountId}, {SystemCategories.ShoppingId}, 202604, 202608);

                    INSERT INTO category_budget_amount_changes (category_budget_id, effective_from, amount)
                    VALUES
                        ({multiChangeFoodId}, 202601, 300.00),
                        ({multiChangeFoodId}, 202605, 450.00),
                        ({multiChangeFoodId}, 202603, 350.00),
                        ({endedTransportId}, 202601, 200.00),
                        ({openTransportId}, 202606, 500.00),
                        ({earlierShoppingId}, 202601, 100.00),
                        ({laterShoppingId}, 202604, 275.00);
                    """);
            }

            // 2. Apply SimplifyBudgetsToThreshold migration onto populated database
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HearthDbContext>();
                await db.Database.MigrateAsync();

                var migratedBudgets = await db.CategoryBudgets
                    .AsNoTracking()
                    .OrderBy(b => b.CategoryId)
                    .ToListAsync();

                Assert.Equal(3, migratedBudgets.Count);

                // Scenario 1: Latest effective_from DESC (202605 -> 450.00, not 202601 or 202603)
                var food = Assert.Single(migratedBudgets, b => b.CategoryId == SystemCategories.FoodId);
                Assert.Equal(multiChangeFoodId, food.Id);
                Assert.Equal(Money.FromDecimal(450.00m), food.LimitAmount);

                // Scenario 2: Open-ended row wins over ended row for duplicate (account_id, category_id)
                var transport = Assert.Single(migratedBudgets, b => b.CategoryId == SystemCategories.TransportId);
                Assert.Equal(openTransportId, transport.Id);
                Assert.Equal(Money.FromDecimal(500.00m), transport.LimitAmount);

                // Scenario 3: Later-ended row (202608) wins over earlier-ended row (202603)
                var shopping = Assert.Single(migratedBudgets, b => b.CategoryId == SystemCategories.ShoppingId);
                Assert.Equal(laterShoppingId, shopping.Id);
                Assert.Equal(Money.FromDecimal(275.00m), shopping.LimitAmount);

                // Legacy child table and start_month/end_month columns must be gone
                var childTableExists = await db.Database
                    .SqlQueryRaw<int>(
                        """
                        SELECT COUNT(*)::int AS "Value"
                        FROM information_schema.tables
                        WHERE table_schema = 'public'
                          AND table_name = 'category_budget_amount_changes'
                        """)
                    .SingleAsync();
                Assert.Equal(0, childTableExists);

                var legacyColumnsCount = await db.Database
                    .SqlQueryRaw<int>(
                        """
                        SELECT COUNT(*)::int AS "Value"
                        FROM information_schema.columns
                        WHERE table_schema = 'public'
                          AND table_name = 'category_budgets'
                          AND column_name IN ('start_month', 'end_month')
                        """)
                    .SingleAsync();
                Assert.Equal(0, legacyColumnsCount);
            }

            // 3. Verify unique constraint ux_category_budgets_account_id_category_id is active after upgrade
            await using (var scope = provider.CreateAsyncScope())
            {
                var budgets = scope.ServiceProvider.GetRequiredService<ICategoryBudgetRepository>();
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

                await budgets.AddAsync(CategoryBudget.Create(
                    Guid.CreateVersion7(), accountId, SystemCategories.FoodId, Money.FromDecimal(900.00m)));

                var ex = await Assert.ThrowsAsync<DbUpdateException>(() => uow.SaveChangesAsync());
                var pgEx = Assert.IsType<PostgresException>(ex.InnerException);
                Assert.Equal(PostgresErrorCodes.UniqueViolation, pgEx.SqlState);
                Assert.Equal("ux_category_budgets_account_id_category_id", pgEx.ConstraintName);
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(baseCsb.ConnectionString);
            await adminConn.OpenAsync();
            await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{upgradeDbName}\" WITH (FORCE);", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }
}
