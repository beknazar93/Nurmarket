// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — создание и выбор чеков, вкладки и сессии открытых чеков
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.ViewModels.Main;

public sealed partial class BasketPanelViewModel
{
    public void CreateNewReceipt()
    {
        // 2026-10-02: на пустом чеке «+ Новый чек» не открывает ещё одну пустую вкладку.
        if (LineCount == 0 && GetActiveSession() is { DeferredAt: null } current)
        {
            CartMessage = Tr.T($"«{current.BaseName}» и так пустой — добавляйте товары.", $"«{current.BaseName}» бош — товарларды кошуңуз.",
                $"“{current.BaseName}” is already empty — add products.", $"«{current.BaseName}» zaten boş — ürün ekleyin.", $"«{current.BaseName}» bo'sh — mahsulot qo'shing.");
            return;
        }

        if (!TryEnsureReceiptSlotAvailable())
            return;

        PersistActiveSessionSnapshot();

        var session = new OpenReceiptSession
        {
            Id = Guid.NewGuid().ToString("N"),
            CartJson = "{}",
        };
        _sessions.Add(session);
        RenameReceiptSessions();
        _previousSessionId = _activeSessionId;
        _activeSessionId = session.Id;
        ActiveReceiptTitle = session.BaseName;

        _cart.ResetForNewReceipt();
        SyncLinesAndTotals();
        CartMessage = Tr.T($"Открыт «{session.BaseName}».", $"«{session.BaseName}» ачылды.",
            $"Opened “{session.BaseName}”.", $"«{session.BaseName}» açıldı.", $"«{session.BaseName}» ochildi.");
        RaiseCartCommands();
    }

    /// <param name="closedShiftId">2026-10-17, этап 4: id закрытой смены — для журнала «Удалено из чека»
    /// (к этому моменту PosApp.ActiveShiftId уже пуст).</param>
    public void ClearAfterShiftClose(string? closedShiftId = null)
    {
        // 2026-10-06, стресс-тест перед 1.17.54: «Отложить чек» с 27.09 оставляет чек вкладкой «Отложен ЧЧ:ММ», а закрытие
        // смены стирало все вкладки — отложенный чек пропадал молча (предупреждение спрашивает только про текущий чек).
        // Теперь стирается только текущий чек; другие вкладки с товарами остаются, как раньше оставался список «Отложенные».
        var kept = _sessions
            .Where(s => s.Id != _activeSessionId && GetSessionSummary(s).Lines > 0)
            .ToList();
        // 2026-10-17, этап 4: неоплаченные строки текущего чека, стёртые закрытием смены, — в журнал удалений.
        var removed = LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindShiftClose, shiftId: closedShiftId);
        SendRemovalsToServer(TakeServerRemovals(removed), closedShiftId, "закрытие смены"); // 2026-12-25: чек не оплачен — удаления отдельным POST (deleted_items)
        _cart.Clear();
        _sessions.Clear();
        EnsurePrimarySession();
        if (kept.Count > 0)
        {
            _sessions.AddRange(kept);
            RenameReceiptSessions();
            PosLogger.Log($"SHIFT: после закрытия смены сохранены вкладки с товарами: {kept.Count}.", "SHIFT");
        }
        SyncLinesAndTotals();
        CartMessage = kept.Count > 0
            ? Tr.T($"Отложенные чеки сохранены: {kept.Count}.", $"Калтырылган чектер сакталды: {kept.Count}.", $"Held receipts kept: {kept.Count}.",
                $"Bekleyen fişler korundu: {kept.Count}.", $"Kutishdagi cheklar saqlandi: {kept.Count}.")
            : "";
        RebuildReceiptTabs();
        PushCustomerDisplay();
        RaiseCartCommands();
    }

    private void SelectReceiptTab(ReceiptTabVm? tab)
    {
        if (tab is null || tab.IsActive || string.IsNullOrWhiteSpace(tab.Id))
            return;

        var target = _sessions.FirstOrDefault(s => s.Id == tab.Id);
        if (target is null)
            return;

        // 2026-10-02, владелец: «если чек пустой, почему автоматически он не закрывается?». Пустая
        // вкладка закрывалась только после оплаты; при переключении на другую она оставалась висеть
        // («Чек 2 • 0 тов.»). Теперь пустую обычную (не отложенную) вкладку, с которой уходят, убираем.
        var leaving = GetActiveSession();
        var dropLeaving = leaving != null && leaving.Id != target.Id && leaving.DeferredAt == null
                          && LineCount == 0 && _sessions.Count > 1;

        PersistActiveSessionSnapshot();
        _previousSessionId = dropLeaving ? null : _activeSessionId;
        _activeSessionId = target.Id;
        if (dropLeaving)
        {
            _sessions.Remove(leaving!);
            PosLogger.Log("Пустая вкладка чека закрыта при переходе на другую.", "CART");
        }
        // Открыли отложенный чек — покупатель вернулся, дальше это обычный чек.
        var wasHeld = target.DeferredAt != null;
        if (wasHeld)
        {
            target.DeferredAt = null;
            RenameReceiptSessions();
        }
        ActiveReceiptTitle = target.BaseName;
        ApplySessionToCart(target);
        SyncLinesAndTotals();
        CartMessage = wasHeld
            ? Tr.T("Отложенный чек снова открыт.", "Калтырылган чек кайра ачылды.", "The held receipt is open again.",
                "Bekleyen fiş yeniden açıldı.", "Kutishdagi chek qayta ochildi.")
            : Tr.T($"Активен «{target.BaseName}».", $"«{target.BaseName}» активдүү.",
                $"Active: “{target.BaseName}”.", $"Etkin: «{target.BaseName}».", $"Faol: «{target.BaseName}».");
        RaiseCartCommands();
    }

    private void RefreshReceiptTabs()
    {
        if (_suppressTabRebuild)
            return;

        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
    }

    private void RebuildReceiptTabs()
    {
        // Отложенный чек без товаров (например, после восстановления состояния) — обычная вкладка.
        // Активную вкладку не проверяем: отложенный чек перестаёт быть отложенным, когда его
        // открывают (SelectReceiptTab), а пока кассир переключает вкладки, строки ещё старые.
        var cleared = false;
        foreach (var session in _sessions.Where(s => s.DeferredAt != null && s.Id != _activeSessionId))
        {
            if (GetSessionSummary(session).Lines == 0)
            {
                session.DeferredAt = null;
                cleared = true;
            }
        }
        if (cleared)
            RenameReceiptSessions();

        // 2026-11-21 (жалоба «зависание при переключении вкладок»): набор вкладок тот же (только сумма/активность) — меняем подписи у уже созданных
        // плиток, а не очищаем список и не создаём заново: раньше каждое добавление товара пересоздавало все плитки вкладок во всех раскладках.
        var sameSet = ReceiptTabs.Count == _sessions.Count;
        for (var i = 0; sameSet && i < _sessions.Count; i++)
            sameSet = ReceiptTabs[i].Id == _sessions[i].Id;
        if (sameSet)
        {
            for (var i = 0; i < _sessions.Count; i++)
            {
                var session = _sessions[i];
                var isActive = session.Id == _activeSessionId;
                var (lines, total) = isActive ? (LineCount, Total) : GetSessionSummary(session);
                var tab = ReceiptTabs[i];
                tab.Title = FormatTabTitle(session.BaseName, lines, total);
                tab.IsActive = isActive;
            }
            (SelectReceiptTabCommand as RelayCommand<ReceiptTabVm>)?.RaiseCanExecuteChanged();
            return;
        }

        ReceiptTabs.Clear();
        foreach (var session in _sessions)
        {
            var isActive = session.Id == _activeSessionId;
            var (lines, total) = isActive
                ? (LineCount, Total)
                : GetSessionSummary(session);
            ReceiptTabs.Add(new ReceiptTabVm(
                session.Id,
                FormatTabTitle(session.BaseName, lines, total),
                isActive,
                SelectReceiptTabCommand));
        }

        (SelectReceiptTabCommand as RelayCommand<ReceiptTabVm>)?.RaiseCanExecuteChanged();
    }

    private void EnsurePrimarySession(bool resetCart = false)
    {
        if (_sessions.Count == 0)
        {
            var primary = new OpenReceiptSession
            {
                Id = Guid.NewGuid().ToString("N"),
                BaseName = Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek"),
                CartJson = "{}",
            };
            _sessions.Add(primary);
            _activeSessionId = primary.Id;
            ActiveReceiptTitle = primary.BaseName;
        }

        RenameReceiptSessions();

        if (resetCart)
        {
            _cart.ResetForNewReceipt();
            var active = GetActiveSession();
            if (active != null)
                active.CartJson = "{}";
        }
    }

    private OpenReceiptSession? GetActiveSession() =>
        _sessions.FirstOrDefault(s => s.Id == _activeSessionId) ?? _sessions.FirstOrDefault();

    private void PersistActiveSessionSnapshot()
    {
        var active = GetActiveSession();
        if (active is null)
            return;

        active.CartJson = OpenReceiptSnapshot.Capture(_cart).CartJson;
    }

    private void RenameReceiptSessions()
    {
        for (var index = 0; index < _sessions.Count; index++)
            _sessions[index].BaseName = _sessions[index].DeferredAt is { } heldAt
                ? Tr.T($"Отложен {heldAt:HH:mm}", $"Калтырылган {heldAt:HH:mm}", $"Held {heldAt:HH:mm}", $"Bekleyen {heldAt:HH:mm}", $"Kutishda {heldAt:HH:mm}")
                : index == 0
                    ? Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek")
                    : Tr.T($"Чек {index + 1}", $"Чек {index + 1}", $"Receipt {index + 1}", $"Fiş {index + 1}", $"Chek {index + 1}");

        var active = GetActiveSession();
        if (active != null)
            ActiveReceiptTitle = active.BaseName;
    }

    private void ApplySessionToCart(OpenReceiptSession session)
    {
        ApplyCartJson(session.CartJson);
        // 2026-11-06 (аудит Этапа 2, С-2): прокат этого чека отменили, пока была открыта другая вкладка — строку «Прокат №N» убираем сейчас.
        if (_cancelledRentalLines.Remove(session.Id, out var prefix))
            RemoveRentalLine(prefix);
        EnsureCouponsHydrated();
        StripLostCoupon(session.Id); // 2026-12-10 (аудит 10.12, дыра 2): потерянный после перезапуска купон — скидка снимается из чека
    }

    /// <summary>После успешной оплаты доп. вкладки ("Чек 2", "Чек 3"...) она свою роль
    /// выполнила — оставлять пустую вкладку висеть было неудобно. Возвращаемся на ТУ вкладку,
    /// с которой кассир переключился на оплаченную (а не всегда на "Негизги чек") — если он
    /// оплачивал Чек 2, придя туда с Чек 3, после оплаты должен снова оказаться на Чек 3.
    /// Если такой вкладки уже нет (тоже успели закрыть/оплатить) — откатываемся на первичную.
    /// Публичный: вызывается из MainWindow ПОСЛЕ проверки отложенных чеков
    /// (OpenNextDeferredCartIfAnyAsync) — если у кассира есть отложенный чек, восстановление
    /// отложенного в приоритете.
    ///
    /// Удаляет строго ID сессии, захваченный в PayAsync ДО сетевого запроса оплаты (см.
    /// _paidSessionId/_paidSessionPreviousId), а не "текущую активную сессию" на момент
    /// вызова — за время запроса (может занять больше секунды) кассир вполне мог успеть
    /// переключиться на другую вкладку, и тогда "текущая активная" была бы уже ЧУЖОЙ, ещё
    /// не оплаченной вкладкой с товарами. Если кассир к этому моменту уже смотрит на другую
    /// вкладку — просто убираем оплаченную пустую вкладку из списка, не трогая то, что у
    /// него сейчас открыто.</summary>
    public void ReturnToPrimaryReceiptIfSecondary()
    {
        var paidId = _paidSessionId;
        var previousId = _paidSessionPreviousId;
        _paidSessionId = null;
        _paidSessionPreviousId = null;
        if (string.IsNullOrEmpty(paidId))
            return;

        var index = _sessions.FindIndex(s => s.Id == paidId);
        if (index < 0)
            return;

        var wasStillActive = _activeSessionId == paidId;

        // 2026-09-27, «отложенный чек не удаляется после оплаты»: кнопка «Отложить чек» оставляет
        // отложенный чек вкладкой и открывает новую. Правила после оплаты:
        //  • отложенный чек касса сама не открывает — его покупатель ещё не вернулся;
        //  • две пустые вкладки ни к чему: если рядом есть пустая обычная вкладка, оплаченная
        //    убирается (так и для «Основного чека», который оплатили, вернувшись к отложенному);
        //  • если кроме оплаченной остались только отложенные — оплаченная (уже пустая) остаётся
        //    новым чеком для следующего покупателя.
        var emptyOther = _sessions.FirstOrDefault(s => s.Id != paidId && s.DeferredAt == null && IsEmptySession(s));
        // 2026-12-03 (отзыв клиента: «после другой продажи касса возвращается в отложенный чек, при спешке его продают вместе с новым»):
        // настройка «Отложенный чек остаётся отложенным» — касса сама не переходит ни в один чек с товарами, только в пустой.
        var keepHeld = NurMarketKassa.Services.UserPreferences.Instance.HeldReceiptStaysHeld;
        OpenReceiptSession? target;
        if (index == 0)
        {
            if (emptyOther is null || !wasStillActive)
                return;
            target = emptyOther;
        }
        else
        {
            target = (!string.IsNullOrEmpty(previousId) && previousId != paidId
                ? _sessions.FirstOrDefault(s => s.Id == previousId)
                : null) ?? _sessions[0];
            if (target.DeferredAt != null || (keepHeld && !IsEmptySession(target)))
            {
                target = emptyOther;
                if (target is null && wasStillActive)
                    return;
            }
        }

        _sessions.RemoveAt(index);
        RenameReceiptSessions();
        RebuildReceiptTabs();

        if (!wasStillActive || target is null)
            return;

        _activeSessionId = target.Id;
        ActiveReceiptTitle = target.BaseName;
        ApplySessionToCart(target);
        SyncLinesAndTotals();
        RaiseCartCommands();
    }

    /// <summary>2026-12-03: какой чек из очереди «Отложенные» касса открывает сама после оплаты — самый старый; null — никакой
    /// (очередь пуста или включено «Отложенный чек остаётся отложенным, пока не откроют сами»).</summary>
    public static NurMarketKassa.Services.DeferredCartEntry? NextDeferredAfterSale() =>
        NurMarketKassa.Services.UserPreferences.Instance.HeldReceiptStaysHeld
            ? null
            : NurMarketKassa.Services.DeferredCartsStore.LoadAll().OrderBy(x => x.SavedAt).FirstOrDefault();

    private bool IsEmptySession(OpenReceiptSession session) =>
        session.Id == _activeSessionId ? LineCount == 0 : GetSessionSummary(session).Lines == 0;

    private void ApplyCartJson(string? cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson) || cartJson == "{}")
        {
            _cart.ResetForNewReceipt();
            return;
        }

        new OpenReceiptSnapshot { CartJson = cartJson }.ApplyTo(_cart);
        if (!_cart.HasCart)
            _cart.ResetForNewReceipt();
    }

    private bool TryEnsureReceiptSlotAvailable()
    {
        if (_sessions.Count < MaxOpenReceipts)
            return true;

        ShowReceiptLimitReached();
        return false;
    }

    private void ShowReceiptLimitReached()
    {
        var message = Tr.T(
            "Достигнут лимит открытых чеков (максимум 10). Завершите или удалите существующие чеки.",
            "Ачык чектердин саны чегине жетти (эң көбү 10). Учурдагы чектерди аяктаңыз же өчүрүңүз.", "Open receipt limit reached (maximum 10). Complete or delete existing receipts.", "Açık fiş sınırına ulaşıldı (en fazla 10). Mevcut fişleri tamamlayın veya silin.", "Ochiq cheklar chegarasiga yetildi (ko'pi bilan 10 ta). Mavjud cheklarni yakunlang yoki o'chiring.");
        _prompts.ShowWarning(message);
        _ = _dialogService.ShowInfoAsync(message);
    }

    private static string BuildHeldLabel(string prefix) =>
        $"{prefix} #{DeferredCartsStore.Count() + 1} ({DateTime.Now:HH:mm})";

    private void NotifyHeldReceiptsChanged()
    {
        OnPropertyChanged(nameof(HasHeldReceipts));
        OnPropertyChanged(nameof(CanHoldReceipt)); // 2026-12-11
        OnPropertyChanged(nameof(ShowDeferredList));
        (ReturnPreviousReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>2026-11-21 (жалоба «зависание при переключении вкладок», «оптимизация»): строки и итог неактивной вкладки считались заново — разбор JSON чека — для КАЖДОЙ
    /// вкладки на каждое добавление товара и каждое переключение. Снимок неактивного чека не меняется, пока не записан новый (новая строка CartJson),
    /// поэтому итог запоминается вместе со ссылкой на строку, из которой он посчитан.</summary>
    private static (int Lines, double Total) GetSessionSummary(OpenReceiptSession session)
    {
        var json = session.CartJson;
        if (session.SummaryJson is not null && ReferenceEquals(session.SummaryJson, json))
            return (session.SummaryLines, session.SummaryTotal);
        var summary = GetSessionSummary(json);
        session.SummaryJson = json;
        session.SummaryLines = summary.Lines;
        session.SummaryTotal = summary.Total;
        return summary;
    }

    private static (int Lines, double Total) GetSessionSummary(string cartJson)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            var root = doc.RootElement;
            var lines = OpenReceiptSnapshot.CountLines(cartJson);
            var total = root.ValueKind == System.Text.Json.JsonValueKind.Object
                ? CartTotalsCalculator.Calculate(root).TotalDue
                : 0;
            return (lines, total);
        }
        catch
        {
            return (0, 0);
        }
    }

    // 2026-10-19, К1 (аудит 19.10, проблема 8: «Основной чек • 6 тов. • 1517....» обрезалось): вкладка — «Основной чек ·
    // 1 517,96» (MoneyText, без «сом» и без числа позиций — оно видно в самом чеке), чтобы сумма была видна целиком во
    // всех раскладках и на 1024. lineCount оставлен в подписи метода — его передают прежние вызовы.
    private static string FormatTabTitle(string baseName, int lineCount, double total) =>
        $"{baseName} · {MoneyText.Amount(total)}";

    private void EnsureCartInitialized()
    {
        if (_cart.HasCart)
            return;

        _cart.ResetForNewReceipt();
    }
}
