using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-04 (этап 1 «касса и программа владельца вместе»): пункт меню ☰ «Доп. функции».</summary>
public partial class MainWindow
{
    internal void NavigateExtras()
    {
        _viewModel.CloseSideMenu();
        // вторая линия защиты (пункт кассиру и на «Стандарте» не виден)
        if (!OwnerExtras.MenuAvailable)
            return;
        _ = PosDialogHost.ShowAsync(new ExtraFeaturesDialog(this, _permissions), this);
    }

    /// <summary>2026-12-04 (этап 2): «Накладная из файла» — «Склад → Приёмка» (права и тариф проверяет обычный вход в склад) и выбор файла.</summary>
    internal void OpenInvoiceImport()
    {
        NavigateWarehouse();
        if (WindowSingleton.Find(WindowSingleton.KeyOf<WarehouseWindow>()) is WarehouseWindow warehouse)
            warehouse.StartInvoiceImport();
    }
}
