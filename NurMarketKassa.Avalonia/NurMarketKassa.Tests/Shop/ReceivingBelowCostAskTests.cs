using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-16 (аудит 16.12, дыра 5 «цена ниже закупки — частый отказ»): в приёмке при закупке выше цены продажи — вопрос «за штуку или за упаковку?»
/// и кнопка «За упаковку: ÷k = X за шт.». Чистые правила (ReceivingBelowCostAsk) и поведение строки приёмки: подсказка ничего не блокирует,
/// цена меняется только по явному вызову деления, товар с упаковкой в карточке (закупка по замыслу за упаковку) вопроса не получает.</summary>
[Collection("BackgroundReceivingQueue")]
public sealed class ReceivingBelowCostAskTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-belowask-" + Guid.NewGuid().ToString("N"));

    public ReceivingBelowCostAskTests()
    {
        Directory.CreateDirectory(_dir);
        ReceivingPackSizes.DataDirOverride = _dir;
        ReceivingPackSizes.Reset();
    }

    public void Dispose()
    {
        ReceivingPackSizes.DataDirOverride = null;
        ReceivingPackSizes.Reset();
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ------------------------------------------------------------------ закупка выше продажи?

    [Theory]
    [InlineData(120, 15, true)]
    [InlineData(15.01, 15, true)]
    [InlineData(15, 15, false)]    // равны — не «выше»
    [InlineData(10, 15, false)]
    [InlineData(0, 15, false)]     // закупка не задана
    [InlineData(120, 0, false)]    // нет цены продажи — это другая подсказка («нет цены продажи»)
    [InlineData(0, 0, false)]
    [InlineData(-5, 15, false)]
    [InlineData(double.NaN, 15, false)]
    [InlineData(120, double.NaN, false)]
    [InlineData(double.PositiveInfinity, 15, false)]
    public void Purchase_above_sale_only_when_both_prices_are_set(double purchase, double sale, bool expected)
    {
        ReceivingBelowCostAsk.PurchaseAboveSale(purchase, sale).Should().Be(expected);
    }

    // ------------------------------------------------------------------ деление на упаковку

    [Theory]
    [InlineData(120, 12, 10)]
    [InlineData(100, 3, 33.3333)]       // до 4 знаков, как в приёмке упаковками (PurchaseDecimals)
    [InlineData(100, 6, 16.6667)]
    [InlineData(1, 3, 0.3333)]
    [InlineData(250, 2, 125)]
    public void Pack_price_is_divided_by_pieces_and_rounded_like_receiving_by_packs(double purchase, double perPack, double expected)
    {
        var piece = ReceivingBelowCostAsk.PerPiece(purchase, perPack);
        piece.Should().NotBeNull();
        piece!.Value.Should().BeApproximately(expected, 1e-9);
        piece.Value.Should().Be(ReceivingPacks.PiecePrice(purchase, perPack), "то же округление, что у «Принять упаковками»");
    }

    [Theory]
    [InlineData(120, 1)]                 // k = 1 — делить не на что
    [InlineData(120, 0)]
    [InlineData(120, 0.5)]               // меньше штуки в «упаковке» — не упаковка
    [InlineData(120, -3)]
    [InlineData(120, double.NaN)]
    [InlineData(0, 12)]                  // нет закупки
    [InlineData(-1, 12)]
    [InlineData(0.00001, 12)]            // после округления до 4 знаков — ноль: цену не обнуляем
    public void Division_is_refused_for_unusable_pack_size_or_price(double purchase, double perPack)
    {
        ReceivingBelowCostAsk.PerPiece(purchase, perPack).Should().BeNull();
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1.5, true)]
    [InlineData(1, false)]
    [InlineData(0, false)]
    [InlineData(double.NaN, false)]
    [InlineData(1e9, false)]
    public void Only_pack_larger_than_one_piece_is_usable(double perPack, bool expected)
    {
        ReceivingBelowCostAsk.IsUsablePackSize(perPack).Should().Be(expected);
    }

    [Fact]
    public void Texts_are_present_in_all_languages_and_button_shows_result()
    {
        ReceivingBelowCostAsk.QuestionText.Should().Contain("?");
        var button = ReceivingBelowCostAsk.ButtonText(12, 10);
        button.Should().Contain("12").And.Contain("10");
    }

    // ------------------------------------------------------------------ строка приёмки

    private static ReceivingLineVm Line(double purchase, double sale, string code = "4602000000017") =>
        new() { ProductName = "Сигареты", Barcode = code, Source = ReceivingSource.Unknown, Quantity = 1, PurchasePrice = purchase, SalePrice = sale };

    /// <summary>Строку один раз приняли упаковками по <paramref name="perPack"/> — размер запомнился (как в жизни: в следующий раз кнопка «÷k» знает k).</summary>
    private static void RememberPack(string code, double perPack)
    {
        var first = Line(10, 15, code);
        first.SetPackMode(true, perPack);
        first.PiecesPerPack.Should().Be(perPack);
        ReceivingPackSizes.Remember(first);
    }

    [Fact]
    public void Line_with_purchase_above_sale_asks_but_has_no_button_while_pack_size_is_unknown()
    {
        var line = Line(120, 15);
        line.ShowBelowCostAsk.Should().BeTrue();
        line.BelowCostAskText.Should().NotBeEmpty();
        line.CanDivideBelowCost.Should().BeFalse("размер упаковки неизвестен — делить нечем");
        line.DivideBelowCostByPack().Should().BeFalse();
        line.PurchasePrice.Should().Be(120, "без нажатия кассира цена не меняется");
    }

    [Fact]
    public void Line_with_normal_prices_does_not_ask()
    {
        Line(10, 15).ShowBelowCostAsk.Should().BeFalse();
        Line(15, 15).ShowBelowCostAsk.Should().BeFalse();
        Line(0, 15).ShowBelowCostAsk.Should().BeFalse();
        Line(120, 0).ShowBelowCostAsk.Should().BeFalse("нет цены продажи — другая пометка");
        Line(10, 15).BelowCostAskText.Should().BeEmpty();
    }

    [Fact]
    public void Known_pack_size_gives_button_and_press_divides_the_price()
    {
        RememberPack("4602000000017", 12);
        var line = Line(120, 15);
        line.ShowBelowCostAsk.Should().BeTrue();
        line.BelowCostPackSize.Should().Be(12);
        line.CanDivideBelowCost.Should().BeTrue();
        line.BelowCostDivideText.Should().Contain("12").And.Contain("10");

        line.DivideBelowCostByPack().Should().BeTrue();

        line.PurchasePrice.Should().BeApproximately(10, 1e-9);
        line.ShowBelowCostAsk.Should().BeFalse("после деления закупка не выше продажи");
        line.CanDivideBelowCost.Should().BeFalse();
    }

    [Fact]
    public void Button_is_not_offered_in_pack_mode_where_piece_price_is_already_derived()
    {
        RememberPack("4602000000018", 12);
        var line = Line(0, 15, "4602000000018");
        line.SetPackMode(true, 12);
        line.SetPackPriceText("200"); // 200 за упаковку → 16,6667 за штуку, выше продажи 15
        line.ShowBelowCostAsk.Should().BeTrue("вопрос уместен и здесь");
        line.CanDivideBelowCost.Should().BeFalse("цена за штуку уже посчитана из цены упаковки — второй раз делить нельзя");
    }
}
