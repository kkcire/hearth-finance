using Hearth.Application.Exceptions;
using Hearth.Domain.Exceptions;
using Hearth.Web.Auth;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;

namespace Hearth.Web.Services;

/// <summary>
/// Executes Application handlers inside short-lived DI scopes so DbContext instances
/// are never held for the entire lifetime of a Blazor Server circuit, while propagating
/// the authenticated circuit user into each child scope's <see cref="ScopedCurrentUser"/>.
/// </summary>
public sealed class UseCaseExecutor
{
    public const string UnexpectedErrorMessage =
        "Ocorreu um erro inesperado ao processar a operação. Tente novamente.";

    public const string SessionExpiredMessage =
        "Sua sessão expirou. Faça login novamente.";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly AuthenticationStateProvider _authenticationStateProvider;
    private readonly ISnackbar _snackbar;
    private readonly ILogger<UseCaseExecutor> _logger;

    /// <summary>
    /// Raised whenever a mutating use case (identified by a non-empty success message) completes
    /// successfully, allowing circuit-wide derived widgets such as the notification bell to refresh.
    /// </summary>
    public event Action? MutationSucceeded;

    public UseCaseExecutor(
        IServiceScopeFactory scopeFactory,
        AuthenticationStateProvider authenticationStateProvider,
        ISnackbar snackbar,
        ILogger<UseCaseExecutor> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(authenticationStateProvider);
        ArgumentNullException.ThrowIfNull(snackbar);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _authenticationStateProvider = authenticationStateProvider;
        _snackbar = snackbar;
        _logger = logger;
    }

    public async Task<ExecutionResult<TResult>> ExecuteAsync<THandler, TResult>(
        Func<THandler, CancellationToken, Task<TResult>> operation,
        string? successMessage = null,
        bool showErrorSnackbar = true,
        CancellationToken cancellationToken = default)
        where THandler : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await PopulateCurrentUserAsync(scope.ServiceProvider);

            var handler = scope.ServiceProvider.GetRequiredService<THandler>();
            var result = await operation(handler, cancellationToken);

            if (!string.IsNullOrWhiteSpace(successMessage))
            {
                _snackbar.Add(successMessage, Severity.Success);
                MutationSucceeded?.Invoke();
            }

            return ExecutionResult<TResult>.Success(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Unauthenticated execution attempt in {Handler}.", typeof(THandler).Name);
            ShowError(SessionExpiredMessage, Severity.Warning, showErrorSnackbar);
            return ExecutionResult<TResult>.BusinessFailure(SessionExpiredMessage);
        }
        catch (DomainException ex)
        {
            _logger.LogWarning(ex, "Domain rule violation in {Handler}.", typeof(THandler).Name);
            var message = TranslateBusinessMessage(ex.Message);
            ShowError(message, Severity.Warning, showErrorSnackbar);
            return ExecutionResult<TResult>.BusinessFailure(message);
        }
        catch (NotFoundException ex)
        {
            _logger.LogWarning(ex, "Resource not found in {Handler}.", typeof(THandler).Name);
            var message = TranslateBusinessMessage(ex.Message);
            ShowError(message, Severity.Warning, showErrorSnackbar);
            return ExecutionResult<TResult>.BusinessFailure(message);
        }
        catch (ArgumentNullException ex)
        {
            _logger.LogError(ex, "Unexpected null argument in {Handler}.", typeof(THandler).Name);
            ShowError(UnexpectedErrorMessage, Severity.Error, showErrorSnackbar);
            return ExecutionResult<TResult>.UnexpectedFailure(UnexpectedErrorMessage);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Validation error in {Handler}.", typeof(THandler).Name);
            var message = TranslateBusinessMessage(ex.Message);
            ShowError(message, Severity.Warning, showErrorSnackbar);
            return ExecutionResult<TResult>.BusinessFailure(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while executing {Handler}.", typeof(THandler).Name);
            ShowError(UnexpectedErrorMessage, Severity.Error, showErrorSnackbar);
            return ExecutionResult<TResult>.UnexpectedFailure(UnexpectedErrorMessage);
        }
    }

    public async Task<ExecutionResult> ExecuteAsync<THandler>(
        Func<THandler, CancellationToken, Task> operation,
        string? successMessage = null,
        bool showErrorSnackbar = true,
        CancellationToken cancellationToken = default)
        where THandler : notnull
    {
        ArgumentNullException.ThrowIfNull(operation);

        var result = await ExecuteAsync<THandler, bool>(
            async (handler, ct) =>
            {
                await operation(handler, ct);
                return true;
            },
            successMessage,
            showErrorSnackbar,
            cancellationToken);

        return result.IsSuccess
            ? ExecutionResult.Success()
            : result.IsBusinessError
                ? ExecutionResult.BusinessFailure(result.ErrorMessage!)
                : ExecutionResult.UnexpectedFailure(result.ErrorMessage!);
    }

    private async Task PopulateCurrentUserAsync(IServiceProvider scopedServices)
    {
        var currentUser = scopedServices.GetService<ScopedCurrentUser>();
        if (currentUser is null)
        {
            return;
        }

        var authState = await _authenticationStateProvider.GetAuthenticationStateAsync();
        if (HearthAuth.TryReadUser(authState.User, out var userId, out var name, out var email))
        {
            currentUser.SetAuthenticated(userId, name, email);
        }
        else
        {
            currentUser.Clear();
        }
    }

    private static readonly (string Prefix, string PtBrMessage)[] BusinessMessageTranslations =
    [
        ("No entry can be registered before the tracking start date",
            "A data informada não pode ser anterior ao início do acompanhamento da conta."),
        ("No entry can be registered before the tracking start period",
            "O período informado não pode ser anterior ao início do acompanhamento da conta."),
        ("The account balance cannot be defined on a future date",
            "Não é possível definir o saldo em uma data futura."),
        ("The balance definition reason cannot exceed",
            "O motivo não pode ultrapassar 200 caracteres."),
        ("Monetary amounts support at most 2 decimal places",
            "Informe um valor monetário com no máximo 2 casas decimais."),
        ("The fixed income is not active in this month.",
            "A receita fixa não está ativa neste mês."),
        ("The effective month cannot be before the fixed income's start month.",
            "O mês de vigência do reajuste não pode ser anterior ao mês de início da receita fixa."),
        ("The fixed income has already ended before the effective month.",
            "A receita fixa já foi encerrada antes do mês de vigência informado."),
        ("Months that are already frozen cannot be changed.",
            "Meses anteriores ao mês atual já estão fechados e não podem ser alterados."),
        ("The end month cannot be before the start month.",
            "O mês de término não pode ser anterior ao mês de início."),
        ("The last month cannot be before the start month.",
            "O mês de término não pode ser anterior ao mês de início."),
        ("A month after the new end month already has a confirmed receipt. Revert the receipt first.",
            "Existe um recebimento confirmado após o novo mês de término. Reverta o recebimento primeiro."),
        ("A fixed income receipt cannot be confirmed on a future date.",
            "Não é possível confirmar o recebimento em uma data futura."),
        ("A receipt for this month is already confirmed. Revert it first.",
            "O recebimento deste mês já foi confirmado. Reverta-o antes de confirmar novamente."),
        ("The fixed income does not belong to this account.",
            "A receita fixa não pertence à conta selecionada."),
        ("The expected day of month must be between ",
            "O dia previsto de recebimento deve estar entre 1 e 31."),
        ("EffectiveFromYear and EffectiveFromMonth must either both be provided or both be null.",
            "Informe o mês e o ano de vigência do reajuste juntos."),
        ("EffectiveFromYear and EffectiveFromMonth cannot be provided without NewAmount.",
            "Informe o novo valor para definir a vigência do reajuste."),
        ("EndYear and EndMonth must either both be provided or both be null.",
            "Informe o mês e o ano de término juntos."),
        ("Both Year and Month must be provided together.",
            "Informe o mês e o ano juntos."),
        ("The income amount must be greater than zero.",
            "O valor da receita deve ser maior que zero."),
        ("A budget already exists for this category.",
            "Já existe um orçamento cadastrado para esta categoria."),
        ("The budget limit must be greater than zero.",
            "O teto do orçamento deve ser maior que zero."),
        ("The text must not exceed ",
            "O texto informado excede o limite de caracteres permitido."),
        ("An archived purchase condition cannot be used",
            "Não é possível usar uma condição arquivada para novos lançamentos ou alterações."),
        ("The month must be between 1 and 12.",
            "O mês informado deve estar entre 1 e 12."),
        ("The year must be between ",
            "O ano informado é inválido."),
    ];

    private static string TranslateBusinessMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return UnexpectedErrorMessage;
        }

        foreach (var (prefix, ptBrMessage) in BusinessMessageTranslations)
        {
            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return ptBrMessage;
            }
        }

        return message;
    }

    private void ShowError(string message, Severity severity, bool showSnackbar)
    {
        if (showSnackbar)
        {
            _snackbar.Add(message, severity);
        }
    }
}
