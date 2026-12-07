using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 4): путь «Отменить акт» — один на «Историю списаний» и «Прошлые ревизии». Роль (владелец / администратор) → свежие акты с сервера →
/// проверка состояния → окно с причиной → обратный акт (<see cref="StockActReversal.CancelAsync"/>) → сообщение. Кассиру кнопки не показываются, а если путь всё же вызван — отказ и запись
/// в журнал безопасности.</summary>
public static class StockActCancelFlow
{
    /// <summary>Подмена окна подтверждения в тестах: вернуть причину или null (отказ).</summary>
    public static Func<IReadOnlyList<InventoryAct>, Task<string?>>? DialogOverride { get; set; }

    /// <summary>Подмена сообщений в тестах.</summary>
    public static Action<string>? MessageOverride { get; set; }

    /// <summary>Показывать кнопку «Отменить акт» — владелец или администратор.</summary>
    public static bool CanOffer => StockActReversal.IsAllowed;

    /// <summary>true — остатки менялись (акт отменён целиком или частично), список надо перечитать.</summary>
    public static async Task<bool> RunAsync(Window? owner, IReadOnlyList<string> actIds)
    {
        if (!StockActReversal.IsAllowed)
        {
            PosLogger.Log($"Отмена акта {string.Join(",", actIds)}: отказ — нет прав (не владелец и не администратор).", "SECURITY");
            Say(owner, StockActReversal.Denied());
            return false;
        }
        if (ProductActions.InventoryApi is not { } api)
        {
            Say(owner, Tr.T("Учёт остатков недоступен в этом режиме.", "Бул режимде калдыкты эсепке алуу жеткиликсиз.", "Stock accounting is not available in this mode.", "Stok takibi bu modda kullanılamıyor.", "Bu rejimda qoldiq hisobi mavjud emas."));
            return false;
        }

        StockActReversal.Resolved resolved;
        try
        {
            resolved = await StockActReversal.ResolveAsync(api, actIds).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отмена акта: список актов не получен ({ex.Message}).", "WARNING");
            Say(owner, Tr.T("Акт не отменён: ", "Акт жокко чыгарылган жок: ", "The document was not cancelled: ", "Belge iptal edilmedi: ", "Hujjat bekor qilinmadi: ") + ServerOutageMonitor.FriendlyError(ex));
            return false;
        }
        if (resolved.Error is { } error)
        {
            Say(owner, error);
            return false;
        }

        string? reason;
        if (DialogOverride is { } fake)
            reason = await fake(resolved.Sources).ConfigureAwait(true);
        else
        {
            var dialog = new StockActCancelDialog(resolved.Sources);
            if (owner is null || !await dialog.ShowDialog<bool>(owner).ConfigureAwait(true))
                return false;
            reason = dialog.Reason;
        }
        if (string.IsNullOrWhiteSpace(reason))
            return false;

        var result = await StockActReversal.CancelAsync(actIds, reason, null).ConfigureAwait(true);
        Say(owner, result.Message);
        return result.Ok || result.Partial;
    }

    private static void Say(Window? owner, string text)
    {
        if (MessageOverride is { } fake)
            fake(text);
        else
            PosMessageBox.Show(owner, text, Tr.T("Отмена акта", "Актыны жокко чыгаруу", "Cancel document", "Belge iptali", "Hujjatni bekor qilish"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }
}
