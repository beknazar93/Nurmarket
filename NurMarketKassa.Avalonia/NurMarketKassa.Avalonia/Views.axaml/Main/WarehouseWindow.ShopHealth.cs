using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (1.18.2, задача 8): «Проверка магазина» — одна кнопка в шапке склада (касса и программа владельца). Ссылки из итога:
/// «Показать на складе» оставляет в «Товарах» только найденные (плашка «Проверка: … ✕»), «Неотправленное» открывается своим окном.</summary>
public partial class WarehouseWindow
{
    private Button? _shopHealthButton;

    private void InitShopHealth()
    {
        if (RefreshWarehouseButton.Parent is not Panel header)
            return;
        _shopHealthButton = new Button { Name = "ShopHealthButton", Content = ShopHealthWindow.EntryText(), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6) };
        _shopHealthButton.Classes.Add("SecondaryButton");
        AutomationProperties.SetName(_shopHealthButton, ShopHealthWindow.EntryText());
        ToolTip.SetTip(_shopHealthButton, Tr.T("Товары без цены, штрихкода и категории, минусовые остатки, цена ниже закупки, неотправленные чеки, копия базы",
            "Баасы, штрихкоду жана категориясы жок товарлар, терс калдыктар, сатып алуудан төмөн баа, жөнөтүлбөгөн чектер, базанын көчүрмөсү",
            "Products without a price, barcode or category, negative stock, price below cost, unsent receipts, database backup",
            "Fiyatsız, barkodsuz, kategorisiz ürünler, eksi stok, alış altı fiyat, gönderilmemiş fişler, veritabanı yedeği",
            "Narxsiz, shtrix-kodsiz va kategoriyasiz mahsulotlar, manfiy qoldiq, xariddan past narx, yuborilmagan cheklar, baza nusxasi"));
        _shopHealthButton.Click += async (_, _) => await RunShopHealthAsync().ConfigureAwait(true);
        header.Children.Insert(header.Children.IndexOf(RefreshWarehouseButton), _shopHealthButton);
    }

    private async Task RunShopHealthAsync()
    {
        if (_shopHealthButton is not { IsEnabled: true } button)
            return;
        if (!PaidToolGate.Ensure(PaidTool.WhShopCheck, this)) // 2026-12-11: платный инструмент склада
            return;
        // 2026-12-07: новые права сотрудника — закрывает только явный запрет.
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.StoreCheck))
            return;
        button.IsEnabled = false;
        try
        {
            await _viewModel.EnsureCatalogLoadedAsync().ConfigureAwait(true);
            var window = new ShopHealthWindow(CollectShopHealth);
            await window.ShowDialog(this).ConfigureAwait(true);
            if (window.Chosen is { } finding)
                OpenHealthFinding(finding);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: «Проверка магазина» не открылась: {ex}", "WARNING");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    /// <summary>Каталог в памяти, сроки, очереди «Неотправленного» (по правам смотрящего) и копии базы. Закупка — только тем, кому она видна на складе.</summary>
    private static ShopHealthInput CollectShopHealth()
    {
        var unsent = OutboxService.Default.Counts(OutboxSetup.CurrentAccess());
        return new ShopHealthInput(CatalogCacheService.Products.ToArray(), RevisionShowPurchase, ProductExpiryIndex.Marks,
            unsent.Waiting, unsent.Errors, ShopHealth.LastBackupTime(), DateTime.Now);
    }

    public void OpenHealthFinding(HealthFinding finding)
    {
        if (finding.Fix == HealthFix.Outbox)
        {
            OutboxWindow.ShowOrActivate(this);
            return;
        }
        if (finding.Fix != HealthFix.Products)
            return;
        WarehouseTabs.SelectedItem = ProductsTabItem;
        if (_viewModel.StockFilter != "all")
            SetStockFilter("all");
        ResetSaleUnitFilter();
        ProductSearchBox.Text = "";
        _viewModel.SetChangedFilter(finding.ProductIds);
        ShowChangedBanner(Tr.T($"Проверка: {finding.Title} — {finding.Count}  ✕", $"Текшерүү: {finding.Title} — {finding.Count}  ✕", $"Check: {finding.Title} — {finding.Count}  ✕",
            $"Kontrol: {finding.Title} — {finding.Count}  ✕", $"Tekshiruv: {finding.Title} — {finding.Count}  ✕"), finding.Advice);
    }
}
