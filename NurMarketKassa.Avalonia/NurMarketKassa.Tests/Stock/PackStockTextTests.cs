using System.Globalization;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-21 (баг «5.75 шт»: пришло 6 комплектов по 4 шт, продали 1 шт): остаток «поштучно из упаковки» лежит в упаковках, на экране — «5 уп. + 3 шт».
/// Проверяем общий формат (<see cref="PackStockText"/>), плитку каталога, карточку (StockWithUnitText) и то, что сам остаток и сумма не меняются (только подпись).</summary>
[Collection("UserPreferences")]
public sealed class PackStockTextTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private const string Minus = "−";

    public PackStockTextTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _lang;

    [Theory]
    [InlineData(5.75, 4, "5 уп. + 3 шт")]   // жалоба: 6 комплектов, продали 1 шт
    [InlineData(6, 4, "6 уп.")]
    [InlineData(0.25, 4, "1 шт")]
    [InlineData(0.75, 4, "3 шт")]
    [InlineData(0, 4, "0 шт")]
    [InlineData(-0.0001, 4, "0 шт")]         // почти ноль — это ноль
    [InlineData(5.7, 4, "5 уп. + 3 шт")]     // 2026-12-21: 22,8 шт — дробных штук у товара из упаковки нет, округляем до 23 (раньше откат к «5,7 уп.»)
    // 2026-12-21 (ответ сервера: остаток с 3 знаками, каждая строка списания округляется до 3: штука пачки 12 = 0,083, пачки 24 = 0,042)
    [InlineData(4.751, 12, "4 уп. + 9 шт")]  // 5 − 3×0,083 = 4,751 → 57,012 шт → 57
    [InlineData(0.996, 12, "1 уп.")]         // 12 продаж по штуке: спишется 0,996 → 11,952 → 12 шт
    [InlineData(1.008, 24, "1 уп.")]         // 24 продажи по штуке: 1,008 → 24,192 → 24 шт
    [InlineData(-0.996, 12, Minus + "1 уп.")]
    [InlineData(0.002, 4, "0 шт")]           // меньше полуштуки — ноль, без «−0 шт»
    [InlineData(-0.002, 4, "0 шт")]
    [InlineData(5.333, 3, "5 уп. + 1 шт")]   // 15,999 шт — шум округления остатка до 3 знаков
    [InlineData(1.5, 10, "1 уп. + 5 шт")]
    [InlineData(12.083, 12, "12 уп. + 1 шт")]
    [InlineData(-5.75, 4, Minus + "5 уп. + 3 шт")]
    [InlineData(-1, 4, Minus + "1 уп.")]
    [InlineData(5.75, 1, "5,75 уп.")]        // упаковка из одной штуки — разбивать нечего
    [InlineData(5.75, 0, "5,75 уп.")]
    [InlineData(5.75, 2.5, "5,75 уп.")]      // дробная упаковка — не разбиваем
    public void Format_Ru(double packs, double perPack, string expected)
    {
        PackStockText.Format(packs, perPack, Ru).Should().Be(expected);
    }

    [Fact]
    public void Format_UsesCultureDecimalSeparator()
    {
        PackStockText.Format(5.7, 2.5, CultureInfo.InvariantCulture).Should().Be("5.7 уп."); // 2026-12-21: дробная упаковка — не разбиваем, остаётся запасной показ в упаковках
        PackStockText.Format(5.7, 2.5, Ru).Should().Be("5,7 уп.");
    }

    [Theory]
    [InlineData(AppLanguage.Russian, "5 уп. + 3 шт")]
    [InlineData(AppLanguage.Kyrgyz, "5 таңгак + 3 даана")]
    [InlineData(AppLanguage.English, "5 packs + 3 pcs")]
    [InlineData(AppLanguage.Turkish, "5 paket + 3 adet")]
    [InlineData(AppLanguage.Uzbek, "5 qadoq + 3 dona")]
    public void Format_AllLanguages(AppLanguage lang, string expected)
    {
        UserPreferences.Instance.Language = lang;
        PackStockText.Format(5.75, 4, Ru).Should().Be(expected);
    }

    [Fact]
    public void Format_LongestText_FitsCatalogTile()
    {
        // Плитка ~165 px (минус отступы ~140 px), колонка склада 120 px: «12 таңгак + 11 даана» не должно переполнять — длина в знаках ограничена (по 13 px шрифту ~7 px на знак).
        UserPreferences.Instance.Language = AppLanguage.Kyrgyz;
        PackStockText.Format(12 + 11 / 12d, 12, Ru).Length.Should().BeLessThanOrEqualTo(22);
    }

    private static CatalogProductTileVm PackProduct(double stockPacks) =>
        new("p1", "Свечи зажигания DENSO SK20HR11 3421", "3800.00 сом", false)
        {
            Unit = "шт",
            PieceOption = new ProductPackageOption { Id = "pk1", Name = "штука", QuantityInPackage = 4, Unit = "шт", PieceUnitPrice = 950 },
            Quantity = stockPacks,
        };

    [Fact]
    public void Tile_PackProduct_ShowsPacksAndPieces_KeepsQuantityInPacks()
    {
        var tile = PackProduct(0);
        StockSyncService.ApplyQuantityToTile(tile, 5.75, false);

        tile.Quantity.Should().Be(5.75, "остаток в упаковках не меняется — по нему считается списание qty / quantity_in_package");
        tile.StockInfo.Should().Be("5 уп. + 3 шт");
        tile.StockWithUnitText.Should().Be("5 уп. + 3 шт");
    }

    [Fact]
    public void Tile_PackProduct_Negative_UsesMinusLabel()
    {
        var tile = PackProduct(0);
        StockSyncService.ApplyQuantityToTile(tile, -0.25, false);

        tile.StockInfo.Should().Be("Минус " + Minus + "1 шт");
        tile.StockWithUnitText.Should().Be(Minus + "1 шт");
    }

    [Fact]
    public void Tile_OrdinaryProduct_Unchanged()
    {
        var tile = new CatalogProductTileVm("p2", "Хлеб", "50.00 сом", false) { Unit = "шт" };
        StockSyncService.ApplyQuantityToTile(tile, 5.75, false);

        tile.StockInfo.Should().Be("5,75 шт.", "без упаковки подпись прежняя");
        tile.StockWithUnitText.Should().Be(5.75.ToString("0.###") + " шт");
    }

    [Fact]
    public void Tile_WeighedProduct_IgnoresPackOption()
    {
        var tile = PackProduct(0);
        StockSyncService.ApplyQuantityToTile(tile, 2.5, true);
        tile.StockInfo.Should().Be("2,5 кг");
    }

    [Fact]
    public void RawUnitNormalizer_DoesNotRoundFractionalStock()
    {
        // 2026-12-21: единица не из справочника («комплект») — раньше F0 округлял 5,75 до «6» и завышал остаток.
        var plain = new CatalogProductTileVm("p3", "Набор", "100.00 сом", false) { Unit = "комплект", Quantity = 5.75 };
        ProductUnitNormalizer.TryPrepareCatalogTile(plain).Should().BeTrue();
        plain.StockInfo.Should().Be("5,75 комплект");

        var pack = PackProduct(5.75);
        pack.Unit = "комплект";
        ProductUnitNormalizer.TryPrepareCatalogTile(pack).Should().BeTrue();
        pack.StockInfo.Should().Be("5 уп. + 3 шт");
        pack.Quantity.Should().Be(5.75);
    }
}
