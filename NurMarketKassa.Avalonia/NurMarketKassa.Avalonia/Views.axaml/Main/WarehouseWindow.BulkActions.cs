using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (1.18.2, задача 5): кнопка «Действия ▾» в панели отмеченных товаров (категория, цена, архив, Excel — <see cref="ProductBulkWindow"/>)
/// и пункт «Выгрузить в Excel…» в «⋯» товара (сразу выбрана его категория — выгрузка «по категории» без галочек).</summary>
public partial class WarehouseWindow
{
    private Button? _bulkActionsButton;

    private void InitBulkActions()
    {
        _bulkActionsButton = new Button { Name = "BulkActionsButton", Content = ProductBulkWindow.ActionsText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2), Focusable = false };
        _bulkActionsButton.Classes.Add("SecondaryButton");
        AutomationProperties.SetName(_bulkActionsButton, ProductBulkWindow.ActionsText);
        _bulkActionsButton.Flyout = BuildBulkMenu();
        BulkBarActions.Children.Add(_bulkActionsButton);
    }

    public MenuFlyout BuildBulkMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.FlyoutPresenterClasses.Add("row-menu");
        foreach (var (mode, text) in new[]
                 {
                     (ProductBulkWindow.Mode.Category, ProductBulkWindow.CategoryText),
                     (ProductBulkWindow.Mode.Price, ProductBulkWindow.PriceText),
                     (ProductBulkWindow.Mode.Export, ProductBulkWindow.ExportText),
                     (ProductBulkWindow.Mode.Archive, ProductBulkWindow.ArchiveText),
                 })
        {
            if (mode == ProductBulkWindow.Mode.Archive)
                menu.Items.Add(new Separator()); // архив — под чертой, не рядом с частыми действиями
            var item = new MenuItem { Header = text, Tag = mode, MinHeight = 44 };
            AutomationProperties.SetName(item, text);
            item.Click += async (_, _) => await RunBulkAsync(mode).ConfigureAwait(true);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>Отмеченные галочками товары (те, что ещё есть в каталоге).</summary>
    private System.Collections.Generic.List<CatalogProductTileVm> PickedProducts() =>
        CatalogCacheService.Products.ToList().Where(p => _printPicked.Contains(p.Id)).ToList();

    private async System.Threading.Tasks.Task RunBulkAsync(ProductBulkWindow.Mode mode)
    {
        try
        {
            if (mode != ProductBulkWindow.Mode.Export && !EnsureCanEditProducts())
                return;
            var picked = PickedProducts();
            if (picked.Count == 0)
                return;
            var window = new ProductBulkWindow(mode, picked);
            await window.ShowDialog(this).ConfigureAwait(true);
            if (window.DoneIds.Count == 0)
                return;
            // изменённые снимаем с галочек, пропущенные остаются отмеченными — видно, с чем ещё разобраться
            foreach (var id in window.DoneIds)
                _printPicked.Remove(id);
            SyncRowChecks();
            UpdatePrintPickButton();
            await _viewModel.EnsureCatalogLoadedAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: массовое действие не выполнено: {ex}", "WARNING");
        }
    }

    private async void ExportCategory_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: CatalogProductTileVm product })
            return;
        try
        {
            await new ProductBulkWindow(ProductBulkWindow.Mode.Export, PickedProducts(), product.Category?.Trim() ?? "").ShowDialog(this).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Склад: окно выгрузки не открылось: {ex}", "WARNING");
        }
    }
}
