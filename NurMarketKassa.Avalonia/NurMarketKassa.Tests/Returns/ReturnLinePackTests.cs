using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Returns;

/// <summary>2026-12-22 (аудит Д-1 / Д-3): возврат штук, проданных из упаковки. Остаток — в пачках; GET pos/sales/{id}/ не говорит, штуки это или пачки.
/// Возврат 3 шт из пачки 12 должен поднять остаток на +0,25 пачки, а не на +3. Источники: поле строки → запись кассы о чеке → цена строки; не понять — штуки.</summary>
[Collection("Wave5Database")]
public sealed class ReturnLinePackTests : IDisposable
{
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();

    public ReturnLinePackTests() => CatalogCacheService.ReplaceProducts(Array.Empty<CatalogProductTileVm>());

    public void Dispose() => CatalogCacheService.ReplaceProducts(_saved);

    // пачка 12 шт за 1200, штука 120
    private static CatalogProductTileVm Tile(string id = "p12") => new(id, "Сигареты", "1200.00 сом", false)
    {
        Barcode = "4700000012001", Unit = "шт", Quantity = 5,
        PieceOption = new ProductPackageOption { Id = "pk12", Name = "штука", QuantityInPackage = 12, Unit = "шт", PieceUnitPrice = 120 },
    };

    private static JsonElement Line(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static double Units(string json, CatalogProductTileVm? tile, SaleLedgerEntry? ledger = null) =>
        ReturnLinePack.StockUnitsPerQty(Line(json), tile, ledger);

    [Fact]
    public void Server_sale_line_without_package_fields_priced_as_a_piece_returns_a_twelfth_of_a_pack()
    {
        // строка GET pos/sales/{id}/: 3 шт по 120, полей упаковки нет
        var perQty = Units("""{"product_id":"p12","quantity":"3","unit_price":"120.00"}""", Tile());
        perQty.Should().BeApproximately(1.0 / 12, 1e-12);
        (3 * perQty).Should().BeApproximately(0.25, 1e-12, "3 шт из пачки 12 — это +0,25 пачки, а не +3");
    }

    [Fact]
    public void Server_sale_line_priced_as_a_whole_pack_returns_whole_packs()
    {
        Units("""{"product_id":"p12","quantity":"2","unit_price":"1200.00"}""", Tile()).Should().Be(1.0);
    }

    [Fact]
    public void Ambiguous_price_is_treated_as_pieces_so_stock_is_never_inflated()
    {
        // 500 — между штукой (120) и пачкой (1200): не понять. Заниженный остаток поправит сверка с сервером, завышенный — нет.
        Units("""{"product_id":"p12","quantity":"1","unit_price":"500.00"}""", Tile()).Should().BeApproximately(1.0 / 12, 1e-12);
    }

    [Fact]
    public void Plain_product_without_piece_sale_is_unchanged()
    {
        var plain = new CatalogProductTileVm("plain", "Хлеб", "40.00 сом", false) { Barcode = "4700000012002", Unit = "шт", Quantity = 5 };
        Units("""{"product_id":"plain","quantity":"3","unit_price":"40.00"}""", plain).Should().Be(1.0);
        Units("""{"product_id":"plain","quantity":"3","unit_price":"40.00"}""", null).Should().Be(1.0);
    }

    [Fact]
    public void Checkout_answer_fields_decide_before_price()
    {
        // pos/checkout/: sale_package = штуки, null = не штуки; sale_package_id рядом с packs_qty — целые пачки
        Units("""{"product_id":"p12","quantity":"3","unit_price":"1200.00","sale_package":"pk12"}""", Tile()).Should().BeApproximately(1.0 / 12, 1e-12);
        Units("""{"product_id":"p12","quantity":"3","unit_price":"120.00","sale_package":null}""", Tile()).Should().Be(1.0);
        Units("""{"product_id":"p12","quantity":"24","unit_price":"100.00","sale_package_id":"pk12","packs_qty":"2","units_per_pack":"12"}""", Tile()).Should().Be(1.0);
        // pos/sale-items/: sale_package_id строкой — штуки
        Units("""{"product_id":"p12","quantity":"3","unit_price":"1200.00","sale_package_id":"pk12"}""", Tile()).Should().BeApproximately(1.0 / 12, 1e-12);
    }

    [Fact]
    public void Ledger_of_the_sold_receipt_decides_before_price_even_without_a_tile()
    {
        // товара сейчас нет в каталоге (фоновая загрузка) — штук в пачке берутся из записи кассы о чеке
        var ledger = new SaleLedgerEntry
        {
            SaleId = "s1",
            PackLines =
            {
                new SaleLedgerPackLine { ProductId = "p12", Piece = true, PackageId = "pk12", PerPack = 12, UnitPrice = 120m, Quantity = 3 },
                new SaleLedgerPackLine { ProductId = "p12", Piece = false, PerPack = 12, UnitPrice = 1200m, Quantity = 1 },
            },
        };
        Units("""{"product_id":"p12","quantity":"3","unit_price":"120.00"}""", null, ledger).Should().BeApproximately(1.0 / 12, 1e-12);
        Units("""{"product_id":"p12","quantity":"1","unit_price":"1200.00"}""", null, ledger).Should().Be(1.0, "строка целой пачки того же чека");
    }

    [Fact]
    public void FromCart_records_piece_lines_and_whole_packs_of_the_same_product_only()
    {
        CatalogCacheService.ReplaceProducts(new[] { Tile() });
        var cart = """
            {"items":[
              {"product_id":"p12","quantity":3,"unit_price":"120.00","sale_package_id":"pk12","pack_units":12},
              {"product_id":"p12","quantity":1,"unit_price":"1200.00"},
              {"product_id":"bread","quantity":2,"unit_price":"40.00"}
            ]}
            """;
        var lines = ReturnLinePack.FromCart(cart);
        lines.Should().HaveCount(2);
        lines.Should().ContainSingle(l => l.Piece && l.PerPack == 12 && l.PackageId == "pk12" && l.UnitPrice == 120m);
        lines.Should().ContainSingle(l => !l.Piece && l.UnitPrice == 1200m);
        ReturnLinePack.FromCart("не json").Should().BeEmpty();
        ReturnLinePack.FromCart(null).Should().BeEmpty();
    }

    [Fact]
    public void Stock_units_of_a_cart_line_use_pack_units_when_the_tile_is_missing()
    {
        // аудит Д-3: каталог в эту секунду заменяется в фоне — плитки нет; раньше 6 шт списывались как 6 пачек
        var line = Line("""{"product_id":"p12","quantity":6,"unit_price":"120.00","sale_package_id":"pk12","pack_units":12}""");
        CartDisplayHelper.LineQuantityInStockUnits(line, null).Should().BeApproximately(0.5, 1e-12);
        CartDisplayHelper.LineQuantityInStockUnits(line, Tile()).Should().BeApproximately(0.5, 1e-12);
        var old = Line("""{"product_id":"p12","quantity":6,"unit_price":"120.00","sale_package_id":"pk12"}""");
        CartDisplayHelper.LineQuantityInStockUnits(old, Tile()).Should().BeApproximately(0.5, 1e-12, "старая строка без pack_units — по плитке");
    }

    [Fact]
    public void Index_sees_replaced_catalog_immediately()
    {
        CatalogCacheService.ReplaceProducts(new[] { Tile("a") });
        CatalogCacheService.FindProductById("A").Should().NotBeNull();
        CatalogCacheService.ReplaceProducts(new[] { Tile("b") });
        CatalogCacheService.FindProductById("a").Should().BeNull();
        CatalogCacheService.FindProductById("b").Should().NotBeNull();
        CatalogCacheService.UpsertProduct(Tile("c"));
        CatalogCacheService.FindProductById("c").Should().NotBeNull();
    }
}

/// <summary>2026-12-22 (аудит, локализация): «1 packs» → «1 pack»; русский «уп.» как раньше.</summary>
[Collection("UserPreferences")]
public sealed class PackStockTextPluralTests
{
    [Fact]
    public void English_uses_singular_for_one_and_russian_keeps_short_word()
    {
        var saved = PackStockText.Localizer;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            PackStockText.Localizer = (_, _, en, _, _) => en;
            PackStockText.Format(1, 12, inv).Should().Be("1 pack");
            PackStockText.Format(2, 12, inv).Should().Be("2 packs");
            PackStockText.Format(1 + 1.0 / 12, 12, inv).Should().Be("1 pack + 1 pc");
            PackStockText.Format(0.25, 12, inv).Should().Be("3 pcs");
            PackStockText.Localizer = (ru, _, _, _, _) => ru;
            PackStockText.Format(1, 12, inv).Should().Be("1 уп.");
            PackStockText.Format(5.25, 12, inv).Should().Be("5 уп. + 3 шт");
        }
        finally
        {
            PackStockText.Localizer = saved;
        }
    }
}
