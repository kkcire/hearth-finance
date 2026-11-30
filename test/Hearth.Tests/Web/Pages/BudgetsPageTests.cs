using Bunit;
using Hearth.Application.Categories.ArchiveCategory;
using Hearth.Application.Categories.CreateCategory;
using Hearth.Application.CategoryBudgets;
using Hearth.Application.CategoryBudgets.CreateCategoryBudget;
using Hearth.Application.CategoryBudgets.ListCategoryBudgets;
using Hearth.Application.DirectExpenses.RegisterDirectExpense;
using Hearth.Domain;
using Hearth.Domain.Entities;
using Hearth.Domain.ValueObjects;
using Hearth.Web.Components.Pages;
using MudBlazor;

namespace Hearth.Tests.Web.Pages;

public sealed class BudgetsPageTests : WebTestBase
{
    [Fact]
    public async Task RendersThreeZoneProgressStripsWithIconsSpentFillExceededAndNoPeriodLabels()
    {
        Clock.Today = new DateOnly(2026, 11, 20);
        var accountId = await SeedAccountAsync(initialBalanceDate: new DateOnly(2026, 10, 1));

        var transportBudget = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.TransportId, 200m), ct),
            showErrorSnackbar: false);
        var foodBudget = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.FoodId, 250m), ct),
            showErrorSnackbar: false);
        var shoppingBudget = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.ShoppingId, 250m), ct),
            showErrorSnackbar: false);

        var transportId = transportBudget.Value;
        var foodId = foodBudget.Value;
        var shoppingId = shoppingBudget.Value;

        // Food: 180 / 250 = 72%; Shopping: 264.75 / 250 = exceeded (+14.75); Transport: 0 / 200 = 0%
        await Executor.ExecuteAsync<RegisterDirectExpenseHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new RegisterDirectExpenseCommand(
                accountId, new DateOnly(2026, 11, 10), 180m, "Supermercado", SystemCategories.FoodId), ct),
            showErrorSnackbar: false);
        await Executor.ExecuteAsync<RegisterDirectExpenseHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new RegisterDirectExpenseCommand(
                accountId, new DateOnly(2026, 11, 12), 264.75m, "Tênis", SystemCategories.ShoppingId), ct),
            showErrorSnackbar: false);

        Render<MudPopoverProvider>();
        var cut = Render<BudgetsPage>();

        Assert.NotEmpty(cut.FindAll("[data-testid='budgets-list']"));

        // Legacy period/history columns and copy must be completely absent
        Assert.DoesNotContain("Vigência", cut.Markup);
        Assert.DoesNotContain("Em aberto", cut.Markup);
        Assert.DoesNotContain("Histórico", cut.Markup);

        // Transport (0% spent — normal slate state)
        var transportRow = cut.Find($"[data-testid='budget-row-{transportId}']");
        Assert.DoesNotContain("is-exceeded", transportRow.ClassList);
        var transportIcon = cut.Find($"[data-testid='budget-icon-{transportId}']");
        Assert.DoesNotContain("is-exceeded", transportIcon.ClassList);
        Assert.Equal("transport", transportIcon.GetAttribute("data-icon-key"));
        Assert.NotNull(transportIcon.QuerySelector("svg"));
        Assert.Equal("Transporte", cut.Find($"[data-testid='budget-name-{transportId}']").TextContent.Trim());
        var transportSpent = cut.Find($"[data-testid='budget-spent-{transportId}']");
        Assert.Contains("0,00", transportSpent.TextContent);
        Assert.Contains("gastos", transportSpent.TextContent);
        Assert.DoesNotContain("Excedido em", transportSpent.TextContent);
        var transportFill = cut.Find($"[data-testid='budget-fill-{transportId}']");
        Assert.DoesNotContain("is-exceeded", transportFill.ClassList);
        Assert.Contains("width: 0%;", transportFill.GetAttribute("style"));
        Assert.Equal("0", transportFill.GetAttribute("aria-valuenow"));
        Assert.Contains("200,00", cut.Find($"[data-testid='budget-limit-{transportId}']").TextContent);

        // Food (72% spent — normal slate state)
        var foodRow = cut.Find($"[data-testid='budget-row-{foodId}']");
        Assert.DoesNotContain("is-exceeded", foodRow.ClassList);
        var foodIcon = cut.Find($"[data-testid='budget-icon-{foodId}']");
        Assert.DoesNotContain("is-exceeded", foodIcon.ClassList);
        Assert.Equal("food", foodIcon.GetAttribute("data-icon-key"));
        Assert.NotNull(foodIcon.QuerySelector("svg"));
        Assert.Equal("Alimentação", cut.Find($"[data-testid='budget-name-{foodId}']").TextContent.Trim());
        var foodSpent = cut.Find($"[data-testid='budget-spent-{foodId}']");
        Assert.Contains("180,00", foodSpent.TextContent);
        Assert.Contains("gastos", foodSpent.TextContent);
        Assert.DoesNotContain("Excedido em", foodSpent.TextContent);
        var foodFill = cut.Find($"[data-testid='budget-fill-{foodId}']");
        Assert.DoesNotContain("is-exceeded", foodFill.ClassList);
        Assert.Contains("width: 72%;", foodFill.GetAttribute("style"));
        Assert.Equal("72", foodFill.GetAttribute("aria-valuenow"));
        Assert.Contains("250,00", cut.Find($"[data-testid='budget-limit-{foodId}']").TextContent);

        // Shopping (exceeded: 264,75 / 250,00 -> Excedido em R$ 14,75, crimson state clamped to 100%)
        var shoppingRow = cut.Find($"[data-testid='budget-row-{shoppingId}']");
        Assert.Contains("is-exceeded", shoppingRow.ClassList);
        var shoppingIcon = cut.Find($"[data-testid='budget-icon-{shoppingId}']");
        Assert.Contains("is-exceeded", shoppingIcon.ClassList);
        Assert.Equal("shopping", shoppingIcon.GetAttribute("data-icon-key"));
        Assert.NotNull(shoppingIcon.QuerySelector("svg"));
        Assert.Equal("Compras", cut.Find($"[data-testid='budget-name-{shoppingId}']").TextContent.Trim());
        var shoppingSpent = cut.Find($"[data-testid='budget-spent-{shoppingId}']");
        Assert.Contains("is-exceeded", shoppingSpent.ClassList);
        Assert.Contains("264,75", shoppingSpent.TextContent);
        Assert.Contains("gastos", shoppingSpent.TextContent);
        Assert.Contains("Excedido em", shoppingSpent.TextContent);
        Assert.Contains("14,75", shoppingSpent.TextContent);
        var shoppingFill = cut.Find($"[data-testid='budget-fill-{shoppingId}']");
        Assert.Contains("is-exceeded", shoppingFill.ClassList);
        Assert.Contains("width: 100%;", shoppingFill.GetAttribute("style"));
        Assert.Equal("100", shoppingFill.GetAttribute("aria-valuenow"));
        Assert.Contains("250,00", cut.Find($"[data-testid='budget-limit-{shoppingId}']").TextContent);

        // Summary metrics reflect total count, exceeded danger count, and total limit
        Assert.Contains("3", cut.Find("[data-testid='budgets-count']").TextContent);
        var exceededMetric = cut.Find("[data-testid='budgets-exceeded-count']");
        Assert.Contains("1", exceededMetric.TextContent);
        Assert.Contains("is-danger", exceededMetric.ClassList);
        Assert.Contains("700,00", cut.Find("[data-testid='budgets-total-limit']").TextContent);
    }

    [Fact]
    public async Task CreateFlowExcludesArchivedAndAlreadyBudgetedCategories_AndCreateEditDeleteWorksEndToEnd()
    {
        var accountId = await SeedAccountAsync();

        var customResult = await Executor.ExecuteAsync<CreateCategoryHandler, Guid>(
            (handler, ct) => handler.ExecuteAsync(new CreateCategoryCommand("Temporária"), ct),
            showErrorSnackbar: false);
        var archivedCategoryId = customResult.Value;

        await Executor.ExecuteAsync<ArchiveCategoryHandler, bool>(
            (handler, ct) => handler.ExecuteAsync(new ArchiveCategoryCommand(archivedCategoryId), ct),
            showErrorSnackbar: false);

        // Existing budget on Food must also be excluded from the create dropdown
        var existingFoodResult = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (handler, ct) => handler.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.FoodId, 200m), ct),
            showErrorSnackbar: false);
        var existingFoodBudgetId = existingFoodResult.Value;

        Render<MudPopoverProvider>();
        var cut = Render<BudgetsPage>();

        await cut.Find("[data-testid='toggle-create-budget']").ClickAsync();

        var select = cut.FindComponent<MudSelect<Guid?>>();
        var offeredCategoryIds = select.FindComponents<MudSelectItem<Guid?>>()
            .Select(item => item.Instance.Value)
            .ToList();
        Assert.DoesNotContain(archivedCategoryId, offeredCategoryIds);
        Assert.DoesNotContain(SystemCategories.FoodId, offeredCategoryIds);
        Assert.Contains(SystemCategories.TransportId, offeredCategoryIds);

        // Select Transport explicitly and create budget with pt-BR decimal
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(SystemCategories.TransportId));
        cut.Find("input[data-testid='budget-amount-input']").Change("1.250,50");
        await cut.Find("[data-testid='create-budget-submit']").ClickAsync();

        var listedAfterCreate = await Executor.ExecuteAsync<ListCategoryBudgetsHandler, IReadOnlyList<CategoryBudgetDto>>(
            (h, ct) => h.ExecuteAsync(new ListCategoryBudgetsQuery(accountId, YearMonth.From(Clock.Today)), ct),
            showErrorSnackbar: false);
        var createdBudget = Assert.Single(listedAfterCreate.Value!, b => b.CategoryId == SystemCategories.TransportId);
        Assert.Equal(1250.50m, createdBudget.LimitAmount);
        Assert.Contains("1.250,50", cut.Find($"[data-testid='budget-limit-{createdBudget.Id}']").TextContent);

        // Edit limit via simplified Edit panel (no end/stop controls)
        await cut.Find($"[data-testid='edit-budget-{createdBudget.Id}']").ClickAsync();
        Assert.NotEmpty(cut.FindAll("[data-testid='edit-budget-panel']"));
        Assert.Empty(cut.FindAll("[data-testid='save-budget-end']"));
        cut.Find("input[data-testid='edit-budget-amount-input']").Change("1.500,00");
        await cut.Find("[data-testid='save-budget-amount']").ClickAsync();

        var listedAfterUpdate = await Executor.ExecuteAsync<ListCategoryBudgetsHandler, IReadOnlyList<CategoryBudgetDto>>(
            (h, ct) => h.ExecuteAsync(new ListCategoryBudgetsQuery(accountId, YearMonth.From(Clock.Today)), ct),
            showErrorSnackbar: false);
        var updatedBudget = Assert.Single(listedAfterUpdate.Value!, b => b.Id == createdBudget.Id);
        Assert.Equal(1500.00m, updatedBudget.LimitAmount);
        Assert.Contains("1.500,00", cut.Find($"[data-testid='budget-limit-{createdBudget.Id}']").TextContent);

        // Delete created budget
        await cut.Find($"[data-testid='delete-budget-{createdBudget.Id}']").ClickAsync();
        await cut.Find($"[data-testid='confirm-delete-budget-{createdBudget.Id}']").ClickAsync();

        var remaining = await CategoryBudgets.GetByAccountAsync(accountId);
        var onlyRemaining = Assert.Single(remaining);
        Assert.Equal(existingFoodBudgetId, onlyRemaining.Id);
        Assert.Empty(cut.FindAll($"[data-testid='budget-row-{createdBudget.Id}']"));
    }

    [Fact]
    public async Task MonthNavigation_UpdatesMonthlySpentAmountsDynamically()
    {
        Clock.Today = new DateOnly(2026, 11, 20);
        var accountId = await SeedAccountAsync(initialBalanceDate: new DateOnly(2026, 10, 1));

        var foodBudget = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.FoodId, 250m), ct),
            showErrorSnackbar: false);
        var budgetId = foodBudget.Value;

        await Executor.ExecuteAsync<RegisterDirectExpenseHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new RegisterDirectExpenseCommand(
                accountId, new DateOnly(2026, 11, 8), 180m, "Mercado", SystemCategories.FoodId), ct),
            showErrorSnackbar: false);

        Render<MudPopoverProvider>();
        var cut = Render<BudgetsPage>();

        // Nov 2026 shows R$ 180,00 spent (72%)
        Assert.Contains("Novembro de 2026", cut.Find("[data-testid='month-label']").TextContent);
        Assert.Contains("180,00", cut.Find($"[data-testid='budget-spent-{budgetId}']").TextContent);
        Assert.Contains("width: 72%;", cut.Find($"[data-testid='budget-fill-{budgetId}']").GetAttribute("style"));

        // Switch to Dec 2026 (no spend) -> drops to R$ 0,00 spent (0%) while limit remains R$ 250,00
        await cut.Find("[data-testid='month-next']").ClickAsync();
        Assert.Contains("Dezembro de 2026", cut.Find("[data-testid='month-label']").TextContent);
        Assert.Contains("0,00", cut.Find($"[data-testid='budget-spent-{budgetId}']").TextContent);
        Assert.Contains("width: 0%;", cut.Find($"[data-testid='budget-fill-{budgetId}']").GetAttribute("style"));
        Assert.Contains("250,00", cut.Find($"[data-testid='budget-limit-{budgetId}']").TextContent);

        // Return to Nov 2026 -> restores R$ 180,00 spent (72%)
        await cut.Find("[data-testid='month-prev']").ClickAsync();
        Assert.Contains("180,00", cut.Find($"[data-testid='budget-spent-{budgetId}']").TextContent);
        Assert.Contains("width: 72%;", cut.Find($"[data-testid='budget-fill-{budgetId}']").GetAttribute("style"));
    }

    [Fact]
    public async Task FailedMutation_PreservesOpenFormAndDoesNotFlickerListToSkeleton()
    {
        Clock.Today = new DateOnly(2026, 11, 20);
        var accountId = await SeedAccountAsync(initialBalanceDate: new DateOnly(2026, 10, 1));

        var foodBudget = await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(accountId, SystemCategories.FoodId, 250m), ct),
            showErrorSnackbar: false);
        var foodBudgetId = foodBudget.Value;

        Render<MudPopoverProvider>();
        var cut = Render<BudgetsPage>();

        // Open create form and pick Transport
        await cut.Find("[data-testid='toggle-create-budget']").ClickAsync();
        var select = cut.FindComponent<MudSelect<Guid?>>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(SystemCategories.TransportId));
        cut.Find("input[data-testid='budget-amount-input']").Change("400,00");

        // Simulate concurrent creation of a Transport budget so the submit fails with a business rule error
        await CategoryBudgets.AddAsync(CategoryBudget.Create(
            Guid.CreateVersion7(), accountId, SystemCategories.TransportId, Money.FromDecimal(300m)));

        await cut.Find("[data-testid='create-budget-submit']").ClickAsync();

        // Translated pt-BR warning snackbar is shown; open form stays intact; list stays rendered with no skeleton
        Assert.Contains(Snackbar.ShownSnackbars, s =>
            s.Severity == Severity.Warning
            && s.Message == "Já existe um orçamento cadastrado para esta categoria.");
        Assert.NotEmpty(cut.FindAll("[data-testid='create-budget-panel']"));
        Assert.NotEmpty(cut.FindAll($"[data-testid='budget-row-{foodBudgetId}']"));
        Assert.Empty(cut.FindAll(".hearth-skeleton-panel"));
    }

    [Fact]
    public async Task OnAccountChanged_ClosesOpenCreateAndEditPanelsAndLoadsNewAccountBudgets()
    {
        Clock.Today = new DateOnly(2026, 11, 20);
        var account1Id = await SeedAccountAsync("Conta Principal", initialBalanceDate: new DateOnly(2026, 10, 1), initializeContext: false);
        var account2Id = await SeedAccountAsync("Conta Secundária", initialBalanceDate: new DateOnly(2026, 10, 1), initializeContext: false);
        await AccountContext.ReloadAsync(account1Id);

        var account1BudgetId = (await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(account1Id, SystemCategories.FoodId, 300m), ct),
            showErrorSnackbar: false)).Value;
        var account2BudgetId = (await Executor.ExecuteAsync<CreateCategoryBudgetHandler, Guid>(
            (h, ct) => h.ExecuteAsync(new CreateCategoryBudgetCommand(account2Id, SystemCategories.TransportId, 450m), ct),
            showErrorSnackbar: false)).Value;

        Render<MudPopoverProvider>();
        var cut = Render<BudgetsPage>();

        Assert.NotEmpty(cut.FindAll($"[data-testid='budget-row-{account1BudgetId}']"));

        // Open create panel, then switch to Account 2 -> create panel must close cleanly
        await cut.Find("[data-testid='toggle-create-budget']").ClickAsync();
        Assert.NotEmpty(cut.FindAll("[data-testid='create-budget-panel']"));

        await cut.InvokeAsync(() => AccountContext.SelectAccount(account2Id));

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='create-budget-panel']"));
            Assert.Empty(cut.FindAll($"[data-testid='budget-row-{account1BudgetId}']"));
            Assert.NotEmpty(cut.FindAll($"[data-testid='budget-row-{account2BudgetId}']"));
            Assert.Contains("450,00", cut.Find($"[data-testid='budget-limit-{account2BudgetId}']").TextContent);
        });

        // Open edit panel on Account 2, then switch back to Account 1 -> edit panel must close cleanly
        await cut.Find($"[data-testid='edit-budget-{account2BudgetId}']").ClickAsync();
        Assert.NotEmpty(cut.FindAll("[data-testid='edit-budget-panel']"));

        await cut.InvokeAsync(() => AccountContext.SelectAccount(account1Id));

        cut.WaitForAssertion(() =>
        {
            Assert.Empty(cut.FindAll("[data-testid='edit-budget-panel']"));
            Assert.Empty(cut.FindAll($"[data-testid='budget-row-{account2BudgetId}']"));
            Assert.NotEmpty(cut.FindAll($"[data-testid='budget-row-{account1BudgetId}']"));
            Assert.Contains("300,00", cut.Find($"[data-testid='budget-limit-{account1BudgetId}']").TextContent);
        });
    }
}
