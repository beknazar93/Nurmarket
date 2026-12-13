using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-04 (этап 1 «касса и программа владельца вместе»): пункт меню ☰ «Доп. функции». 2026-12-11: пункта нет, остался вход «Накладная из файла».</summary>
public partial class MainWindow
{
    internal void NavigateExtras()
    {
        _viewModel.CloseSideMenu();
        // 2026-12-11: пункт «Доп. функции» убран — функции открываются плитками Маркетплейса (OwnerExtras.MenuAvailable всегда false, пункт меню не показывается).
        if (!OwnerExtras.MenuAvailable)
            return;
    }

    /// <summary>2026-12-04 (этап 2): «Накладная из файла» — «Склад → Приёмка» (права и тариф проверяет обычный вход в склад) и выбор файла.</summary>
    internal void OpenInvoiceImport()
    {
        NavigateWarehouse();
        if (WindowSingleton.Find(WindowSingleton.KeyOf<WarehouseWindow>()) is WarehouseWindow warehouse)
            warehouse.StartInvoiceImport();
    }
}
