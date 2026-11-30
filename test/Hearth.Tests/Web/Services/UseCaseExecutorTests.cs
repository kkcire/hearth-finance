using Hearth.Application.Accounts;
using Hearth.Application.Accounts.CreateAccount;
using Hearth.Application.Accounts.GetAccount;
using Hearth.Application.Accounts.ListAccounts;
using Hearth.Domain.Exceptions;
using Hearth.Web.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Hearth.Tests.Web.Services;

public sealed class UseCaseExecutorTests : WebTestBase
{
    [Fact]
    public async Task ExecuteAsync_CreatesFreshScopePerCallAndPersistsAcrossSingletonFakes()
    {
        Services.AddScoped<ScopeProbeHandler>();

        var firstScopeId = await Executor.ExecuteAsync<ScopeProbeHandler, Guid>(
            (handler, _) => Task.FromResult(handler.InstanceId),
            showErrorSnackbar: false);

        var secondScopeId = await Executor.ExecuteAsync<ScopeProbeHandler, Guid>(
            (handler, _) => Task.FromResult(handler.InstanceId),
            showErrorSnackbar: false);

        Assert.True(firstScopeId.IsSuccess);
        Assert.True(secondScopeId.IsSuccess);
        Assert.NotEqual(firstScopeId.Value, secondScopeId.Value);

        var createdId = await Executor.ExecuteAsync<CreateAccountHandler, Guid>(
            (handler, ct) => handler.ExecuteAsync(
                new CreateAccountCommand("Pessoal", 500m), ct),
            successMessage: "Conta criada.");

        var listed = await Executor.ExecuteAsync<ListAccountsHandler, IReadOnlyList<AccountDto>>(
            (handler, ct) => handler.ExecuteAsync(ct));

        Assert.True(createdId.IsSuccess);
        Assert.True(listed.IsSuccess);
        Assert.Single(listed.Value!, account => account.Id == createdId.Value);
        Assert.Contains(Snackbar.ShownSnackbars, item =>
            item.Severity == Severity.Success && item.Message == "Conta criada.");
    }

    [Fact]
    public async Task ExecuteAsync_WhenNotFoundExceptionThrown_ReturnsBusinessFailureAndShowsWarning()
    {
        var result = await Executor.ExecuteAsync<GetAccountHandler, AccountDto>(
            (handler, ct) => handler.ExecuteAsync(new GetAccountQuery(Guid.CreateVersion7()), ct));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item => item.Severity == Severity.Warning);
    }

    [Fact]
    public async Task ExecuteAsync_WhenArgumentExceptionThrown_ReturnsBusinessFailure()
    {
        var result = await Executor.ExecuteAsync<CreateAccountHandler, Guid>(
            (handler, ct) => handler.ExecuteAsync(
                new CreateAccountCommand("Conta", 10.123m), ct));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item => item.Severity == Severity.Warning);
    }

    [Fact]
    public async Task ExecuteAsync_WhenDomainExceptionThrown_ReturnsBusinessFailure()
    {
        Services.AddScoped<ThrowingHandler>();

        var result = await Executor.ExecuteAsync<ThrowingHandler>(
            (handler, _) => handler.ThrowDomainAsync());

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.Equal("Business rule violated.", result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item =>
            item.Severity == Severity.Warning && item.Message == "Business rule violated.");
    }

    [Theory]
    [InlineData("A fixed income receipt cannot be confirmed on a future date.", "data futura")]
    [InlineData("Months that are already frozen cannot be changed.", "já estão fechados")]
    [InlineData("The effective month cannot be before the fixed income's start month.", "mês de início")]
    [InlineData("The fixed income has already ended before the effective month.", "já foi encerrada")]
    [InlineData("A month after the new end month already has a confirmed receipt. Revert the receipt first.", "recebimento confirmado")]
    [InlineData("The end month cannot be before the start month.", "mês de término")]
    [InlineData("The fixed income is not active in this month.", "não está ativa")]
    [InlineData("A receipt for this month is already confirmed. Revert it first.", "já foi confirmado")]
    public async Task ExecuteAsync_TranslatesFixedIncomeDomainMessagesToPtBr(
        string englishMessage,
        string expectedPtBrFragment)
    {
        Services.AddScoped<ThrowingHandler>();

        var result = await Executor.ExecuteAsync<ThrowingHandler>(
            (handler, _) => handler.ThrowCustomDomainAsync(englishMessage));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.NotEqual(englishMessage, result.ErrorMessage);
        Assert.Contains(expectedPtBrFragment, result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("A budget already exists for this category.", "Já existe um orçamento cadastrado para esta categoria.")]
    [InlineData("The budget limit must be greater than zero.", "O teto do orçamento deve ser maior que zero.")]
    public async Task ExecuteAsync_TranslatesCategoryBudgetDomainMessagesToPtBr(
        string englishMessage,
        string expectedPtBrMessage)
    {
        Services.AddScoped<ThrowingHandler>();

        var result = await Executor.ExecuteAsync<ThrowingHandler>(
            (handler, _) => handler.ThrowCustomDomainAsync(englishMessage));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.Equal(expectedPtBrMessage, result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item =>
            item.Severity == Severity.Warning && item.Message == expectedPtBrMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WhenUnexpectedExceptionThrown_ReturnsGenericFailureWithoutCrashing()
    {
        Services.AddScoped<ThrowingHandler>();

        var result = await Executor.ExecuteAsync<ThrowingHandler>(
            (handler, _) => handler.ThrowUnexpectedAsync());

        Assert.False(result.IsSuccess);
        Assert.False(result.IsBusinessError);
        Assert.Equal(UseCaseExecutor.UnexpectedErrorMessage, result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item =>
            item.Severity == Severity.Error && item.Message == UseCaseExecutor.UnexpectedErrorMessage);
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesAuthenticatedUserIntoFreshChildScope()
    {
        Services.AddScoped<CurrentUserProbeHandler>();

        var result = await Executor.ExecuteAsync<CurrentUserProbeHandler, Guid?>(
            (handler, _) => Task.FromResult(handler.CurrentUserId),
            showErrorSnackbar: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(CurrentUser.UserId, result.Value);
    }

    [Fact]
    public async Task ExecuteAsync_WhenUnauthenticated_ReturnsSessionExpiredFailure()
    {
        CurrentUser.IsAuthenticated = false;
        CurrentUser.UserId = null;

        var result = await Executor.ExecuteAsync<ListAccountsHandler, IReadOnlyList<AccountDto>>(
            (handler, ct) => handler.ExecuteAsync(ct));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsBusinessError);
        Assert.Equal(UseCaseExecutor.SessionExpiredMessage, result.ErrorMessage);
        Assert.Contains(Snackbar.ShownSnackbars, item =>
            item.Severity == Severity.Warning && item.Message == UseCaseExecutor.SessionExpiredMessage);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_RethrowsOperationCanceledException()
    {
        Services.AddScoped<ThrowingHandler>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Executor.ExecuteAsync<ThrowingHandler>(
                (handler, ct) => handler.ThrowIfCancelledAsync(ct),
                cancellationToken: cts.Token));
    }

    private sealed class ScopeProbeHandler
    {
        public Guid InstanceId { get; } = Guid.NewGuid();
    }

    private sealed class CurrentUserProbeHandler(Hearth.Application.Abstractions.ICurrentUser currentUser)
    {
        public Guid? CurrentUserId => currentUser.UserId;
    }

    private sealed class ThrowingHandler
    {
        public Task ThrowDomainAsync() =>
            throw new DomainException("Business rule violated.");

        public Task ThrowCustomDomainAsync(string message) =>
            throw new DomainException(message);

        public Task ThrowUnexpectedAsync() =>
            throw new InvalidOperationException("Database socket closed.");

        public Task ThrowIfCancelledAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
