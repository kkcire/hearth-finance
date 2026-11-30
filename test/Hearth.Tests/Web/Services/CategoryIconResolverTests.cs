using Hearth.Web.Services;
using MudBlazor;

namespace Hearth.Tests.Web.Services;

public sealed class CategoryIconResolverTests
{
    [Theory]
    [InlineData("Transporte", "transport")]
    [InlineData("transporte", "transport")]
    [InlineData("  TRANSPORTE  ", "transport")]
    [InlineData("Alimentação", "food")]
    [InlineData("alimentacao", "food")]
    [InlineData("  ALIMENTAÇÃO ", "food")]
    [InlineData("Moradia", "housing")]
    [InlineData("Casa", "housing")]
    [InlineData("Habitação", "housing")]
    [InlineData("habitacao", "housing")]
    [InlineData("Aluguel", "housing")]
    [InlineData("Saúde", "health")]
    [InlineData("saude", "health")]
    [InlineData("  SAÚDE  ", "health")]
    [InlineData("Lazer", "leisure")]
    [InlineData("Entretenimento", "leisure")]
    [InlineData("Educação", "education")]
    [InlineData("educacao", "education")]
    [InlineData("Compras", "shopping")]
    [InlineData("  compras ", "shopping")]
    [InlineData("Assinaturas", "subscriptions")]
    [InlineData("Serviços", "subscriptions")]
    [InlineData("servicos", "subscriptions")]
    [InlineData("Pessoal", "personal")]
    [InlineData("pessoal", "personal")]
    public void ResolveKey_MapsKnownPtBrCategoriesCaseAndAccentInsensitively(string categoryName, string expectedKey)
    {
        Assert.Equal(expectedKey, CategoryIconResolver.ResolveKey(categoryName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Pets")]
    [InlineData("Investimentos")]
    [InlineData("Outros")]
    public void ResolveKey_AndResolve_FallbackToTagIconForUnknownOrBlankCategories(string? categoryName)
    {
        Assert.Equal("tag", CategoryIconResolver.ResolveKey(categoryName));
        Assert.Equal(Icons.Material.Filled.Label, CategoryIconResolver.Resolve(categoryName));
    }

    [Fact]
    public void Resolve_ReturnsExpectedMudBlazorFilledSilhouettes()
    {
        Assert.Equal(Icons.Material.Filled.DirectionsCar, CategoryIconResolver.Resolve("Transporte"));
        Assert.Equal(Icons.Material.Filled.Restaurant, CategoryIconResolver.Resolve("Alimentação"));
        Assert.Equal(Icons.Material.Filled.Home, CategoryIconResolver.Resolve("Moradia"));
        Assert.Equal(Icons.Material.Filled.Home, CategoryIconResolver.Resolve("Aluguel"));
        Assert.Equal(Icons.Material.Filled.Favorite, CategoryIconResolver.Resolve("Saúde"));
        Assert.Equal(Icons.Material.Filled.ConfirmationNumber, CategoryIconResolver.Resolve("Lazer"));
        Assert.Equal(Icons.Material.Filled.School, CategoryIconResolver.Resolve("Educação"));
        Assert.Equal(Icons.Material.Filled.ShoppingBag, CategoryIconResolver.Resolve("Compras"));
        Assert.Equal(Icons.Material.Filled.Subscriptions, CategoryIconResolver.Resolve("Assinaturas"));
        Assert.Equal(Icons.Material.Filled.Subscriptions, CategoryIconResolver.Resolve("Serviços"));
        Assert.Equal(Icons.Material.Filled.Person, CategoryIconResolver.Resolve("Pessoal"));
    }
}
