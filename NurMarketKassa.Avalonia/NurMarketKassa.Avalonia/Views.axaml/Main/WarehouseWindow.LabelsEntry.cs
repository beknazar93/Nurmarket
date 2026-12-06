using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-21 (владелец: «все редакторы — в одну вкладку»): единый вход в вкладку «Ценники и штрихкоды» из других окон — Маркетплейс
/// («Открыть»), приход товара («Печать этикеток») и т.п. Программа владельца открывает раздел «Склад» (как пункт меню, с проверкой прав), касса —
/// окно склада (как <see cref="RequestWriteOff"/>); затем выбирается вкладка, при необходимости — с позициями (товар, штрихкод, копии).</summary>
public partial class WarehouseWindow
{
    /// <summary>Просьба «открыть вкладку Ценники и штрихкоды» открытым складам (в программе владельца это раздел «Склад»).</summary>
    private static event Action<IReadOnlyList<(string ProductId, string? Barcode, int Copies)>?>? LabelsRequested;

    /// <summary>Только для проверочного стенда (в программе всегда null): вместо открытия вкладки получает окно-источник и позиции.</summary>
    public static Action<Window?, IReadOnlyList<(string ProductId, string? Barcode, int Copies)>?>? LabelsRequestOverride;

    /// <summary>Открыть вкладку «Ценники и штрихкоды». <paramref name="items"/> — позиции накладной: 2026-12-04 они открываются отдельным окном поверх неё
    /// (<see cref="Dialogs.ReceiptLabelsWindow"/>, заголовок <paramref name="caption"/>) и не подмешиваются в список «Печати» склада. null — просто открыть вкладку.</summary>
    public static void RequestLabels(Window? from, IReadOnlyList<(string ProductId, string? Barcode, int Copies)>? items = null, string? caption = null)
    {
        if (LabelsRequestOverride is { } hook) // 2026-11-27: проверочный стенд — «Ценники» в приёмке и накладной: какие позиции переданы, без открытия окна склада
        {
            hook(from, items);
            return;
        }
        if (items is { Count: > 0 })
        {
            if (!AppMode.IsOwner && !CanViewProducts(from))
                return;
            _ = Dialogs.ReceiptLabelsWindow.OpenAsync(from, items, caption);
            return;
        }
        if (AppMode.IsOwner && ProductActionPlan.OpenSection is { } openSection)
        {
            openSection("warehouse");
            // Раздел создаётся в той же очереди — просьба уходит после него.
            Dispatcher.UIThread.Post(() => LabelsRequested?.Invoke(items));
            return;
        }

        if (!CanViewProducts(from))
            return;
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var warehouse = desktop?.Windows.OfType<WarehouseWindow>().FirstOrDefault(w => w.IsVisible);
        if (warehouse is null)
        {
            warehouse = App.GetRequiredService<WarehouseWindow>();
            warehouse.Show(from?.Owner as Window ?? from);
        }
        else
            warehouse.Activate();
        warehouse.HandleLabelsRequest(items);
    }

    /// <summary>2026-12-04 (владелец: «Печать выбранных» из «Товаров» — тем же отдельным окном, что из накладной): только переданные товары, копии — по умолчанию.
    /// Список «Быстрой печати» вкладки «Штрихкоды» не пополняется и не стирается; вкладка и галочки «Товаров» не меняются. Право и покупку проверяет окно.</summary>
    public async Task OpenPickedLabelsAsync(IReadOnlyList<string> productIds)
    {
        if (productIds.Count == 0)
            return;
        var wasUnlocked = PaidFeatureGate.IsUnlocked(PaidFeature.BulkPriceTag);
        var items = productIds.Select(id => (id, (string?)null, 0)).ToList();
        await Dialogs.ReceiptLabelsWindow.OpenAsync(this, items, Dialogs.ReceiptLabelsWindow.PickedTitle(items.Count), Dialogs.ReceiptLabelsWindow.PickedListText).ConfigureAwait(true);
        if (!wasUnlocked && PaidFeatureGate.IsUnlocked(PaidFeature.BulkPriceTag))
            RefreshPaidFeatureVisibility(); // серийный номер ввели по дороге в окно
    }

    private static bool CanViewProducts(Window? from)
    {
        if (App.GetRequiredService<IPermissionService>().HasPermission(PosPermissions.ViewProducts))
            return true;
        PosLogger.Log($"Permission denied: {PosPermissions.ViewProducts}", "WARNING");
        PosDialogs.Error(from, T("Недостаточно прав для выполнения этой операции.", "Бул операцияны аткарууга укук жетишсиз.",
                "Insufficient permissions to perform this operation.", "Bu işlemi gerçekleştirmek için yetkiniz yok.", "Bu amalni bajarish uchun huquq yetarli emas."),
            T("Склад", "Кампа", "Warehouse", "Depo", "Ombor"));
        return false;
    }

    private void OnLabelsRequested(IReadOnlyList<(string ProductId, string? Barcode, int Copies)>? items) => HandleLabelsRequest(items);

    private void HandleLabelsRequest(IReadOnlyList<(string ProductId, string? Barcode, int Copies)>? items)
    {
        if (items is { Count: > 0 })
            OpenLabelsTabWith(items);
        else
            OpenBarcodesTab(null);
    }

    private void InitLabelsRequests()
    {
        LabelsRequested += OnLabelsRequested;
        Closed += (_, _) => LabelsRequested -= OnLabelsRequested;
    }
}
