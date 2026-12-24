using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Services;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>2026-12-19 («Учёт мяса по тушам»): окно кассы подключает сюда выбор туши для строки чека (окно со списком туш). Свой хук, как у «Базара» (<see cref="BazaarHooks"/>).</summary>
public static class CarcassHooks
{
    public static Func<CartLineItemVm, Task>? PickCarcass { get; set; }

    /// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 7: «в кассе партию не выбирать», решение «делай как рекомендуешь»): ручной выбор туши в строке чека скрыт — кнопки «Туша…» нет
    /// ни в обычной, ни в простой кассе; списание по порядку (FIFO) делает сервер сам, без carcass_id. Логика выбора не удалена: туша, уже лежащая в строке (старый отложенный чек), уходит в pos/checkout как раньше.
    /// true — вернуть кнопку (только для проверок и на случай, если владелец передумает).</summary>
    public static bool ManualPickVisible { get; set; }
}

/// <summary>2026-12-19 (ответ Умара 18–19.12, модуль «Учёт мяса по тушам»): кнопка «Туша…» в строке чека. Показывается, если модуль включён, чек — локальный (его можно править)
/// и у товара есть открытые туши в списке с сервера (<see cref="ServerCarcasses"/>, кэш — сервер на каждую строку не спрашиваем). Выбор лежит в самой строке чека (carcass_id) и уходит в pos/checkout;
/// по умолчанию (кнопку не трогали) — FIFO, решает сервер. Цену и сумму строки выбор не меняет.</summary>
public sealed partial class BasketPanelViewModel
{
    private ICommand? _carcassLineCommand;

    public ICommand CarcassLineCommand => _carcassLineCommand ??= new AsyncRelayCommand<CartLineItemVm>(
        line => line != null && CarcassHooks.PickCarcass != null ? CarcassHooks.PickCarcass(line) : Task.CompletedTask,
        line => line is { CanPickCarcass: true } && !IsBusy);

    /// <summary>Выбранные туши строк чека: id строки → (id туши, номер).</summary>
    private Dictionary<string, (string Id, string? Number)> CarcassChoices()
    {
        var map = new Dictionary<string, (string Id, string? Number)>(StringComparer.Ordinal);
        if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
            return map;
        foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
            if (ReceiptSnapshotCartEditor.CarcassIdOf(it) is { } id && CartDisplayHelper.TryItemId(it) is { } itemId)
                map[itemId] = (id, ReceiptSnapshotCartEditor.CarcassNumberOf(it));
        return map;
    }

    /// <summary>Кнопку «Туша…» можно показывать в этой строке: чек локальный, модуль включён, у товара есть открытые туши (или туша уже выбрана).
    /// 2026-12-22 (ревью Н-30): у строки с УЖЕ выбранной тушей (старый отложенный чек) кнопка видна всегда, даже когда ручной выбор скрыт или модуль выключен, —
    /// чтобы снять выбор («Авто (FIFO)»), если туша закрыта и сервер откажет; иначе выбор снимался только удалением строки.</summary>
    private bool CanPickCarcassFor(string? productId, bool hasChoice, bool carcassesOn) =>
        (CarcassHooks.ManualPickVisible && carcassesOn || hasChoice) && (_cart.IsStaging || _cart.IsLocalOffline) && !string.IsNullOrWhiteSpace(productId) && (hasChoice || ServerCarcasses.CanPickFor(productId)); // 2026-12-23 (аудит №7, п. 4): у товара «общего веса» выбора туши нет

    /// <summary>Список туш устарел — перечитать в фоне; изменился — строки чека пересобираются (кнопка появится/исчезнет). Модуль выключен или кэш свежий — ничего не делает (без запросов).</summary>
    private void RefreshCarcassesInBackground()
    {
        if (!ServerCarcasses.NeedsRefresh || !_cart.HasCart)
            return;
        // 2026-12-24 (аудит №10, П3): кнопка выбора туши скрыта — список нужен только для «товар по тушам» и групп общего веса, перечитываем реже (не на каждое обновление чека раз в 3 мин)
        if (!CarcassHooks.ManualPickVisible && ServerCarcasses.LoadedForCurrentAccount && ServerCarcasses.Age < HiddenPickRefreshEvery)
            return;
        RefreshCarcassesAsync().FireAndForget("туши: обновление списка"); // 2026-12-19: обёртка с журналом (храповик FireAndForget)
    }

    /// <summary>2026-12-24 (аудит №10, П3): как часто перечитывать список туш из чека, когда ручной выбор туши скрыт.</summary>
    internal static readonly TimeSpan HiddenPickRefreshEvery = TimeSpan.FromMinutes(15);

    private async Task RefreshCarcassesAsync()
    {
        try
        {
            if (await ServerCarcasses.RefreshAsync().ConfigureAwait(false))
                await RunOnUiThreadAsync(RefreshFromCart).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Туши: список не обновлён ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }
}
