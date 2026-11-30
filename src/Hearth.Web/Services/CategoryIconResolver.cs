using System.Globalization;
using System.Text;
using MudBlazor;

namespace Hearth.Web.Services;

/// <summary>
/// Pure UI helper that maps pt-BR category names (case- and accent-insensitively)
/// to clean MudBlazor filled silhouette icons and canonical keys for accessibility and testing.
/// </summary>
public static class CategoryIconResolver
{
    private readonly record struct IconMapping(string Key, string Icon);

    private static readonly IconMapping Fallback = new("tag", Icons.Material.Filled.Label);

    public static string Resolve(string? categoryName) =>
        ResolveMapping(categoryName).Icon;

    public static string ResolveKey(string? categoryName) =>
        ResolveMapping(categoryName).Key;

    private static IconMapping ResolveMapping(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return Fallback;
        }

        return Normalize(categoryName) switch
        {
            "transporte" => new("transport", Icons.Material.Filled.DirectionsCar),
            "alimentacao" => new("food", Icons.Material.Filled.Restaurant),
            "moradia" or "casa" or "habitacao" or "aluguel" => new("housing", Icons.Material.Filled.Home),
            "saude" => new("health", Icons.Material.Filled.Favorite),
            "lazer" or "entretenimento" => new("leisure", Icons.Material.Filled.ConfirmationNumber),
            "educacao" => new("education", Icons.Material.Filled.School),
            "compras" => new("shopping", Icons.Material.Filled.ShoppingBag),
            "assinaturas" or "servicos" => new("subscriptions", Icons.Material.Filled.Subscriptions),
            "pessoal" => new("personal", Icons.Material.Filled.Person),
            _ => Fallback,
        };
    }

    private static string Normalize(string value)
    {
        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
