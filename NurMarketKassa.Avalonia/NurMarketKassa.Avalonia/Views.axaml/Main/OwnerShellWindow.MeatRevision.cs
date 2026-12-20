using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NurMarketKassa.AvaloniaHost.Views;

public partial class OwnerShellWindow
{
    /// <summary>2026-12-20 (ответ Умара 19.12, 409 stock_mismatch): окно «Мясной отдел» просит открыть «Склад → Ревизия». Тем же пунктом меню, что и «Склад» (права проверяет он);
    /// true — склад открылся и вкладка «Ревизия» выбрана, false — нет прав / вкладка скрыта тарифом.</summary>
    internal bool OpenWarehouseRevision()
    {
        if (!_navButtons.TryGetValue("warehouse", out var nav))
            return false;
        nav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return _activeSection is { Key: "warehouse", Window: WarehouseWindow warehouse } && warehouse.SelectNavTab("revision");
    }
}
