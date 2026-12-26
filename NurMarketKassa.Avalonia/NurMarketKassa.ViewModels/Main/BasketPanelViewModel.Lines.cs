// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — строки чека: удаление, количество, вес, скидка на строку, запрос прав и кодов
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
    private async Task RemoveLineAsync(CartLineItemVm? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId))
            return;
        if (!DemandPermission(PosPermissions.DeleteCartItem))
            return;

        // 2026-10-17, этап 4 («Контроль удалений», макет MCancelled): при включённой настройке и строке от порога —
        // окно «Убрать из чека?» с причиной; «Оставить» (Esc) — строка остаётся. По умолчанию выключено.
        CartRemovalReasonAnswer? reason = null;
        if (NeedsRemovalReason(line))
        {
            var request = new CartRemovalReasonRequest(line.Title, line.Quantity, line.Unit, line.LineTotal,
                CanRemoveOne: !line.IsWeight && line.Quantity > 1 + 1e-6 && FractionalRule(line) == null); // 2026-10-26 (ХМ2): «Только 1» не для метров
            reason = await AskRemovalReason!(request).ConfigureAwait(true);
            if (reason is null || !IsLineInCart(line))
                return;
        }

        if (!await DemandEmployeeAccessCodeAsync(
                NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                Tr.T("Удаление товара", "Товарды өчүрүү", "Removing an item", "Ürün silme", "Mahsulotni o'chirish"),
                Tr.T($"Введите свой код доступа, чтобы удалить «{line.Title}» из чека.",
                    $"«{line.Title}» товарын чектен өчүрүү үчүн жеке кодуңузду киргизиңиз.",
                    $"Enter your access code to remove \"{line.Title}\" from the receipt.",
                    $"«{line.Title}» ürününü fişten silmek için erişim kodunuzu girin.",
                    $"«{line.Title}» mahsulotini chekdan o'chirish uchun kirish kodingizni kiriting."))
                .ConfigureAwait(true)) // 2026-11-29: было false — на Android (асинхронное окно кода) продолжение уходило в пул, а SyncLinesAndTotals меняет Lines экрана; true возвращает на UI-поток
            return;

        // 2026-12-05: кто подтвердил — окно PIN бейджем старшего (если так) и окно кода.
        var confirmedBy = CartRemovalLogStore.JoinConfirmations(reason?.SeniorConfirmedBy, _lastAccessCodeOwner);

        // 2026-10-17, этап 4: снимок строки до удаления — для журнала «Удалено из чека».
        var removed = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        if (reason is { OnlyOne: true } && removed is { MustWeigh: false, Quantity: > 1 })
        {
            // «Только 1 шт» — то же, что «−» у строки (DecreaseQuantity): количество на одну меньше.
            // 2026-10-17, ревью этапа 4: в журнал — на сколько реально уменьшилась сумма строки (при скидке строки
            // суммой это не средняя цена со скидкой).
            var totalBefore = (double)removed.LineTotal;
            _cart.UpdateQuantity(line.ItemId, Math.Round(removed.Quantity - 1, 0));
            var after = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
            double? oneTotal = after is null ? null : Math.Round(totalBefore - (double)after.LineTotal, 2);
            var oneRecords = LogCartRemovals(new[] { removed }, CartRemovalLogStore.KindOne, reason, confirmedBy, onlyOne: true,
                oneLineTotal: oneTotal);
            KeepRemovalsForServer(oneRecords); // 2026-12-25: и в серверный журнал — вместе с этим чеком (deleted_items)
            RefreshChangedLine(line);
            return;
        }

        _cart.RemoveItem(line.ItemId);
        if (removed is not null)
            KeepRemovalsForServer(LogCartRemovals(new[] { removed }, CartRemovalLogStore.KindLine, reason, confirmedBy)); // 2026-12-25: + серверный журнал (deleted_items)
        SyncLinesAndTotals();
        RaiseCartCommands();
    }

    /// <summary>2026-10-17, этап 4: спрашивать ли причину удаления этой строки. Понятия «пречек» (печать чека до
    /// оплаты) в кассе нет, поэтому условие — только сумма строки от порога.</summary>
    private bool NeedsRemovalReason(CartLineItemVm line)
    {
        var prefs = UserPreferences.Instance;
        return AskRemovalReason != null
               && NurMarketKassa.Services.OperationsGate.AskCartRemovalReason // 2026-12-11: раздел «Операции» платный
               && line.LineTotal + 0.005 >= Math.Max(0, prefs.CartRemovalReasonThreshold);
    }

    /// <summary>2026-10-17, этап 4: строки текущего чека (снимок) — пустой список, если корзины нет.</summary>
    private IReadOnlyList<CartItem> CurrentCartItems()
    {
        try
        {
            return _cart.HasCart ? _cart.Items.ToList() : Array.Empty<CartItem>();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Журнал удалений: строки чека не прочитаны: {ex.Message}", "WARNING");
            return Array.Empty<CartItem>();
        }
    }

    /// <summary>2026-10-17, этап 4 («Контроль удалений»): убранные из текущего чека строки — в журнал
    /// «Удалено из чека» (CartRemovalLogStore, запись в фоне). Ошибка здесь удаление не отменяет.
    /// 2026-12-25: возвращает записанные строки (для серверного журнала, <see cref="CartDeletions"/>); null — ничего не записано (пусто, учебный режим, сбой).</summary>
    private IReadOnlyList<CartRemovalRecord>? LogCartRemovals(IReadOnlyList<CartItem> items, string kind, CartRemovalReasonAnswer? reason = null,
        string? confirmedBy = null, bool onlyOne = false, string? shiftId = null, double? oneLineTotal = null, double? partQuantity = null)
    {
        try
        {
            if (items.Count == 0 || TrainingMode.IsActive) // 2026-11-13 (Н-1): учебный режим — в журнал удалений и «Подозрительные операции» ничего не пишем
                return null;
            var at = DateTimeOffset.Now;
            var batchId = items.Count > 1 ? Guid.NewGuid().ToString("N") : null;
            var receipt = GetActiveSession()?.BaseName;
            var records = items.Select(item =>
            {
                // 2026-12-26 (аудит кассы, п.1): partQuantity — на сколько уменьшили строку «−»/полем количества (как «Только 1 шт», но не обязательно 1).
                var quantity = onlyOne ? (partQuantity is { } part && part > 0 ? part : 1) : item.Quantity;
                var lineTotal = onlyOne && oneLineTotal is { } one && one >= 0
                    ? one
                    : onlyOne && item.Quantity > 0
                    ? Math.Round((double)item.LineTotal / item.Quantity, 2)
                    : (double)item.LineTotal;
                return new CartRemovalRecord
                {
                    At = at,
                    Kind = kind,
                    BatchId = batchId,
                    ShiftId = shiftId ?? PosApp.ActiveShiftId,
                    CashboxId = PosApp.PosCashboxId,
                    CompanyId = CompanyInfoService.LastCompany?.Id,
                    // 2026-10-23 (аудит, круг 8, В-1): «??» не ловит пустую строку — берём первое непустое.
                    Cashier = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName!
                        : !string.IsNullOrWhiteSpace(PosApp.CurrentUserId) ? PosApp.CurrentUserId! : "",
                    CartId = _cart.CartId,
                    Receipt = receipt,
                    ProductId = item.ProductId,
                    Title = item.Name,
                    Quantity = quantity,
                    Unit = Lines.FirstOrDefault(l => string.Equals(l.ItemId, item.Id, StringComparison.Ordinal))?.Unit,
                    UnitPrice = (double)item.UnitPrice,
                    LineTotal = lineTotal,
                    Reason = reason?.Reason,
                    Note = string.IsNullOrWhiteSpace(reason?.Note) ? null : reason!.Note!.Trim(),
                    ConfirmedBy = confirmedBy,
                };
            }).ToList();
            CartRemovalLogStore.Append(records);
            FraudMonitor.OnRemovals(records); // 2026-11-05 (волна 2-Б, функция 2): крупные удаления и «много за смену» — в «Подозрительные операции»
            return records;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Журнал удалений: запись не поставлена: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>2026-12-25 (ответ бэкенда #0028a, deleted_items): строки, убранные из чека, который ещё будет оплачен, — в снимок чека (уйдут с продажей в pos/checkout/,
    /// переживут «Отложить», вкладки и очередь). Убрали последнюю строку — чека не будет: всё накопленное уходит сразу отдельным POST.</summary>
    private void KeepRemovalsForServer(IReadOnlyList<CartRemovalRecord>? records)
    {
        if (records is not { Count: > 0 })
            return;
        try
        {
            if (!_cart.HasCart)
                return;
            if (_cart.LineCount == 0)
            {
                SendRemovalsToServer(TakeServerRemovals(records), null, "чек опустел");
                return;
            }

            CartDeletions.AppendToCart(_cart, records.Select(CartDeletions.FromRecord));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"DELETED_ITEMS: удаление не добавлено в чек (останется только в местном журнале): {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-12-25: всё, что уйдёт в серверный журнал при отмене чека без оплаты: накопленное в снимке чека + эти строки. Поле в снимке очищается (второй раз не уйдёт).
    /// Учебный режим — ничего.</summary>
    private System.Text.Json.Nodes.JsonArray TakeServerRemovals(IReadOnlyList<CartRemovalRecord>? records)
    {
        var all = new List<System.Text.Json.Nodes.JsonNode?>();
        try
        {
            if (TrainingMode.IsActive)
                return new System.Text.Json.Nodes.JsonArray();
            if (_cart.HasCart)
            {
                all.AddRange(CartDeletions.FromSnapshot(_cart.Root, "чек без оплаты").Select(n => n?.DeepClone()));
                if (_cart.Root.ValueKind == JsonValueKind.Object && _cart.Root.TryGetProperty(CartDeletions.SnapshotField, out _))
                    ReceiptSnapshotCartEditor.PatchDeletedItems(_cart, null);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"DELETED_ITEMS: прежние удаления чека не прочитаны: {ex.Message}", "WARNING");
        }

        if (records != null)
            all.AddRange(records.Select(CartDeletions.FromRecord));
        return CartDeletions.Sanitize(all, "чек без оплаты");
    }

    /// <summary>2026-12-25: отдельный POST pos/cart-item-deletions/ в фоне, один раз (у адреса нет защиты от повтора).</summary>
    private static void SendRemovalsToServer(System.Text.Json.Nodes.JsonArray items, string? shiftId, string context)
    {
        if (items.Count == 0)
            return;
        CartDeletions.SendInBackground(CartDeletions.DefaultApi, items, shiftId ?? PosApp.ActiveShiftId, context);
    }

    private static bool CanChangeLineQuantity(CartLineItemVm? line) =>
        line != null && !string.IsNullOrEmpty(line.ItemId);

    private static bool CanDecreaseLineQuantity(CartLineItemVm? line) =>
        CanChangeLineQuantity(line) && line!.Quantity > (line.IsWeight ? 0.1 : 1) + 1e-6;

    /// <summary>2026-10-27 (аудит кассы, Н-10): знаков после запятой при шаге «+»/«−». Строка с дробным количеством (0,5) не весовая по
    /// признаку товара — раньше «+» округлял её до целого (0,5 → 2). Теперь дробь сохраняется: 0,5 → 1,5.</summary>
    private static int StepDecimals(CartLineItemVm line) =>
        line.IsWeight || Math.Abs(line.Quantity - Math.Round(line.Quantity)) > 1e-6 ? 3 : 0;

    private void IncreaseQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;

        if (!string.IsNullOrWhiteSpace(line!.ProductId) && _stockLimitLookup != null)
            line.MaxStockQuantity = _stockLimitLookup(line.ProductId, line.SalePackageId);

        var rule = FractionalRule(line); // 2026-10-26 (ХМ2): метры/м²/литры — шаг единицы, не 1
        var step = line.IsWeight ? 0.1 : rule != null ? (double)rule.Step : 1;
        var next = rule != null ? QuantityRules.Normalize(line.Quantity + step, rule) : Math.Round(line.Quantity + step, StepDecimals(line));
        if (line.MaxStockQuantity is { } limit && next > limit + 1e-6)
        {
            // Не тупик: предлагаем пополнить склад — ровно так же, как при добавлении товара
            // из каталога. Фоновая задача, потому что команда кнопки «+» синхронная.
            _ = OfferReplenishThenSetQuantityAsync(line, next, limit);
            return;
        }

        _cart.UpdateQuantity(line.ItemId, next);
        RefreshChangedLine(line);
    }

    /// <summary>Упёрлись в остаток при изменении количества ПРЯМО В ЧЕКЕ. До 2026-09-22 здесь
    /// показывалось тупиковое «Достигнут лимит остатка» с единственной кнопкой «Закрыть», хотя
    /// пополнение склада в кассе есть и на пути «добавить из каталога» предлагается всегда.
    /// Теперь спрашиваем и, если кассир согласился и акт пополнения реально прошёл, ставим
    /// запрошенное количество.</summary>
    private async Task OfferReplenishThenSetQuantityAsync(CartLineItemVm line, double desired, double limit)
    {
        // 2026-10-04, ТЗ 1.17.48 P0-1: окно вопроса забирало фокус у поля количества, LostFocus применял то же
        // число ещё раз и открывал второе окно, третье… — «Нет» и Esc будто не работали, выйти можно было только
        // «Да» (менял склад). Теперь один вопрос на строку за раз. P0-5: строки уже нет в чеке (чек оплачен,
        // строка удалена) или идёт оплата — не спрашиваем, поле возвращаем к количеству строки.
        if (_paymentInProgress || !IsLineInCart(line) || !_stockOffersOpen.TryAdd(line.ItemId, 0))
        {
            if (!_stockOffersOpen.ContainsKey(line.ItemId))
                ResetQuantityInput(line);
            return;
        }

        try
        {
            await OfferReplenishThenSetQuantityCoreAsync(line, desired, limit).ConfigureAwait(false);
        }
        finally
        {
            _stockOffersOpen.TryRemove(line.ItemId, out _);
        }
    }

    /// <summary>2026-10-04, ТЗ P0-5: идёт оплата — поздние правки количества старых строк не спрашивают про склад.</summary>
    private volatile bool _paymentInProgress;

    private bool IsLineInCart(CartLineItemVm line) =>
        !string.IsNullOrEmpty(line.ItemId)
        && _cart.Items.Any(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));

    /// <summary>Поле количества — обратно к фактическому количеству строки (отказ, ошибка пополнения).</summary>
    private static void ResetQuantityInput(CartLineItemVm line) => line.QuantityInput = line.QuantityDisplay;

    private async Task OfferReplenishThenSetQuantityCoreAsync(CartLineItemVm line, double desired, double limit)
    {
        var formattedLimit = limit.ToString(line.IsWeight ? "0.###" : "0", CultureInfo.InvariantCulture);
        CartMessage = Tr.T($"Достигнут лимит остатка: {formattedLimit} {line.Unit}.", $"Калдык чегине жетти: {formattedLimit} {line.Unit}.",
            $"Stock limit reached: {formattedLimit} {line.Unit}.", $"Stok sınırına ulaşıldı: {formattedLimit} {line.Unit}.",
            $"Qoldiq chegarasiga yetildi: {formattedLimit} {line.Unit}.");

        if (_replenishStock == null || TrainingMode.IsActive || string.IsNullOrWhiteSpace(line.ProductId)) // 2026-11-13 (Н-1): учебный режим склад не пополняет
        {
            ResetQuantityInput(line);
            _prompts.ShowWarning(CartMessage);
            return;
        }

        var confirmed = await _prompts.ConfirmAsync(Tr.T(
            $"На складе только {formattedLimit} {line.Unit}. Продолжить и пополнить склад?",
            $"Кампада болгону {formattedLimit} {line.Unit} бар. Улантып, кампаны толуктайсызбы?",
            $"Only {formattedLimit} {line.Unit} in stock. Continue and restock?",
            $"Stokta yalnızca {formattedLimit} {line.Unit} var. Devam edip depoya stok eklemek ister misiniz?",
            $"Omborda faqat {formattedLimit} {line.Unit} bor. Davom etib, omborni to'ldirasizmi?"),
            // 2026-10-22 (модалки, пакет 1): глагол вместо «Продолжить»; «Отмена» (Esc) — как прежнее «Нет».
            Tr.T("Пополнить склад", "Кампаны толуктоо", "Restock", "Stok ekle", "Omborni to'ldirish"))
            .ConfigureAwait(false);
        // 2026-10-04, ТЗ P0-1/P0-5: «Нет» (Esc) — поле к количеству строки, склад не трогаем; строки уже нет
        // в чеке (оплатили, пока висел вопрос) — тоже ничего не делаем.
        var stillInCart = false;
        await RunOnUiThreadAsync(() =>
        {
            stillInCart = IsLineInCart(line);
            if (!confirmed || !stillInCart || _paymentInProgress)
                ResetQuantityInput(line);
        }).ConfigureAwait(false);
        if (!confirmed || !stillInCart || _paymentInProgress)
            return;

        if (!await _replenishStock(line.ProductId!, desired, line.IsWeight).ConfigureAwait(false))
        {
            await RunOnUiThreadAsync(() => ResetQuantityInput(line)).ConfigureAwait(false);
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            // Остаток перечитываем заново: акт пополнения уже прошёл, и прежний лимит устарел.
            if (_stockLimitLookup != null)
                line.MaxStockQuantity = _stockLimitLookup(line.ProductId!, line.SalePackageId);

            var allowed = line.MaxStockQuantity is { } fresh && desired > fresh + 1e-6 ? fresh : desired;
            _cart.UpdateQuantity(line.ItemId, allowed);
            RefreshChangedLine(line);
            CartMessage = string.Empty;
        }).ConfigureAwait(false);
    }

    private void DecreaseQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;

        var rule = FractionalRule(line!); // 2026-10-26 (ХМ2)
        var minimum = line!.IsWeight ? 0.1 : rule != null ? (double)rule.Min : 1;
        if (line.Quantity <= minimum + 1e-6)
        {
            CartMessage = rule != null
                ? QuantityRules.MinimumMessage(rule, line.Unit)
                : line.IsWeight
                ? Tr.T("Минимальный вес — 0,1 кг.", "Минималдуу салмак — 0,1 кг.", "Minimum weight is 0.1 kg.", "Minimum ağırlık 0,1 kg'dır.", "Minimal og'irlik — 0,1 kg.")
                : Tr.T("Меньше 1 нельзя.", "1ден аз болушу мүмкүн эмес.", "Cannot be less than 1.", "1'den az olamaz.", "1 dan kam bo'lishi mumkin emas.");
            return;
        }

        var step = line.IsWeight ? 0.1 : rule != null ? (double)rule.Step : 1;
        var next = rule != null ? QuantityRules.Normalize(line.Quantity - step, rule) : Math.Round(line.Quantity - step, StepDecimals(line));
        if (next < minimum)
            next = minimum;

        ApplyQuantityDecrease(line, next);
    }

    /// <summary>2026-12-26 (аудит кассы, п.1): уменьшение количества («−», Num −, поле количества) раньше не попадало ни в журнал «Удалено из чека»,
    /// ни в серверный deleted_items — им можно было обойти контроль удалений. Теперь пишется как «Только 1 шт»: разница — в оба журнала,
    /// а при включённом вопросе о причине и сумме строки от того же порога (<see cref="NeedsRemovalReason"/>) — сначала окно причины.</summary>
    private void ApplyQuantityDecrease(CartLineItemVm line, double next)
    {
        if (next >= line.Quantity - 1e-9)
        {
            _cart.UpdateQuantity(line.ItemId, next);
            RefreshChangedLine(line);
            return;
        }

        if (NeedsRemovalReason(line))
        {
            DecreaseWithReasonAsync(line, next).FireAndForget("чек: уменьшение количества с причиной");
            return;
        }

        CommitQuantityDecrease(line, next, null);
    }

    private async Task DecreaseWithReasonAsync(CartLineItemVm line, double next)
    {
        try
        {
            var part = Math.Round(line.Quantity - next, 3);
            var partTotal = line.Quantity > 0 ? Math.Round(line.LineTotal * part / line.Quantity, 2) : line.LineTotal;
            var answer = await AskRemovalReason!(new CartRemovalReasonRequest(line.Title, part, line.Unit, partTotal, CanRemoveOne: false))
                .ConfigureAwait(true);
            if (answer is null || !IsLineInCart(line))
            {
                line.QuantityInput = line.QuantityDisplay; // «Оставить» — количество прежнее
                return;
            }

            CommitQuantityDecrease(line, next, answer);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Уменьшение количества: окно причины не сработало: {ex.Message}", "WARNING");
            line.QuantityInput = line.QuantityDisplay;
        }
    }

    private void CommitQuantityDecrease(CartLineItemVm line, double next, CartRemovalReasonAnswer? reason)
    {
        var before = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        var totalBefore = before is null ? 0 : (double)before.LineTotal;
        _cart.UpdateQuantity(line.ItemId, next);
        var after = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        if (before is not null && after is not null && before.Quantity - after.Quantity > 1e-9)
        {
            var part = Math.Round(before.Quantity - after.Quantity, 3);
            var partTotal = Math.Max(0, Math.Round(totalBefore - (double)after.LineTotal, 2));
            var records = LogCartRemovals(new[] { before }, CartRemovalLogStore.KindOne, reason, reason?.SeniorConfirmedBy,
                onlyOne: true, oneLineTotal: partTotal, partQuantity: part);
            KeepRemovalsForServer(records);
        }

        RefreshChangedLine(line);
    }

    private void SetLineQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;
        // 2026-10-04, ТЗ P0-5: поле старой строки теряет фокус уже после оплаты — строки в чеке нет, применять нечего.
        if (!IsLineInCart(line!))
            return;

        var rule = FractionalRule(line!); // 2026-10-26 (ХМ2)
        var minimum = line!.IsWeight ? 0.1 : rule != null ? (double)rule.Min : 1;
        // 2026-10-27 (приёмка 1.17.63, Д-8): разбор без «1e3»/тысяч (NumberStyles.Any принимал «1e3» как 1000 шт).
        if (!double.TryParse(line.QuantityInput.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var typed)
            || typed <= 0)
        {
            // Не удалось разобрать ввод — возвращаем поле к актуальному количеству.
            line.QuantityInput = line.QuantityDisplay;
            return;
        }

        // 2026-11-01 (аудит 10 из 10, К-07, живая проверка Д-3): штрихкод, попавший в поле количества строки («20001»), не должен стать количеством.
        if (typed > MaxLineQuantity)
        {
            line.QuantityInput = line.QuantityDisplay;
            ShowQuantityWarning(QuantityTooLargeMessage());
            return;
        }

        // 2026-10-27 (приёмка 1.17.63, Д-8): «1,5» у штучного товара молча округлялось (до 2 шт.) и, упираясь в остаток, открывало сразу два
        // модальных окна. Теперь — одно понятное сообщение в чеке (без окна), поле возвращается к прежнему количеству.
        if (!line.IsWeight && rule == null && Math.Abs(typed - Math.Round(typed)) > 1e-9 && Math.Abs(line.Quantity - Math.Round(line.Quantity)) < 1e-6)
        {
            line.QuantityInput = line.QuantityDisplay;
            CartMessage = Tr.T("У штучного товара количество целое: 1, 2, 3… Дробное — только у весовых.",
                "Даана товардын саны бүтүн: 1, 2, 3… Бөлчөк сан — салмак менен сатылуучуларда гана.",
                "Whole pieces only: 1, 2, 3… Fractions are for weighed items.",
                "Adetli üründe miktar tam sayı olmalı: 1, 2, 3… Kesirli miktar yalnızca tartılan ürünlerde.",
                "Donalab sotiladigan mahsulotda miqdor butun: 1, 2, 3… Kasr faqat tarozida o'lchanadiganlarda.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(line.ProductId) && _stockLimitLookup != null)
            line.MaxStockQuantity = _stockLimitLookup(line.ProductId, line.SalePackageId);

        var next = rule != null ? QuantityRules.Normalize(typed, rule) : Math.Round(typed, line.IsWeight ? 3 : 0);
        if (rule != null && typed < minimum - 1e-6)
            CartMessage = QuantityRules.MinimumMessage(rule, line.Unit);
        if (next < minimum)
            next = minimum;

        if (line.MaxStockQuantity is { } limit && next > limit + 1e-6)
        {
            // Как и у кнопки «+»: сначала предлагаем пополнить склад, и только если кассир
            // отказался — обрезаем количество до остатка.
            _ = OfferReplenishThenSetQuantityAsync(line, next, limit);
            return;
        }

        ApplyQuantityDecrease(line, next); // 2026-12-26 (аудит кассы, п.1): уменьшение полем — тоже в журналы удалений
    }

    private void RefreshChangedLine(CartLineItemVm line)
    {
        var updated = _cart.Items.FirstOrDefault(item =>
            string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        if (updated is null)
        {
            SyncLinesFromCart();
            return;
        }

        // Keep the same row and RepeatButton alive while the pointer is held.
        // Recreating Lines here stops Avalonia's repeat sequence after one tick.
        line.Quantity = updated.Quantity;
        line.LineTotal = (double)updated.LineTotal;
        line.DiscountAmount = (double)updated.LineDiscount;
        line.DiscountPercent = updated.DiscountPercent is { } percent ? (double)percent : null;
        line.FixedDiscountAmount = updated.FixedDiscountAmount is { } fixedAmount ? (double)fixedAmount : null;
        UpdateCartTotals();
        RaiseCartCommands();
    }

    private void WeighLine(CartLineItemVm? line)
    {
        if (line is null || !line.IsWeight || string.IsNullOrWhiteSpace(line.ItemId))
            return;
        if (!DemandPermission(PosPermissions.ViewScales))
            return;

        if (_reweighCartLine != null)
            _ = _reweighCartLine(line);
    }

    private async Task ApplyLineDiscountAsync(CartLineItemVm? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId) || _applyLineDiscount == null)
            return;
        if (!DemandPermission(PosPermissions.ApplyDiscount))
            return;

        // 2026-09-28, проверено на сервере (продажи 1143, 1144): у товара с акцией NurCRM сервер
        // сам назначает скидку строки по акции, а скидку кассира на эту строку не принимает —
        // касса показала бы одну сумму, а продажа прошла бы на другую. Предлагаем скидку на чек.
        if (ReceiptSnapshotCartEditor.LineHasPromotion(_cart, line.ItemId))
        {
            _prompts.ShowWarning(Tr.T(
                $"На «{line.Title}» действует акция NurCRM — скидку этой строки назначает сервер по акции, свою скидку на неё поставить нельзя. Используйте скидку на весь чек.",
                $"«{line.Title}» товарына NurCRM акциясы колдонулат — бул саптын арзандатуусун сервер акция боюнча коёт, өз арзандатууңузду коюуга болбойт. Бүт чекке арзандатууну колдонуңуз.",
                $"A NurCRM promotion applies to “{line.Title}” — the server sets this line's discount from the promotion, so you can't add your own. Use a discount on the whole receipt.",
                $"«{line.Title}» için NurCRM kampanyası geçerli — bu satırın indirimini sunucu kampanyaya göre belirler, kendi indiriminizi ekleyemezsiniz. Tüm fişe indirim uygulayın.",
                $"«{line.Title}» uchun NurCRM aksiyasi amal qiladi — bu qator chegirmasini server aksiya bo'yicha belgilaydi, o'z chegirmangizni qo'yib bo'lmaydi. Butun chekka chegirma qo'llang."));
            return;
        }

        if (!await DemandCashierPasswordAsync(
                Tr.T("Изменение позиции", "Позицияны өзгөртүү", "Editing line item", "Kalem düzenleme", "Pozitsiyani o'zgartirish"),
                Tr.T($"Введите пароль кассы, чтобы изменить «{line.Title}» в чеке.",
                    $"«{line.Title}» товарын чекте өзгөртүү үчүн касса сырсөзүн киргизиңиз.", $"Enter the till password to change “{line.Title}” in the receipt.", $"«{line.Title}» ürününü fişte değiştirmek için kasa şifresini girin.", $"Chekdagi «{line.Title}» pozitsiyasini o'zgartirish uchun kassa parolini kiriting."))
                .ConfigureAwait(false))
            return;

        _ = _applyLineDiscount(line);
    }

    /// <summary>2026-11-01 (контрольный аудит, К2-06): оптовая цена строки/чека меняет цену продажи — нужно право «Изменение цены в кассе» (PosPermissions.EditPrice).
    /// Владелец/админ — всегда; если сервер не прислал поле — не блокируем (см. PermissionService.IsPriceEditAllowed). Отказ — понятное сообщение на 5 языках.</summary>
    private bool DemandPriceRight()
    {
        if (_permissions is null || _permissions.HasPermission(PosPermissions.EditPrice))
            return true;
        PosLogger.Log($"Permission denied: {PosPermissions.EditPrice} (оптовая цена)", "WARNING");
        _prompts.ShowWarning(Tr.T("Оптовая цена доступна сотруднику с правом «Изменение цены в кассе». Попросите владельца включить его в программе владельца: Управление → Сотрудники.", // 2026-11-13: сотрудники теперь в программе владельца
            "Дүң баа «Кассада баасын өзгөртүү» укугу бар кызматкерге жеткиликтүү. Ээсинен аны ээсинин программасында күйгүзүүнү сураңыз: Башкаруу → Кызматкерлер.",
            "The wholesale price is available to staff with the “Price change at checkout” permission. Ask the owner to enable it in the owner's program: Management → Employees.",
            "Toptan fiyat «Kasada fiyat değiştirme» yetkisi olan çalışanlara açıktır. Sahibinden sahibin programında açmasını isteyin: Yönetim → Personel.",
            "Ulgurji narx «Kassada narxni o'zgartirish» huquqiga ega xodimga ochiq. Egasidan uni egasining dasturida yoqishni so'rang: Boshqaruv → Xodimlar."));
        return false;
    }

    private bool DemandPermission(string permission)
    {
        if (_permissions is null || _permissions.HasPermission(permission))
            return true;
        PosLogger.Log($"Permission denied: {permission}", "WARNING");
        // 2026-11-13 (живая проверка доступов, замечание 5): отказ называет право (скидка, удаление из чека и т. д.), а не общее «Недостаточно прав».
        _prompts.ShowWarning(NurMarketKassa.Services.PermissionService.DeniedMessage(_permissions, permission));
        return false;
    }

    /// <summary>Второй фактор для удаления/изменения позиций чека — пароль кассы
    /// (Company.cashier_password) сверх обычной проверки прав. Если пароль не настроен
    /// на бэкенде (пусто/null), проверка отключена — не ломает существующие компании.</summary>
    private async Task<bool> DemandCashierPasswordAsync(string title, string message)
    {
        var password = CompanyInfoService.LastCompany?.CashierPassword;
        if (string.IsNullOrEmpty(password))
            return true;

        return await _prompts.ConfirmWithPasswordAsync(title, message, password).ConfigureAwait(false);
    }

    /// <summary>2026-09-08: личный код доступа сотрудника (EmployeeAccessGate) для действия
    /// action — не активен для владельца/админа (есть ViewSettings) и не активен вовсе, пока
    /// владелец не впишет хотя бы один код в Настройки → Сотрудники.</summary>
    private async Task<bool> DemandEmployeeAccessCodeAsync(string action, string title, string message)
    {
        // 2026-10-17, этап 4: чей код подошёл — для журнала «Удалено из чека» (null — код не спрашивали).
        _lastAccessCodeOwner = null;
        if (!NurMarketKassa.Services.EmployeeAccessGate.IsActiveFor(action, _permissions))
            return true;

        Func<string, bool> validator = entered =>
        {
            // 2026-10-18, ревью: проверка и «чей код» — один расчёт PBKDF2.
            if (!NurMarketKassa.Services.EmployeeAccessGate.TryValidate(action, entered, out var matchedBy))
                return false;
            _lastAccessCodeOwner = matchedBy;
            return true;
        };

        // 2026-12-05 (просьба владельца): удаление из чека можно подтвердить и сканом бейджа администратора или владельца (настройка, по умолчанию выключена).
        if (action != NurMarketKassa.Services.EmployeeAccessGate.CartDelete || !NurMarketKassa.Services.OperationsGate.RemovalBadgeApproval)
            return await _prompts.ConfirmWithCodeAsync(title, message, validator).ConfigureAwait(false);

        var answer = await _prompts.ConfirmRemovalWithCodeAsync(title, message, validator).ConfigureAwait(false);
        if (answer.BadgeApprover is { } senior)
            _lastAccessCodeOwner = CartRemovalLogStore.BadgeConfirmation(senior);
        return answer.Granted;
    }

    /// <summary>2026-10-17, этап 4: последний подошедший код доступа (имя сотрудника или «код с сайта»).</summary>
    private string? _lastAccessCodeOwner;

    private void IncreaseManualQuantity()
    {
        if (!double.TryParse(ManualQuantity.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty < 1)
            qty = 1;
        // Округляем до 3 знаков (как вес), а не до целого — иначе введённый вручную дробный вес
        // (например "0.750" для весового товара) после клика "+" превращался бы в целое число.
        ManualQuantity = Math.Round(qty + 1, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void DecreaseManualQuantity()
    {
        if (!double.TryParse(ManualQuantity.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty <= 1)
        {
            ManualQuantity = "1";
            return;
        }

        ManualQuantity = Math.Round(qty - 1, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }
}
