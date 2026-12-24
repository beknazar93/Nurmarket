using System.Globalization;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-21 (приёмка 1.18.15, В-1 / В-2): товар «поштучно из упаковки» — остаток и закупка в УПАКОВКАХ, продажи в ШТУКАХ.
/// Прибыль (6 упаковок по 4 шт, закупка 400 за упаковку, продано 1 шт по 120 → 20), «хватит на N дней», подпись единицы у поля количества, ревизия в упаковках.</summary>
[Collection("UserPreferences")]
public sealed class PackSaleMathTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public PackSaleMathTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _lang;

    private static ProductPackageOption Option(double perPack = 4) =>
        new() { Id = "pk1", Name = "штука", QuantityInPackage = perPack, Unit = "шт", PieceUnitPrice = 120 };

    [Fact]
    public void Profit_of_a_piece_sold_from_a_pack_uses_the_cost_of_one_piece()
    {
        // 6 упаковок по 4 шт, закупка упаковки 400 → штука 100; продали 1 шт по 120 → прибыль 20 (раньше: 120 − 1 × 400 = −280)
        PackSaleMath.Profit(120m, 1, 400, 4).Should().Be(20m);
        PackSaleMath.Profit(240m, 2, 400, 4).Should().Be(40m);
    }

    [Fact]
    public void Profit_multiplies_before_dividing_so_a_whole_pack_of_pieces_costs_exactly_the_pack()
    {
        // упаковка по 3 шт за 400: штука 133,333…; три штуки = ровно 400 (умножение раньше деления)
        PackSaleMath.Profit(360m, 3, 400, 3).Should().Be(-40m);
    }

    [Fact]
    public void Profit_without_a_purchase_price_is_unknown_and_an_ordinary_product_is_unchanged()
    {
        PackSaleMath.Profit(120m, 1, 0, 4).Should().BeNull();
        PackSaleMath.Profit(500m, 2, 100, 1).Should().Be(300m, "обычный товар: выручка − штуки × закупка");
        PackSaleMath.PerPack(null).Should().Be(1);
        PackSaleMath.PerPack(Option(1)).Should().Be(1, "упаковка из одной штуки — разбивать нечего");
        PackSaleMath.PerPack(Option()).Should().Be(4);
    }

    /// <summary>2026-12-21 (ревью денег В-4): упаковка по 4 шт за 480, штука 120 — единица строки истории по её цене, только когда однозначно.</summary>
    [Fact]
    public void The_unit_of_a_history_line_is_taken_from_its_price_only_when_it_is_clear()
    {
        PackSaleMath.PiecesOfLine(1, 120, 480, 120, 4).Should().Be(1, "цена штуки — штуки");
        PackSaleMath.PiecesOfLine(3, 108, 480, 120, 4).Should().Be(3, "штука со скидкой 10 % — всё ещё штука");
        PackSaleMath.PiecesOfLine(1, 480, 480, 120, 4).Should().Be(4, "целая упаковка — 4 штуки");
        PackSaleMath.PiecesOfLine(2, 432, 480, 120, 4).Should().Be(8, "упаковка со скидкой 10 %");
        PackSaleMath.PiecesOfLine(1, 300, 480, 120, 4).Should().BeNull("между ценой штуки и упаковки — не гадаем");
        PackSaleMath.PiecesOfLine(1, 0, 480, 120, 4).Should().BeNull("бесплатная строка — по цене не определить");
        PackSaleMath.PiecesOfLine(1, 200, 220, 200, 2).Should().BeNull("цены штуки и упаковки почти равны");
        PackSaleMath.PiecesOfLine(5, 77, 0, 0, 1).Should().Be(5, "обычный товар — количество как есть");
        PackSaleMath.PiecesOfLine(1, 480, 480, 0, 4).Should().Be(4, "цены штуки нет — цена упаковки / штук");
    }

    [Fact]
    public void A_whole_pack_and_a_piece_together_give_the_right_profit()
    {
        // 1 упаковка за 480 и 1 штука за 120, закупка упаковки 400: штук 5, выручка 600, себестоимость 500 → 100 (раньше 600 − 2 × 100 = 400)
        var pieces = PackSaleMath.PiecesOfLine(1, 480, 480, 120, 4)!.Value + PackSaleMath.PiecesOfLine(1, 120, 480, 120, 4)!.Value;
        PackSaleMath.Profit(600m, pieces, 400, 4).Should().Be(100m);
    }

    [Fact]
    public void Pieces_are_converted_to_packs_for_movement_and_stock_cover()
    {
        PackSaleMath.PiecesToPacks(1, 4).Should().Be(0.25);
        PackSaleMath.PiecesToPacks(6, 1).Should().Be(6);
        // остаток после продажи: 6 уп. − 1 шт = 5,75 уп. = «5 уп. + 3 шт»
        PackStockText.Format(6 - PackSaleMath.PiecesToPacks(1, 4), 4, Ru).Should().Be("5 уп. + 3 шт");
    }

    [Fact]
    public void The_quantity_hint_names_the_unit_and_converts_to_pieces()
    {
        var hint = PackStockText.QtyInPacksHint(4, 3, Ru);
        hint.Should().Contain("в упаковках").And.Contain("1 уп. = 4 шт").And.Contain("1 шт = 0,25 уп.");
        hint.Should().Contain("3 уп. = 12 шт", "введено 3 — видно, что это 12 штук, а не 3");
        PackStockText.QtyInPacksHint(4, 0, Ru).Should().NotContain("Сейчас");
    }

    [Fact]
    public void The_quantity_hint_is_written_in_all_five_languages()
    {
        var saved = PackStockText.Localizer;
        try
        {
            var seen = new HashSet<string>();
            for (var i = 0; i < 5; i++)
            {
                var idx = i;
                PackStockText.Localizer = (ru, ky, en, tr, uz) => new[] { ru, ky, en, tr, uz }[idx];
                seen.Add(PackStockText.QtyInPacksHint(4, 3, Ru));
            }
            seen.Should().HaveCount(5);
        }
        finally
        {
            PackStockText.Localizer = saved;
        }
    }

    [Fact]
    public void A_revision_row_of_a_pack_product_counts_in_packs_and_is_labelled_so()
    {
        var tile = new CatalogProductTileVm("rv-pk", "Свечи DENSO", "3800.00 сом", false)
        {
            Barcode = "4700000099001", Unit = "шт", Quantity = 5.75, PurchasePrice = 400, PieceOption = Option(),
        };
        var plain = new CatalogProductTileVm("rv-pl", "Гайка М8", "10.00 сом", false) { Barcode = "4700000099002", Unit = "шт", Quantity = 5 };

        var s = RevisionSession.Start(new[] { tile, plain }, new RevisionOptions { PersistDraft = false });
        var pack = s.Rows.Single(r => r.ProductId == "rv-pk");
        var other = s.Rows.Single(r => r.ProductId == "rv-pl");

        pack.PackSize.Should().Be(4);
        pack.Unit.Should().Be(PackStockText.PacksWord, "учёт и факт в упаковках — единица «уп.», а не «шт»");
        pack.Expected.Should().Be(5.75, "число для сервера не меняется");
        other.PackSize.Should().Be(0);
        other.Unit.Should().Be("шт");
    }
}
