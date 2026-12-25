// 2026-12-18 (волна 2 аудита): вынесено из BasketPanelViewModel.cs без изменений — записи после продажи, второй дисплей, отложенные чеки, удаление и очистка чека, отмена очистки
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
    /// <summary>
    /// Вызывается из MainWindow.Dialogs.cs (TryReplenishStockForOverrideAsync) после того, как
    /// кассир нажал «Подтвердить и добавить» на предупреждении о нулевом остатке И реально
    /// пополнил склад через инвентаризационный акт — товар уже добавлен в чек, здесь только
    /// запоминается причина для журнала «Некорректные чеки» (см. LogPendingInsufficientStockOverrideIfAny,
    /// который запишет запись после того, как этот чек реально будет оплачен).
    /// </summary>
    public void RecordInsufficientStockOverride(string productName, double soldQuantity, double addedQuantity, string unit, string? approvedBy = null)
    {
        var soldText = FormatQty(soldQuantity);
        var addedText = FormatQty(addedQuantity);
        // 2026-12-23 (аудит №3 кассы, п. 1): в записи — кто разрешил пополнение (право «Склад» или PIN владельца).
        _pendingInsufficientStockNotes.Add(
            $"{productName} — продано {soldText} {unit} (остаток был равен нулю, пополнено на складе: {addedText} {unit}"
            + (string.IsNullOrWhiteSpace(approvedBy) ? ")" : $"; разрешил: {approvedBy})"));
    }

    private static string FormatQty(double value) =>
        value.ToString(value % 1 < 1e-6 ? "0" : "0.###", CultureInfo.InvariantCulture);

    private void LogPendingInsufficientStockOverrideIfAny(PosCheckoutResult result)
    {
        if (_pendingInsufficientStockNotes.Count == 0)
            return;

        try
        {
            IrregularReceiptsStore.Append(new IrregularReceiptEntry
            {
                Tag = IrregularReceiptEntry.InsufficientStock,
                // 2026-10-23 (аудит, круг 8, В-1): в журнале некорректных чеков — имя кассира, id только если имени нет.
                CashierName = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName : PosApp.CurrentUserId,
                Note = string.Join("; ", _pendingInsufficientStockNotes),
                Total = result.TotalAmount,
                CartJson = result.CartJsonSnapshot ?? "{}",
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"IRREGULAR receipt log failed: {ex}", "IRREGULAR");
        }
        finally
        {
            _pendingInsufficientStockNotes.Clear();
        }
    }

    /// <summary>Пишет проданные позиции в локальную историю (AI-фичи 2026-09-03, п.1 — прогноз
    /// пополнения склада). ДОЛЖНО вызываться до SyncLinesFromCart() — тот заново наполняет Lines
    /// для следующего чека, стирая только что проданные позиции.</summary>
    /// <summary>Номер продажи из ответа сервера на оплату. У офлайн-продажи его нет — тогда
    /// строка истории останется без номера, и бэкфилл на другой кассе подтянет этот чек как
    /// чужой. Задвоения не будет: свою запись касса делает только у себя, а после выгрузки
    /// офлайн-чека сервер вернёт тот же чек уже с номером.</summary>
    private static string? TryReadSaleId(PosCheckoutResult result)
    {
        if (result.CheckoutResponse is not { } response || response.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;

        foreach (var key in new[] { "id", "sale_id", "sale" })
        {
            if (!response.TryGetProperty(key, out var value))
                continue;

            var text = value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        return null;
    }

    /// <summary>2026-11-03 (Д-2): номер чека (number) из ответа оплаты; нет поля (офлайн) — null.</summary>
    private static string? TryReadSaleNumber(PosCheckoutResult result)
    {
        if (result.SavedOffline || result.CheckoutResponse is not { } response || response.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;
        if (!response.TryGetProperty("number", out var value))
            return null;
        var text = value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private void RecordSoldLineItemsForHistory(string? saleId)
    {
        // 2026-10-01: подсказки допродажи этого чека получают номер продажи (выручка допродажи).
        try { UpsellService.LinkSale(_upsellCartKey, saleId); }
        catch (Exception ex) { PosLogger.Log($"Допродажа: продажа не привязана ({ex.Message}).", "WARNING"); }

        try
        {
            var soldAt = DateTime.UtcNow;

            // 2026-09-23. Раньше сюда писалась UnitPrice — цена ДО скидки на позицию, а сама
            // скидка строки не сохранялась нигде. Вся аналитика, которая считает по этой
            // таблице (выгрузка в Excel и Word, Telegram-сводки, ABC, сезонность), завышала
            // выручку ровно на сумму построчных скидок. Пишем фактическую цену за единицу:
            // LineTotal уже за вычетом скидки строки.
            //
            // Скидка на ВЕСЬ чек и оплата бонусами сюда не входят намеренно — они лежат
            // отдельно (ClientLoyaltyStore.RecordSaleAdjustment) и вычитаются на уровне отчёта,
            // иначе вычлись бы дважды.
            var lines = Lines
                .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
                .Select(l => (
                    l.ProductId,
                    l.Title,
                    l.Quantity,
                    EffectiveUnitPrice: l.Quantity > 0
                        ? Math.Max(0, l.LineTotal) / l.Quantity
                        : l.UnitPrice,
                    soldAt))
                .ToList();

            if (lines.Count > 0)
                SoldLineItemsStore.AppendSale(lines, saleId);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Sold line item history write failed: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Бонусная программа (AI-фичи 2026-09-04) — локальная, см. ClientLoyaltyStore.
    /// Начисляет заработанные баллы и списывает те, что кассир применил в диалоге оплаты, ОДНИМ
    /// изменением баланса (earned - redeemed), а не двумя отдельными записями.</summary>
    /// <summary>2026-12-05 (ТЗ «оплата на плохой связи», п. 5, осторожный вариант): ждать сервер заставляет только СПИСАНИЕ баллов (на другой кассе их могли уже потратить).
    /// Начисление не держит кассира: у чека в очереди операция ждёт номер продажи (<see cref="QueuedSaleRef"/>) и уходит после отправки чека.</summary>
    public static bool CanSendInBackground(bool loyaltyEnabled, string? clientId, double pointsRedeemed) =>
        !(loyaltyEnabled && !string.IsNullOrWhiteSpace(clientId) && pointsRedeemed >= 0.005);

    private void CreditOrRedeemLoyaltyPoints(CheckoutViewModel checkoutVm, PosCheckoutResult result, string? saleRef)
    {
        // Скидку и списанные бонусы записываем ВСЕГДА, ещё до проверок бонусной программы:
        // скидка бывает и на чеке без клиента, а отчёту смены она нужна не меньше. Сервер
        // разделить эти две величины не может — он получает их одной суммой.
        RecordSaleAdjustmentForReports(checkoutVm, saleRef);

        if (!UserPreferences.Instance.LoyaltyEnabled)
            return;

        var clientId = checkoutVm.ClientId;
        if (string.IsNullOrWhiteSpace(clientId))
            return;

        try
        {
            var delta = checkoutVm.EarnedPointsPreview - checkoutVm.PointsRedeemed;
            ClientLoyaltyStore.AdjustBalance(clientId, delta);

            // 2026-09-13, живой баг: без привязки к ID продажи полный возврат чека не мог
            // найти и отменить эти же баллы — покупатель сохранял бонусы за возвращённый
            // товар навсегда.
            // 2026-09-21: здесь стоял PosSaleRowFormatter.TrySaleId — извлекатель для СТРОКИ
            // СПИСКА продаж. Он знает только id/sale_id/uuid/pk и не умеет ни вложенный
            // "sale": {...}, ни обёртку "data": {...}, которую checkout иногда возвращает.
            // На таком ответе id не находился, баллы при этом уже были начислены выше —
            // то есть возврат чека не мог их отменить НИКОГДА.
            // 2026-12-03: у чека в очереди saleId — временная ссылка (QueuedSaleRef): серверная операция с баллами ждёт номер продажи, локальная запись переносится на него.
            var saleId = saleRef;
            // 2026-10-05, запрос NurCRM: бонусы на сервере — списание и начисление отдельными операциями с номером чека
            // (сначала списание, чтобы хватило баланса). Без связи — очередь ServerLoyalty.
            var redeemed = checkoutVm.PointsRedeemed;
            var earned = checkoutVm.EarnedPointsPreview;
            _ = Task.Run(async () =>
            {
                if (redeemed >= 0.005)
                    await ServerLoyalty.PostAsync(clientId, -redeemed, "redeem", saleId, null).ConfigureAwait(false);
                if (earned >= 0.005)
                    await ServerLoyalty.PostAsync(clientId, earned, "earn", saleId, null).ConfigureAwait(false);
            });

            if (!string.IsNullOrEmpty(saleId))
            {
                ClientLoyaltyStore.RecordTransaction(saleId, clientId, delta);
            }
            else if (Math.Abs(delta) >= 0.005)
            {
                // Баланс уже изменён (иначе списанные баллы остались бы у покупателя), но без
                // id продажи привязки нет и возврат эти баллы не отменит. Для автономного режима это
                // известное ограничение, для онлайновой продажи — признак, что ответ сервера изменился.
                PosLogger.Log(
                    $"Лояльность: баллы изменены на {delta:0.##}, но id продажи не найден — возврат их не отменит " +
                    $"(offline={result.SavedOffline}).",
                    "WARNING");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Loyalty balance update failed: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Складывает в локальную таблицу скидку чека и ту её часть, что оплачена
    /// бонусами — отсюда отчёты смены берут строки «Скидки» и «Оплачено бонусами».
    /// 2026-12-03: для чека в очереди <paramref name="saleId"/> — временная ссылка (QueuedSaleRef), после отправки запись переносится на номер продажи.</summary>
    private static void RecordSaleAdjustmentForReports(CheckoutViewModel checkoutVm, string? saleId)
    {
        try
        {
            if (string.IsNullOrEmpty(saleId))
                return;

            var discount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
            ClientLoyaltyStore.RecordSaleAdjustment(
                saleId, PosApp.ActiveShiftId, discount, checkoutVm.PointsRedeemed);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Shift adjustment write failed: {ex.Message}", "WARNING");
        }
    }

    private async Task ResetCustomerDisplayStatusAfterDelayAsync()
    {
        try
        {
            // 2026-10-26, владелец (второй монитор): итог оплаты («внесено», «сдача») держался ровно 4 с, хотя в настройках
            // «Очистить экран через, сек.» — например, 10. Теперь после удачной оплаты ждём не меньше этой настройки.
            var version = Interlocked.Increment(ref _customerDisplayResetVersion);
            var delayMs = 4000;
            if (_customerDisplayShowsPayment)
                delayMs = Math.Max(delayMs, UserPreferences.Instance.CustomerDisplay.ClearDelaySeconds * 1000);
            await Task.Delay(delayMs).ConfigureAwait(false);
            await RunOnUiThreadAsync(() =>
            {
                // началась новая оплата или следующий покупатель — экран уже очищен, этот сброс устарел
                if (version != Volatile.Read(ref _customerDisplayResetVersion))
                    return;
                _lastCashReceivedForDisplay = null;
                _lastChangeDueForDisplay = null;
                _lastPaidAmountForDisplay = null;
                _customerDisplayShowsPayment = false;
                _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                PushCustomerDisplay();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY status reset failed: {ex}", "PAYMENT");
        }
    }

    /// <summary>2026-10-26, владелец (второй монитор): итог удачной оплаты на экране покупателя — «Оплата принята», сколько
    /// внесено и сдача (наличные), для безнала, смешанной оплаты и предоплаты долга — сколько оплачено, без выдуманной сдачи.
    /// Только показ: деньги и чек не меняются. Раньше это стояло прямо в PayCoreAsync и умело только наличные.</summary>
    private void ShowPaymentResultOnCustomerDisplay(string paymentMethod, string cashReceived, double effectiveTotal, string message)
    {
        var parsed = double.TryParse(cashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashPaid);
        if (paymentMethod == "cash" && parsed)
        {
            _lastCashReceivedForDisplay = cashPaid;
            // 2026-09-13, живой баг: totals был посчитан ДО открытия диалога оплаты, а
            // кассир мог внутри него применить скидку на чек или списать баллы лояльности
            // (checkoutVm.EffectiveTotalDue меняется, totals.TotalDue — нет). С клиента
            // списывается верная (пересчитанная) сумма, но экран покупателя показывал
            // сдачу от СТАРОЙ суммы — например, скидка снизила сумму на 85 сом, а сдача на
            // экране покупателя показывала на 85 сом меньше, чем реально нужно вернуть.
            // 2026-09-28: если сервер провёл продажу на другую сумму (TotalMismatchWarning),
            // сдача на экране покупателя — от суммы сервера (effectiveTotal уже учитывает это).
            _lastChangeDueForDisplay = Math.Max(0, cashPaid - effectiveTotal);
        }
        else
        {
            _lastCashReceivedForDisplay = null;
            _lastChangeDueForDisplay = null;
        }
        // оплачено: наличные, безнал и смешанная — весь чек; «в долг» — только предоплата, если она была
        _lastPaidAmountForDisplay = paymentMethod == "debt"
            ? (parsed && cashPaid > 0.004 ? cashPaid : null)
            : (effectiveTotal > 0.004 ? effectiveTotal : null);
        _customerDisplayShowsPayment = true;
        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Success, message);
    }

    /// <summary>2026-10-26: убрать итог прошлой оплаты (суммы и пометку) и отменить её отложенный сброс экрана.</summary>
    private void ForgetPaymentOnCustomerDisplay()
    {
        Interlocked.Increment(ref _customerDisplayResetVersion);
        _lastCashReceivedForDisplay = null;
        _lastChangeDueForDisplay = null;
        _lastPaidAmountForDisplay = null;
        _customerDisplayShowsPayment = false;
    }

    /// <summary>public (не private): нужен извне для автосохранения текущего чека при
    /// принудительном выходе — например, когда во время работы истекает подписка компании
    /// (см. MainWindow.HandleSubscriptionExpiredDuringSessionAsync, в другой сборке).</summary>
    public async Task DeferCartAsync()
    {
        if (BlockedInTraining())
            return;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            if (!HasItems)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(Tr.T("Корзина пуста — нечего откладывать.", "Себет бош — калтырууга эч нерсе жок.", "The cart is empty — nothing to hold.", "Sepet boş — beklemeye alınacak bir şey yok.", "Savat bo'sh — kutishga qo'yadigan narsa yo'q."))).ConfigureAwait(false);
                return;
            }

            PersistActiveSessionSnapshot();

            // 2026-09-27, владелец: «при нажатии "Отложить чек" новый чек же должен выходить» —
            // раньше чек уходил в скрытый список «Отложенные» (⋮ Ещё), корзина пустела, и казалось,
            // что чек пропал. Теперь он остаётся вкладкой «Отложен ЧЧ:ММ» рядом, а кассиру
            // открывается новый пустой чек. Прежний путь — только когда вкладок уже максимум.
            if (_sessions.Count < MaxOpenReceipts)
            {
                await RunOnUiThreadAsync(() =>
                {
                    var held = GetActiveSession();
                    if (held != null)
                        held.DeferredAt = DateTime.Now;
                    CreateNewReceipt();
                    var heldName = held?.BaseName ?? "";
                    CartMessage = Tr.T($"Чек отложен — он во вкладке «{heldName}». Открыт новый чек.",
                        $"Чек калтырылды — ал «{heldName}» өтмөгүндө. Жаңы чек ачылды.",
                        $"Receipt held — it's in the “{heldName}” tab. A new receipt is open.",
                        $"Fiş beklemeye alındı — «{heldName}» sekmesinde. Yeni fiş açıldı.",
                        $"Chek kutishga qo'yildi — u «{heldName}» yorlig'ida. Yangi chek ochildi.");
                    PushCustomerDisplay();
                    NotifyHeldReceiptsChanged();
                    RaiseCartCommands();
                }).ConfigureAwait(false);
                return;
            }

            var result = await _deferredCart
                .DeferCurrentCartAsync(startNewSale: false)
                .ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(result.ErrorMessage ?? Tr.T("Не удалось отложить чек.", "Чекти калтыруу мүмкүн болгон жок.", "Could not hold the receipt.", "Fiş beklemeye alınamadı.", "Chekni kutishga qo'yib bo'lmadi."))).ConfigureAwait(false);
                return;
            }

            await RunOnUiThreadAsync(() =>
            {
                _cart.ResetForNewReceipt();
                // 2026-10-04: чек ушёл в «Отложенные» без клиента QR — вкладка теперь для нового покупателя.
                ForgetReceiptClient(_activeSessionId);
                PersistActiveSessionSnapshot();
                SyncLinesAndTotals();
                CartMessage = Tr.T($"Отложено: «{result.Label}». Текущий чек очищен.", $"Калтырылды: «{result.Label}». Учурдагы чек тазаланды.",
                    $"Held: “{result.Label}”. Current receipt cleared.", $"Beklemeye alındı: «{result.Label}». Mevcut fiş temizlendi.",
                    $"Kutishga qo'yildi: «{result.Label}». Joriy chek tozalandi.");
                NotifyHeldReceiptsChanged();
                RaiseCartCommands();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"DEFER failed: {ex}", "DEFER");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Не удалось отложить чек.", "Чекти калтыруу мүмкүн болгон жок.", "Could not hold the receipt.", "Fiş beklemeye alınamadı.", "Chekni kutishga qo'yib bo'lmadi."))).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    private async Task RestoreLastHeldReceiptAsync()
    {
        if (BlockedInTraining())
            return;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            var latest = DeferredCartsStore.TryGetLatest();
            if (latest is null && GetHeldTabEntries().OrderByDescending(x => x.SavedAt).FirstOrDefault() is { } heldTab)
            {
                // 2026-11-21: очередь пуста, но есть чек-вкладка «Отложен ЧЧ:ММ» — возвращаем её (раньше «Нет отложенных чеков»).
                await RunOnUiThreadAsync(() => { OpenHeldTab(heldTab.Id); }).ConfigureAwait(false);
                return;
            }
            if (latest is null)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(Tr.T("Нет отложенных чеков для возврата.", "Кайтаруу үчүн калтырылган чектер жок.", "No held receipts to restore.", "Geri getirilecek bekletilen fiş yok.", "Qayta ochish uchun kutishdagi cheklar yo'q."))).ConfigureAwait(false);
                return;
            }

            await RunOnUiThreadAsync(() =>
            {
                PersistActiveSessionSnapshot();
                var currentHasItems = HasItems;
                var currentJson = OpenReceiptSnapshot.CloneCartJson(OpenReceiptSnapshot.Capture(_cart).CartJson);

                if (currentHasItems)
                {
                    // Вариант Б: SWAP — текущий уходит в архив.
                    DeferredCartsStore.Add(new DeferredCartEntry
                    {
                        Label = BuildHeldLabel(Tr.T("Обмен", "Алмашуу", "Swap", "Değişim", "Almashtirish")),
                        CartJson = currentJson,
                    });
                }

                ApplyCartJson(latest.CartJson);
                DeferredCartsStore.RemoveIds(new[] { latest.Id });
                // 2026-10-04: во вкладке теперь чек другого покупателя — клиента QR с неё снимаем.
                ForgetReceiptClient(_activeSessionId);

                SyncLinesAndTotals();
                CartMessage = currentHasItems
                    ? Tr.T("Чеки обменяны с последним отложенным.", "Чектер акыркы калтырылган менен алмаштырылды.", "Receipts swapped with the last held one.", "Mevcut fiş, son bekletilen fişle yer değiştirdi.", "Cheklar oxirgi kutishdagi chek bilan almashtirildi.")
                    : Tr.T($"Возвращён отложенный чек «{latest.Label}».", $"Калтырылган «{latest.Label}» чеги кайтарылды.",
                        $"Restored held receipt “{latest.Label}”.", $"Bekletilen fiş geri getirildi: «{latest.Label}».",
                        $"Kutishdagi chek qayta ochildi: «{latest.Label}».");
                NotifyHeldReceiptsChanged();
                RaiseCartCommands();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"RESTORE held failed: {ex}", "DEFER");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Не удалось вернуть отложенный чек.", "Калтырылган чекти кайтаруу мүмкүн болгон жок.", "Could not restore the held receipt.", "Bekletilen fiş geri getirilemedi.", "Kutishdagi chekni qayta ochib bo'lmadi."))).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    // 2026-10-22 (модалки, пакет 1, живой аудит): при одном чеке «Удалить чек» была серой — теперь она очищает
    // единственный чек (с подтверждением «Очистить чек»), если в нём есть товары.
    private bool CanDeleteActiveReceiptCore() => (_sessions.Count > 1 || HasItems) && !IsBusy;

    /// <summary>2026-10-18, владелец: «Удалить чек» (вкладку с товарами) — тот же личный код доступа CartDelete, что у
    /// «Очистить чек», если код задан в настройках (Сотрудники / сайт); без кода — как раньше, сразу.</summary>
    private async Task DeleteActiveReceiptAsync()
    {
        var active = GetActiveSession();
        if (active is null)
            return;
        // 2026-10-22 (модалки, пакет 1): единственный чек не удаляется, а очищается — тот же путь, что «Очистить чек»
        // (вопрос, право DeleteCartItem, код CartDelete, журнал удалённого).
        if (_sessions.Count <= 1)
        {
            await ClearCartAsync().ConfigureAwait(false);
            return;
        }
        string? confirmedBy = null;
        if (_sessions.Count > 1 && CurrentCartItems().Any())
        {
            // 2026-10-20 (живой аудит кассы, К11): вкладка с товарами удалялась одним нажатием (без кода CartDelete — вовсе без
            // вопроса). Теперь — как «Очистить корзину»: сначала вопрос, потом (если задан) код.
            var count = CurrentCartItems().Count();
            if (!await _prompts.ConfirmAsync(Tr.T(
                    $"Удалить «{active.BaseName}» вместе с товарами (позиций: {count})?",
                    $"«{active.BaseName}» товарлары менен өчүрүлсүнбү (позиция: {count})?",
                    $"Delete “{active.BaseName}” with its items ({count})?",
                    $"«{active.BaseName}» ürünleriyle birlikte silinsin mi ({count} kalem)?",
                    $"«{active.BaseName}» mahsulotlari bilan o'chirilsinmi (pozitsiyalar: {count})?"),
                    // 2026-10-22 (модалки, пакет 1): глагол и красная кнопка — удаление с товарами необратимо.
                    Tr.T("Удалить чек", "Чекти өчүрүү", "Delete receipt", "Fişi sil", "Chekni o'chirish"),
                    danger: true).ConfigureAwait(false))
                return;
            // 2026-10-18, ревью: как у «Очистить чек» (аудит 16.09) — без права удалять позиции вкладку с товарами не удалить.
            if (!DemandPermission(PosPermissions.DeleteCartItem))
                return;
            if (!await DemandEmployeeAccessCodeAsync(
                    NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                    Tr.T("Удаление чека", "Чекти өчүрүү", "Deleting the receipt", "Fiş silme", "Chekni o'chirish"),
                    Tr.T($"Введите свой код доступа, чтобы удалить «{active.BaseName}» с товарами.",
                        $"«{active.BaseName}» товарлары менен өчүрүү үчүн жеке кодуңузду киргизиңиз.",
                        $"Enter your access code to delete “{active.BaseName}” with its items.",
                        $"«{active.BaseName}» fişini ürünleriyle silmek için erişim kodunuzu girin.",
                        $"«{active.BaseName}»ni mahsulotlari bilan o'chirish uchun kirish kodingizni kiriting."))
                    .ConfigureAwait(false))
                return;
            confirmedBy = _lastAccessCodeOwner;
        }
        await _dispatcher.InvokeAsync(() => DeleteActiveReceipt(active.Id, confirmedBy));
    }

    private void DeleteActiveReceipt(string expectedSessionId, string? confirmedBy)
    {
        var active = GetActiveSession();
        if (active is null)
            return;
        // 2026-10-18: пока спрашивали код, активной стала другая вкладка — её не удаляем (и говорим об этом).
        if (!string.Equals(active.Id, expectedSessionId, StringComparison.Ordinal))
        {
            CartMessage = Tr.T("Чек не удалён — открыта другая вкладка. Откройте нужный чек и удалите снова.",
                "Чек өчүрүлгөн жок — башка өтмөк ачык. Керектүү чекти ачып, кайра өчүрүңүз.",
                "Receipt not deleted — another tab is open. Open the receipt and delete it again.",
                "Fiş silinmedi — başka bir sekme açık. Fişi açıp yeniden silin.",
                "Chek o'chirilmadi — boshqa varaq ochiq. Kerakli chekni ochib, qayta o'chiring.");
            return;
        }

        if (_sessions.Count <= 1)
        {
            _prompts.ShowWarning(Tr.T("«Основной чек» удалить нельзя.", "«Негизги чек» өчүрүлбөйт.", "The “Main receipt” cannot be deleted.", "«Ana fiş» silinemez.", "«Asosiy chek»ni o'chirib bo'lmaydi."));
            return;
        }

        var index = _sessions.FindIndex(s => s.Id == active.Id);
        if (index < 0)
            return;

        // 2026-10-17, этап 4: строки удаляемой вкладки (это текущий чек) — в журнал «Удалено из чека».
        var removed = LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindReceipt, confirmedBy: confirmedBy);
        SendRemovalsToServer(TakeServerRemovals(removed), null, "удалена вкладка чека"); // 2026-12-25: чек не оплачен — удаления отдельным POST (deleted_items)
        _sessions.RemoveAt(index);
        RenameReceiptSessions();
        var nextIndex = Math.Clamp(index - 1, 0, _sessions.Count - 1);
        var next = _sessions[nextIndex];
        _activeSessionId = next.Id;
        ActiveReceiptTitle = next.BaseName;
        ApplySessionToCart(next);
        SyncLinesAndTotals();
        CartMessage = Tr.T($"Чек удалён. Активен «{next.BaseName}».", $"Чек өчүрүлдү. «{next.BaseName}» активдүү.",
            $"Receipt deleted. Active: “{next.BaseName}”.", $"Fiş silindi. Etkin: «{next.BaseName}».", $"Chek o'chirildi. Faol: «{next.BaseName}».");
        RaiseCartCommands();
    }

    private void ClearReceipt()
    {
        _cart.ResetForNewReceipt();
        // 2026-10-04: чек очищен — и клиент QR с него снимается.
        ForgetReceiptClient(_activeSessionId);
        PersistActiveSessionSnapshot();
        SyncLinesAndTotals();
        CartMessage = "";
        RaiseCartCommands();
    }

    private async Task ClearCartAsync()
    {
        if (!HasItems || IsBusy)
            return;

        // 2026-10-22 (модалки, пакет 1): «Очистить чек» — красная, рядом «Отмена» (было «Продолжить»).
        // 2026-11-06 (Д4-40, решение владельца): если вид показывает «Вернуть» (ClearUndoUiReady), вопроса нет — чек можно вернуть 5 секунд. Без «Вернуть» вопрос остаётся.
        if (!ClearUndoUiReady
            && !await _prompts.ConfirmAsync(Tr.T("Очистить текущий чек? Все товары будут убраны из чека.", "Учурдагы чекти тазалайсызбы? Бардык товарлар чектен алынат.",
                    "Clear the current receipt? All items will be removed.", "Mevcut fiş temizlensin mi? Tüm ürünler fişten çıkarılacak.",
                    "Joriy chekni tozalaysizmi? Barcha mahsulotlar chekdan olib tashlanadi."),
                Tr.T("Очистить чек", "Чекти тазалоо", "Clear receipt", "Fişi temizle", "Chekni tozalash"),
                danger: true).ConfigureAwait(false))
            return;

        // 2026-09-16, живой баг аудита ("обход PIN на очистку корзины") — удаление ОДНОЙ позиции
        // (RemoveLineAsync ниже) требует код доступа CartDelete, а полная очистка корзины раньше
        // спрашивала только "точно?" без кода — кассир без права на удаление мог обнулить всю
        // корзину в обход защиты, хотя это как минимум не менее разрушительное действие.
        if (!DemandPermission(PosPermissions.DeleteCartItem))
            return;
        if (!await DemandEmployeeAccessCodeAsync(
                NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                Tr.T("Очистка корзины", "Себетти тазалоо", "Clearing the cart", "Sepet temizleme", "Savatni tozalash"),
                Tr.T("Введите свой код доступа, чтобы очистить корзину.",
                    "Себетти тазалоо үчүн жеке кодуңузду киргизиңиз.",
                    "Enter your access code to clear the cart.",
                    "Sepeti temizlemek için erişim kodunuzu girin.",
                    "Savatni tozalash uchun kirish kodingizni kiriting."))
                .ConfigureAwait(false))
            return;

        // 2026-10-17, этап 4: кто подтвердил кодом — снимаем сразу, до следующего вопроса о коде.
        var confirmedBy = _lastAccessCodeOwner;
        string? undoJson = null;
        ClearedRemovals? serverRemovals = null;
        await _dispatcher.InvokeAsync(() =>
        {
            // 2026-11-06 (Д4-40): снимок чека до очистки — для «Вернуть».
            undoJson = OpenReceiptSnapshot.Capture(_cart).CartJson;
            // 2026-10-17, этап 4: каждая строка очищенного чека — в журнал «Удалено из чека» (одно действие — один BatchId).
            var removed = LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindClear, confirmedBy: confirmedBy);
            // 2026-12-25 (deleted_items): чек не оплачен — удаления уйдут отдельным POST (после окна «Вернуть», если оно есть: возвращённый чек их не теряет и не задваивает).
            serverRemovals = new ClearedRemovals(TakeServerRemovals(removed), PosApp.ActiveShiftId);
            ClearReceipt();
        }).ConfigureAwait(false);
        // 2026-11-06 (Д4-40): плашка «Чек очищен · Вернуть» вместо вопроса.
        if (ClearUndoUiReady && !string.IsNullOrWhiteSpace(undoJson))
        {
            await _dispatcher.InvokeAsync(() => OfferClearUndo(undoJson!, serverRemovals)).ConfigureAwait(false);
            return;
        }
        if (serverRemovals is { } sendNow)
            SendRemovalsToServer(sendNow.Items, sendNow.ShiftId, "очистка чека");
        // 2026-10-23 (аудит П-9): вместо окна «Сообщение» — лёгкая плашка под шапкой; окно — только если плашка недоступна.
        var clearedText = Tr.T("Корзина очищена.", "Себет тазаланды.", "Cart cleared.", "Sepet temizlendi.", "Savat tozalandi.");
        if (!MainStatusViewModel.TryShowInfoToast(clearedText))
            _prompts.ShowToast(clearedText);
    }

    // ── 2026-11-06 (Д4-40, решение владельца): «Очистить чек» без вопроса + «Вернуть» на 5 секунд ─────────────────────────────────────────────
    // Вид (BasketPanelView, волна В7) привязывает плашку к IsClearUndoVisible / ClearUndoText / UndoClearCommand и ставит ClearUndoUiReady = true. Пока вид этого не умеет,
    // вопрос «Очистить текущий чек?» остаётся: стереть чек одним нажатием без возврата нельзя.

    /// <summary>Вид показывает плашку «Чек очищен · Вернуть» и сам поставит true. true — «Очистить чек» не задаёт вопрос.</summary>
    public bool ClearUndoUiReady { get; set; }

    private string? _clearUndoJson;
    private string? _clearUndoSessionId;

    /// <summary>2026-12-25 (deleted_items): удаления очищенного чека для серверного журнала — ждут конца окна «Вернуть» (вернули чек — не отправляются).</summary>
    private sealed record ClearedRemovals(System.Text.Json.Nodes.JsonArray Items, string? ShiftId);

    private ClearedRemovals? _clearUndoRemovals;

    private void FlushClearUndoRemovals()
    {
        var pending = _clearUndoRemovals;
        _clearUndoRemovals = null;
        if (pending is not null)
            SendRemovalsToServer(pending.Items, pending.ShiftId, "очистка чека");
    }
    private int _clearUndoVersion;
    private bool _isClearUndoVisible;
    private ICommand? _undoClearCommand;

    public bool IsClearUndoVisible
    {
        get => _isClearUndoVisible;
        private set => SetProperty(ref _isClearUndoVisible, value);
    }

    public string ClearUndoText => Tr.T("Чек очищен", "Чек тазаланды", "Receipt cleared", "Fiş temizlendi", "Chek tozalandi");

    public string UndoClearText => Tr.T("Вернуть", "Кайтаруу", "Undo", "Geri al", "Qaytarish");

    public ICommand UndoClearCommand => _undoClearCommand ??= new RelayCommand(UndoClear);

    private void OfferClearUndo(string cartJson, ClearedRemovals? removals = null)
    {
        FlushClearUndoRemovals(); // 2026-12-25: прошлую очистку уже не вернуть (её плашку сменила эта) — её удаления уходят сейчас
        _clearUndoRemovals = removals;
        _clearUndoJson = cartJson;
        _clearUndoSessionId = _activeSessionId;
        var version = Interlocked.Increment(ref _clearUndoVersion);
        IsClearUndoVisible = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(ClearUndoWindow).ConfigureAwait(false);
            _dispatcher.Post(() =>
            {
                if (version != Volatile.Read(ref _clearUndoVersion))
                    return;
                _clearUndoJson = null;
                IsClearUndoVisible = false;
                FlushClearUndoRemovals(); // 2026-12-25: окно «Вернуть» закрылось — удаления на сервер
            });
        });
    }

    private void UndoClear()
    {
        var json = _clearUndoJson;
        var sessionId = _clearUndoSessionId;
        Interlocked.Increment(ref _clearUndoVersion);
        _clearUndoJson = null;
        IsClearUndoVisible = false;
        if (string.IsNullOrWhiteSpace(json))
        {
            FlushClearUndoRemovals(); // 2026-12-25
            return;
        }
        // Вернуть можно только в тот же пустой чек: если кассир уже начал новый или перешёл на другую вкладку — не затираем его товары.
        if (!string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal) || _cart.LineCount > 0 || IsBusy)
        {
            CartMessage = Tr.T("Чек уже не вернуть: в нём новые товары или открыта другая вкладка.", "Чекти кайтаруу мүмкүн эмес: ага жаңы товарлар кошулду же башка өтмөк ачык.",
                "The receipt cannot be restored: new items were added or another tab is open.", "Fiş geri getirilemez: yeni ürünler eklendi veya başka bir sekme açık.",
                "Chekni qaytarib bo'lmaydi: unga yangi mahsulotlar qo'shilgan yoki boshqa varaq ochiq.");
            FlushClearUndoRemovals(); // 2026-12-25: чек не вернули — его удаления на сервер
            return;
        }

        _clearUndoRemovals = null; // 2026-12-25: чек вернули — его удаления снова в нём (прежние — в снимке), отдельно не шлём
        ApplyCartJson(json);
        PersistActiveSessionSnapshot();
        SyncLinesAndTotals();
        RaiseCartCommands();
        PosLogger.Log("CART: очистка чека отменена кассиром («Вернуть» в течение 5 с).", "CART");
        CartMessage = Tr.T("Чек возвращён.", "Чек кайтарылды.", "Receipt restored.", "Fiş geri getirildi.", "Chek qaytarildi.");
    }

    /// <summary>2026-11-29 (жалоба «товар долго лежит в корзине — в редких случаях трудно удалить»): команда удаления одна на все строки и занята, пока открыто окно причины/кода доступа
    /// или не закончилось прошлое удаление; нажатие «удалить» в это время молча пропадало. Теперь кассир видит подсказку, а в журнале остаётся строка [CART].</summary>
    internal void NotifyRemoveLineBusy()
    {
        PosLogger.Log("CART: нажатие «удалить из чека» пропущено — команда удаления занята (открыто окно причины/кода доступа или прошлое удаление не закончилось).", "CART");
        CartMessage = Tr.T("Удаление занято: закончите прошлое действие (окно причины или кода доступа) и нажмите «Удалить» ещё раз.",
            "Өчүрүү бош эмес: мурунку аракетти (себеп же кирүү коду терезеси) бүтүрүп, «Өчүрүү» баскычын кайра басыңыз.",
            "Removal is busy: finish the previous action (reason or access code window) and press “Delete” again.",
            "Silme meşgul: önceki işlemi (neden veya erişim kodu penceresi) bitirin ve «Sil» düğmesine yeniden basın.",
            "O'chirish band: oldingi amalni (sabab yoki kirish kodi oynasi) tugating va «O'chirish» tugmasini yana bosing.");
    }
}
