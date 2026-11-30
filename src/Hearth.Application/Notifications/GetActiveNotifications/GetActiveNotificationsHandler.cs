using System.Globalization;
using Hearth.Application.Abstractions;
using Hearth.Application.Authorization;
using Hearth.Domain.Services;
using Hearth.Domain.ValueObjects;

namespace Hearth.Application.Notifications.GetActiveNotifications;

public sealed class GetActiveNotificationsHandler
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private readonly AccountAccessGuard _accountAccess;
    private readonly IFixedIncomeRepository _fixedIncomes;
    private readonly IFixedExpenseRepository _fixedExpenses;
    private readonly IDirectExpenseRepository _directExpenses;
    private readonly ICreditCardRepository _creditCards;
    private readonly ICreditCardPurchaseRepository _purchases;
    private readonly ICategoryBudgetRepository _budgets;
    private readonly ICategoryRepository _categories;
    private readonly IClock _clock;

    public GetActiveNotificationsHandler(
        AccountAccessGuard accountAccess,
        IFixedIncomeRepository fixedIncomes,
        IFixedExpenseRepository fixedExpenses,
        IDirectExpenseRepository directExpenses,
        ICreditCardRepository creditCards,
        ICreditCardPurchaseRepository purchases,
        ICategoryBudgetRepository budgets,
        ICategoryRepository categories,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(accountAccess);
        ArgumentNullException.ThrowIfNull(fixedIncomes);
        ArgumentNullException.ThrowIfNull(fixedExpenses);
        ArgumentNullException.ThrowIfNull(directExpenses);
        ArgumentNullException.ThrowIfNull(creditCards);
        ArgumentNullException.ThrowIfNull(purchases);
        ArgumentNullException.ThrowIfNull(budgets);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(clock);

        _accountAccess = accountAccess;
        _fixedIncomes = fixedIncomes;
        _fixedExpenses = fixedExpenses;
        _directExpenses = directExpenses;
        _creditCards = creditCards;
        _purchases = purchases;
        _budgets = budgets;
        _categories = categories;
        _clock = clock;
    }

    public async Task<IReadOnlyList<ActiveNotificationDto>> ExecuteAsync(
        GetActiveNotificationsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var account = await _accountAccess.GetAuthorizedAccountAsync(query.AccountId, cancellationToken);
        var today = _clock.Today;

        var fixedIncomes = await _fixedIncomes.GetByAccountAsync(account.Id, cancellationToken);
        var fixedExpenses = await _fixedExpenses.GetByAccountAsync(account.Id, cancellationToken);
        var directExpenses = await _directExpenses.GetByAccountAsync(account.Id, cancellationToken);
        var activeCard = await _creditCards.GetActiveByAccountAsync(account.Id, cancellationToken);
        var purchases = await _purchases.GetByAccountAsync(account.Id, cancellationToken);
        var budgets = await _budgets.GetByAccountAsync(account.Id, cancellationToken);
        var categories = await _categories.GetVisibleForUserAsync(account.OwnerUserId, cancellationToken);

        var domainNotifications = ActiveNotificationsCalculator.Calculate(
            account,
            today,
            fixedIncomes,
            fixedExpenses,
            directExpenses,
            purchases,
            budgets,
            activeCard,
            categories);

        return domainNotifications
            .Select(MapToDto)
            .ToList();
    }

    private static ActiveNotificationDto MapToDto(DomainNotification notification) =>
        notification.Kind switch
        {
            NotificationKind.PendingFixedIncome => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                $"Confirmar receita: {notification.Subject}",
                notification.DaysDelta switch
                {
                    0 => $"Prevista para hoje ({FormatMoney(notification.Amount)}). Confirme o recebimento.",
                    1 => $"Atrasada há 1 dia ({FormatMoney(notification.Amount)}). Confirme o recebimento.",
                    _ => $"Atrasada há {notification.DaysDelta} dias ({FormatMoney(notification.Amount)}). Confirme o recebimento.",
                },
                "/receitas-fixas",
                notification.ReferenceDate),

            NotificationKind.PendingFixedExpense => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                notification.Severity == NotificationSeverity.Danger
                    ? $"Despesa fixa em atraso: {notification.Subject}"
                    : $"Despesa fixa pendente: {notification.Subject}",
                notification.Severity == NotificationSeverity.Danger
                    ? $"Pendente desde {notification.ReferenceDate:dd/MM/yyyy} ({FormatMoney(notification.Amount)})."
                    : notification.DaysDelta switch
                    {
                        0 => $"Vence hoje ({FormatMoney(notification.Amount)}). Registre o pagamento.",
                        1 => $"Vence amanhã ({FormatMoney(notification.Amount)}).",
                        _ => $"Vence em {notification.DaysDelta} dias ({FormatMoney(notification.Amount)}).",
                    },
                "/despesas-fixas",
                notification.ReferenceDate),

            NotificationKind.CreditCardInvoiceDueSoon => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                notification.DaysDelta == 0
                    ? $"Fatura vence hoje — {notification.Subject}"
                    : $"Fatura próxima do vencimento — {notification.Subject}",
                notification.DaysDelta switch
                {
                    0 => $"Valor de {FormatMoney(notification.Amount)} com vencimento hoje ({notification.ReferenceDate:dd/MM/yyyy}).",
                    1 => $"Valor de {FormatMoney(notification.Amount)} vence amanhã ({notification.ReferenceDate:dd/MM/yyyy}).",
                    _ => $"Valor de {FormatMoney(notification.Amount)} vence em {notification.DaysDelta} dias ({notification.ReferenceDate:dd/MM/yyyy}).",
                },
                "/cartao",
                notification.ReferenceDate),

            NotificationKind.CreditCardCycleClosingSoon => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                notification.DaysDelta == 0
                    ? $"Fatura fecha hoje — {notification.Subject}"
                    : $"Fechamento próximo — {notification.Subject}",
                notification.DaysDelta switch
                {
                    0 => $"O ciclo fecha hoje ({notification.ReferenceDate:dd/MM/yyyy}). Acumulado: {FormatMoney(notification.Amount)}.",
                    1 => $"O ciclo fecha amanhã ({notification.ReferenceDate:dd/MM/yyyy}). Acumulado: {FormatMoney(notification.Amount)}.",
                    _ => $"O ciclo fecha em {notification.DaysDelta} dias ({notification.ReferenceDate:dd/MM/yyyy}). Acumulado: {FormatMoney(notification.Amount)}.",
                },
                "/cartao",
                notification.ReferenceDate),

            NotificationKind.CategoryBudgetExceeded => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                $"Orçamento estourado: {notification.Subject}",
                $"{FormatMoney(notification.Amount)} gastos de {FormatMoney(notification.SecondaryAmount)} ({FormatPercent(notification.Percentage)}).",
                "/orcamentos",
                notification.ReferenceDate),

            NotificationKind.CategoryBudgetNearLimit => new ActiveNotificationDto(
                notification.Kind,
                notification.Severity,
                $"Orçamento em atenção: {notification.Subject}",
                $"{FormatMoney(notification.Amount)} gastos de {FormatMoney(notification.SecondaryAmount)} ({FormatPercent(notification.Percentage)}).",
                "/orcamentos",
                notification.ReferenceDate),

            _ => throw new InvalidOperationException($"Unsupported notification kind: {notification.Kind}."),
        };

    private static string FormatMoney(Money? value) =>
        (value?.Amount ?? 0m).ToString("C2", PtBr);

    private static string FormatPercent(decimal? value) =>
        $"{(value ?? 0m).ToString("N1", PtBr)}%";
}
