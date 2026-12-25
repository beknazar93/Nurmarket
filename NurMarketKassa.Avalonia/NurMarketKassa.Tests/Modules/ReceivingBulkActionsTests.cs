using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Modules;

/// <summary>2026-12-25 (модуль «Закупки», сравнение с UMAG п. 4): массовые действия в приёмке меняют строки тем же кодом, что ручная правка ячейки;
/// «Вернуть прежнюю цену», наценка, пропуски и «Отменить». Доступ по модулю — SaleRestrictionsTests (общая коллекция статических модулей). Без сети и без боевых данных.</summary>
[Collection("ReceivingMarkupSettings")]
public sealed class ReceivingBulkActionsTests : IDisposable
{
    public ReceivingBulkActionsTests() => ReceivingBulkFeature.ForTests = null;

    public void Dispose() => ReceivingBulkFeature.ForTests = null;

    private static ReceivingLineVm Existing(string id, double purchase, double sale, double originalSale)
    {
        var line = new ReceivingLineVm { OriginalSalePrice = originalSale, OriginalPurchasePrice = purchase };
        line.ProductId = id;
        line.Source = ReceivingSource.Warehouse;
        line.Quantity = 2;
        line.PurchasePrice = purchase;
        line.SalePrice = sale;
        return line;
    }

    private static ReceivingLineVm New(double purchase, double sale)
    {
        var line = new ReceivingLineVm { ProductName = "Новый" };
        line.Source = ReceivingSource.Unknown;
        line.Quantity = 1;
        line.PurchasePrice = purchase;
        line.SalePrice = sale;
        return line;
    }

    [Fact]
    public void Markup_matches_manual_cell_edit_and_skips_lines_without_purchase()
    {
        var a = Existing("a", 100, 120, 120);
        var b = Existing("b", 37.5, 50, 50);
        var noPurchase = New(0, 80);
        var twinA = Existing("a", 100, 120, 120);
        var twinB = Existing("b", 37.5, 50, 50);
        twinA.MarkupText = "35";
        twinA.CommitText();
        twinB.MarkupText = "35";
        twinB.CommitText();

        var r = ReceivingBulkActions.SetMarkup(new[] { a, b, noPurchase }, "35");

        a.SalePrice.Should().Be(twinA.SalePrice, "та же наценка, что ввод в ячейку");
        b.SalePrice.Should().Be(twinB.SalePrice);
        a.SaleMode.Should().Be(twinA.SaleMode, "признак «вручную» — как при вводе в ячейку");
        noPurchase.SalePrice.Should().Be(80, "без закупки считать не из чего");
        r.Changed.Should().Be(2);
        r.Skipped.Should().Be(1);
    }

    [Fact]
    public void Set_sale_price_uses_cell_rules_and_rejects_a_barcode()
    {
        var a = Existing("a", 100, 120, 120);
        var twin = Existing("a", 100, 120, 120);
        twin.SetSaleText("149,50");
        twin.CommitText();
        var r = ReceivingBulkActions.SetSalePrice(new[] { a }, "149,50");
        a.SalePrice.Should().Be(149.5);
        a.SaleMode.Should().Be(twin.SaleMode, "признак «вручную» — как при вводе в ячейку");
        r.Should().Be(new ReceivingBulkActions.Result(1, 0));

        var rejected = ReceivingBulkActions.SetSalePrice(new[] { a }, "4600000000013");
        a.SalePrice.Should().Be(149.5, "штрихкод ценой не становится — как в ячейке");
        a.PriceProblemText.Should().BeEmpty("после действия ячейка закрыта (CommitText)");
        rejected.Should().Be(new ReceivingBulkActions.Result(0, 1));
    }

    [Fact]
    public void Restore_previous_sale_returns_catalog_price_before_this_receipt()
    {
        var raised = Existing("a", 100, 140, 120);
        var same = Existing("b", 50, 70, 70);
        var fresh = New(30, 45);

        var r = ReceivingBulkActions.RestorePreviousSale(new[] { raised, same, fresh });

        raised.SalePrice.Should().Be(120, "цена товара в каталоге до прихода");
        same.SalePrice.Should().Be(70);
        fresh.SalePrice.Should().Be(45, "у нового товара прежней цены нет");
        r.Changed.Should().Be(1);
        r.Skipped.Should().Be(1);
        ReceivingBulkActions.HasPreviousSale(fresh).Should().BeFalse();
    }

    [Fact]
    public void Restored_previous_price_becomes_manual_like_a_cell_edit()
    {
        var line = Existing("a", 100, 120, 120);
        line.EnableReceivingPricing(); // как в приёмке: цена из карточки
        line.SetSaleText("150");
        line.CommitText();
        line.SaleMode.Should().Be(SalePriceMode.Manual);

        ReceivingBulkActions.RestorePreviousSale(new[] { line }).Changed.Should().Be(1);

        line.SalePrice.Should().Be(120);
        line.SaleMode.Should().Be(SalePriceMode.Manual, "автонаценка прежнюю цену больше не перезапишет");
    }

    [Fact]
    public void Undo_restores_prices_and_mode_before_the_bulk_action()
    {
        var a = Existing("a", 100, 120, 120);
        var b = Existing("b", 40, 55, 55);
        var modeA = a.SaleMode;
        var undo = ReceivingBulkActions.Capture(new[] { a, b });
        ReceivingBulkActions.SetSalePrice(new[] { a, b }, "999");
        a.SalePrice.Should().Be(999);

        ReceivingBulkActions.Restore(undo);

        a.SalePrice.Should().Be(120);
        b.SalePrice.Should().Be(55);
        a.SaleMode.Should().Be(modeA);
        a.PurchasePrice.Should().Be(100);
        a.Quantity.Should().Be(2);
        undo.Count.Should().Be(2);
    }

    [Fact]
    public void Result_text_has_counts()
    {
        ReceivingBulkActions.ResultText(new ReceivingBulkActions.Result(3, 1)).Should().Contain("3").And.Contain("1");
    }
}

/// <summary>2026-12-25: массовые действия открывает только включённый модуль-функция «Закупки»; без ответа сервера по модулям — выключены (приёмка как раньше).</summary>
[Collection("ServerAddonsStatic")]
public sealed class ReceivingBulkModuleGateTests : IDisposable
{
    public ReceivingBulkModuleGateTests()
    {
        ReceivingBulkFeature.ForTests = null;
        FuncModules.SetForTests(null);
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = new Version(1, 18, 15);
    }

    public void Dispose()
    {
        ReceivingBulkFeature.ForTests = null;
        FuncModules.Reset();
        CompanyModules.SetForTests(null);
        FuncModuleAccess.AppVersionOverride = null;
    }

    private static void Purchasing(bool enabled) =>
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(System.Text.Json.JsonDocument.Parse(
            "{\"plan\":\"standard\",\"items\":[{\"id\":\"purchasing\",\"enabled\":" + (enabled ? "true" : "false") + ",\"source\":\"added\",\"monthly\":\"200.00\"}]}").RootElement));

    [Fact]
    public void Off_without_module_answer_and_when_module_is_off()
    {
        ReceivingBulkFeature.IsAvailable.Should().BeFalse("ответа сервера по модулям нет — всё как раньше");
        Purchasing(false);
        ReceivingBulkFeature.IsAvailable.Should().BeFalse("модуль «Закупки» не подключён");
    }

    [Fact]
    public void On_when_purchasing_module_is_enabled()
    {
        Purchasing(true);
        ReceivingBulkFeature.IsAvailable.Should().BeTrue();
    }
}
