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

/// <summary>2026-12-16 (аудит, дыра 11): оплата чека вынесена из BasketPanelViewModel.cs в отдельный файл — чистый перенос членов, поведение не менялось.</summary>
public sealed partial class BasketPanelViewModel
{
    /// <summary>2026-10-04, ТЗ 1.17.48 P0-5: пока открыт вопрос «пополнить склад?» по строке — оплату не начинаем
    /// (кассир ввёл количество и сразу нажал «Оплатить»: поле применилось по уходу фокуса, а чек ушёл бы со
    /// старым количеством). Во время оплаты поздние правки количества про склад не спрашивают.</summary>
    private async Task PayAsync()
    {
        // 2026-10-18, аудит доступов: продажа/оплата — только с доступом «Продажа» (владельца/админа и компании без
        // выставленных доступов не запирает — см. PermissionService). Сам чек не трогаем.
        if (_permissions is not null && !_permissions.HasPermission(PosPermissions.Sale))
        {
            PosLogger.Log($"Permission denied: {PosPermissions.Sale}", "WARNING");
            // 2026-11-13 (живая проверка доступов, ошибка 3): при can_use_pos=false называем «Работа на кассе», а не включённую «Продажу».
            _prompts.ShowWarning(NurMarketKassa.Services.PermissionService.DeniedMessage(_permissions, PosPermissions.Sale));
            return;
        }

        if (!_stockOffersOpen.IsEmpty)
        {
            CartMessage = Tr.T(
                "Сначала ответьте на вопрос о пополнении склада.",
                "Адегенде кампаны толуктоо суроосуна жооп бериңиз.",
                "Answer the restock question first.",
                "Önce stok ekleme sorusunu yanıtlayın.",
                "Avval omborni to'ldirish savoliga javob bering.");
            return;
        }

        _paymentInProgress = true;
        // 2026-10-27 (аудит кассы, С-4): на время оплаты сканы копятся в очереди и в оплачиваемый чек не попадают.
        _scanGate.Hold();
        try
        {
            await PayCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _paymentInProgress = false;
            await ClearPromoMarkerAsync().ConfigureAwait(false); // 2026-12-10: promo_code из снимка чека убирается после оплаты (успех или отказ)
            // Оплата закончилась (проведена, отменена или упала): накопленные сканы — в чек по порядку (после успеха это уже новый чек).
            // 2026-10-27 (ревью, См-3): идёт закрытие смены — сканы держит оно, их отпустит SetShiftClosing(false).
            if (!_shiftClosing && _scanGate.Release())
            {
                try
                {
                    await RunOnUiThreadAsync(() => { _ = ProcessScanQueueAsync(); }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"PAY: накопленные во время оплаты сканы запущены без UI-потока: {ex.Message}", "WARNING");
                    _ = ProcessScanQueueAsync();
                }
            }
        }
    }

    /// <summary>2026-12-24 (аудит №10, Ф1): цены чека одним запросом products/list/?ids= — только при признаке products_list_ids (без него старый сервер отдал бы весь каталог).</summary>
    private static CartPriceSync.ProductsBatchFetcher? PriceBatchFetcher(ICatalogApiService? api) =>
        api is ICatalogFeedApi feed && ServerCapabilities.Has(ServerCapabilities.ProductsListIds) ? feed.ProductsByIdsAsync : null;

    /// <summary>2026-10-27: сверка цен строк чека с сервером перед оплатой (кассир не должен пробить устаревшую цену).
    /// Не бросает: любая ошибка = оплата как раньше. Плашка — лёгкая, под шапкой, без окна и без отъёма фокуса у сканера.</summary>
    private async Task SyncPricesBeforePaymentAsync()
    {
        try
        {
            var api = PosApp.CatalogApi;
            var outcome = await CartPriceSync.RefreshAsync(
                _cart,
                api is null ? null : api.ProductsDetailAsync,
                OfflineModeHelper.SellLocally,
                applyOnCartThread: PriceApplyOnUi(GetActiveSession()?.Id),
                batchFetch: PriceBatchFetcher(api)).ConfigureAwait(true);
            // 2026-10-27 (ревью денег, К-6): плашка и пересчёт экрана — на UI-потоке (в повторе после 409 метод идёт с потока пула).
            await RunOnUiThreadAsync(() => AnnouncePriceChanges(outcome.Changes)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PRICE_SYNC skipped: {ex.GetType().Name}: {ex.Message}", "PAYMENT");
        }
    }

    /// <summary>2026-10-27 (К-6): выполняет действие при Dispose — снять «занято», если оплата вышла рано.</summary>
    private sealed class BusyReset : IDisposable
    {
        private Action? _action;

        public BusyReset(Action action) => _action = action;

        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }

    /// <summary>2026-10-27 (ревью денег, К-6): цены от сверки ложатся в чек на UI-потоке (там же правит чек кассир) и только если вкладка чека та же,
    /// что была в начале сверки. Раньше запись шла с фонового потока: удалённая кассиром строка «воскресала», а окно оплаты могло открыться для другого чека.</summary>
    private CartPriceSync.ApplyOnCartThread PriceApplyOnUi(string? sessionId) =>
        async apply =>
        {
            var applied = new List<ReceiptSnapshotCartEditor.LinePriceChange>();
            await RunOnUiThreadAsync(() =>
            {
                if (!string.Equals(GetActiveSession()?.Id, sessionId, StringComparison.Ordinal))
                {
                    PosLogger.Log("PRICE_SYNC: вкладка чека сменилась, пока сверялись цены — цены в чек не записаны.", "PAYMENT");
                    return;
                }

                applied = apply();
            }).ConfigureAwait(false);
            return applied;
        };

    /// <summary>Строки чека уже получили актуальную цену: пересчитать экран, показать плашку, положить цену в каталог кассы.
    /// 2026-10-27: вынесено из SyncPricesBeforePaymentAsync — тот же путь нужен после отказа сервера 409 price_changed.</summary>
    private void AnnouncePriceChanges(IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange> priceChanges)
    {
        if (priceChanges.Count == 0)
            return;

        SyncLinesAndTotals();
        var text = CartPriceSync.ToastText(priceChanges);
        // 2026-10-27 (приёмка 1.17.63, Д-6): текст ещё и ждёт открытия окна оплаты — там он стоит, пока кассир не закроет окно
        // (плашка гасла через 4 с, одновременно с открытием окна оплаты, и прочитать её не успевали).
        _priceChangeNotice = text;
        if (!MainStatusViewModel.TryShowInfoToast(text))
            CartMessage = text;

        // Каталог кассы тоже устарел для этих товаров — кладём в него свежую цену (иначе следующий скан снова даст старую).
        var changes = priceChanges.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                LocalProductRepository.Instance.UpdatePrices(changes.Select(c => (c.ProductId, c.NewPrice)));
                CatalogCacheService.NotifyCatalogChanged();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"PRICE_SYNC: цена в каталоге кассы не обновлена: {ex.Message}", "WARNING");
            }
        });
    }

    /// <summary>2026-10-27 (Б-03 сервера, PRICE_SYNC): сервер отказал в продаже — 409 price_changed (цена строки устарела). Цены строк берём из
    /// ответа сервера (price_mismatch → current); если их нет или ни одна строка не поменялась — запрашиваем у сервера карточки товаров
    /// (CartPriceSync). Возвращает изменённые строки (пусто — чек не изменился). Чек уже обновлён и показан: SyncLinesAndTotals + плашка.</summary>
    private async Task<IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange>> ApplyServerRejectedPricesAsync(
        IReadOnlyList<ServerPriceMismatch>? mismatches)
    {
        CartPriceSync.Invalidate(); // код-ревью (Ж-02): сервер отклонил цену (409) — кэш «сверено недавно» больше не верим
        var changes = new List<ReceiptSnapshotCartEditor.LinePriceChange>();
        try
        {
            var current = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mismatches ?? Array.Empty<ServerPriceMismatch>())
                if (!string.IsNullOrWhiteSpace(m.ProductId) && double.IsFinite(m.Current) && m.Current > 0)
                    current[m.ProductId.Trim()] = m.Current;
            if (current.Count > 0)
            {
                List<ReceiptSnapshotCartEditor.LinePriceChange>? fromReply = null;
                await RunOnUiThreadAsync(() => fromReply = ReceiptSnapshotCartEditor.ApplyCatalogPrices(_cart, current)).ConfigureAwait(false);
                if (fromReply is not null)
                    changes.AddRange(fromReply);
            }
            if (changes.Count == 0)
            {
                var api = PosApp.CatalogApi;
                CartPriceSync.Outcome? outcome = null;
                await _dispatcher.InvokeAsync(async () =>
                    outcome = await CartPriceSync.RefreshAsync(_cart, api is null ? null : api.ProductsDetailAsync, OfflineModeHelper.SellLocally,
                        applyOnCartThread: PriceApplyOnUi(GetActiveSession()?.Id),
                        budget: CartPriceSync.RetryBudget, force: true, batchFetch: PriceBatchFetcher(api)).ConfigureAwait(true)).ConfigureAwait(false); // 2026-11-01 (Ж-02): после отказа сервера цены берём с сервера, а не из кэша «сверено недавно»
                if (outcome is not null)
                    changes.AddRange(outcome.Changes);
            }

            if (changes.Count > 0)
                await RunOnUiThreadAsync(() => AnnouncePriceChanges(changes)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"PRICE_SYNC: цены после отказа сервера не обновлены: {ex.GetType().Name}: {ex.Message}", "PAYMENT");
        }

        return changes;
    }

    /// <summary>2026-11-13 (Н-1): учебная продажа. Окно оплаты настоящее (чтобы новичок увидел его таким, каким оно будет), но после «Оплатить» чек просто очищается.
    /// НЕ вызывается: сверка цен с сервером, проверка/открытие смены, проверка склада, служба оплаты (сервер и офлайн-очередь), печать, денежный ящик, история продаж,
    /// журнал убытка, баллы, обновление остатков каталога, событие PaymentCommitted. Клиенты (долг) в окне не подключены — способ «в долг» без клиента не проходит.</summary>
    /// <summary>2026-11-13 (Н-1): действия с настоящими данными (отложенные чеки, новый чек, оплата долга) в учебном режиме не выполняются — строка под чеком объясняет почему.</summary>
    private bool BlockedInTraining()
    {
        if (!TrainingMode.IsActive)
            return false;
        _dispatcher.Post(() => CartMessage = TrainingMode.BlockedText);
        return true;
    }

    /// <summary>2026-11-13 (Н-1): в учебный режим можно войти только с одним пустым чеком — настоящие товары в чеке учебная оплата стёрла бы.</summary>
    public bool CanEnterTraining => _sessions.Count <= 1 && Lines.Count == 0 && !IsBusy;

    /// <summary>2026-11-13 (Н-1): выход из учебного режима — учебные товары из чека убираются (без журнала удалений).</summary>
    public void ClearTrainingReceipt()
    {
        try
        {
            if (Lines.Count == 0)
                return;
            _cart.ResetForNewReceipt();
            _orderDiscountPercent = "";
            _orderDiscountSum = "";
            SyncLinesAndTotals();
            CartMessage = "";
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Учебный режим: чек не очищен при выходе: {ex.Message}", "TRAINING");
        }
    }

    private async Task TrainingPayAsync(string? preferredMethod)
    {
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(true);
        try
        {
            var totals = CartTotalsCalculator.Calculate(_cart.Root);
            // Флажок «Печатать чек» не трогаем (он запоминается в настройках кассира); печати в учебном режиме нет в любом случае.
            var checkoutVm = new CheckoutViewModel(totals, _orderDiscountPercent, _orderDiscountSum);
            if (preferredMethod == "transfer")
                checkoutVm.IsTransfer = true;
            checkoutVm.PriceChangeNotice = Tr.T(
                "Учебный режим: оплата не настоящая. Введите, сколько дал покупатель, и нажмите «Оплатить» (Enter).",
                "Окуу режими: төлөм чыныгы эмес. Сатып алуучу канча бергенин жазып, «Төлөө» (Enter) баскычын басыңыз.",
                "Training mode: the payment is not real. Enter how much the customer gave and press “Pay” (Enter).",
                "Eğitim modu: ödeme gerçek değil. Müşterinin verdiği tutarı girip «Öde»ye (Enter) basın.",
                "O'quv rejimi: to'lov haqiqiy emas. Xaridor qancha berganini kiriting va «To'lash» (Enter) tugmasini bosing.");
            checkoutVm.ScanSink = EnqueueBarcode;
            checkoutVm.HasRentableItems = false;
            var confirmed = await _windowService.ShowDialogAsync<CheckoutViewModel, bool?>(checkoutVm).ConfigureAwait(false);
            if (confirmed != true || !TrainingMode.IsActive)
            {
                PosLogger.Log("Учебный режим: оплата отменена.", "TRAINING");
                return;
            }

            var total = checkoutVm.EffectiveTotalDue;
            PosLogger.Log($"Учебный режим: учебная продажа на {total:0.00} ({_cart.LineCount} поз., способ {checkoutVm.PaymentMethod}) — никуда не записана.", "TRAINING");
            await RunOnUiThreadAsync(() =>
            {
                _cart.ResetForNewReceipt();
                _orderDiscountPercent = "";
                _orderDiscountSum = "";
                SyncLinesAndTotals();
                CartMessage = Tr.T(
                    $"Учебная продажа на {total:0.00} прошла. Деньги и товары не учтены — так же пройдёт настоящая продажа.",
                    $"{total:0.00} суммасындагы окуу сатуусу өттү. Акча жана товарлар эсепке алынган жок — чыныгы сатуу да ушундай өтөт.",
                    $"The training sale of {total:0.00} is done. Money and stock were not recorded — a real sale goes the same way.",
                    $"{total:0.00} tutarındaki eğitim satışı tamamlandı. Para ve stok kaydedilmedi — gerçek satış da böyle geçer.",
                    $"{total:0.00} summalik o'quv sotuvi o'tdi. Pul va mahsulotlar hisobga olinmadi — haqiqiy sotuv ham shunday o'tadi.");
                TrainingMode.NoteSaleDone();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Учебный режим: учебная оплата не прошла: {ex.GetType().Name}: {ex.Message}", "TRAINING");
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    /// <param name="priceRetry">2026-10-27: сколько раз подряд сервер отклонил чек (409 price_changed) и мы вернули кассира в окно оплаты.</param>
    /// <summary>2026-10-27 (Д-6): последнее сообщение «Цена изменилась…» — окно оплаты показывает его у себя (CheckoutViewModel.PriceChangeNotice).</summary>
    private string? _priceChangeNotice;

    // 2026-12-21 (страховка от петли отказов при оплате): итог серверной корзины после отказа «сумма на сервере другая» (см. ServerTotalHint); используется один раз.
    private ServerTotalHint? _serverTotalHint;

    private void RememberServerTotalHint(string? sessionId, double? serverTotal)
    {
        // 2026-12-21 (ревью денег): итог 0 — не подсказка (Н-3); вместе с итогом кассы запоминается отпечаток строк чека (Н-4).
        _serverTotalHint = serverTotal is { } st && double.IsFinite(st) && st > 0.005
            ? new ServerTotalHint(sessionId, st, CartTotalsCalculator.Calculate(_cart.Root).TotalDue, DateTime.UtcNow, ServerTotalHint.CartFingerprint(_cart.Root))
            : null;
    }

    /// <summary>Итог сервера для окна оплаты или null (подсказки нет, она устарела, чек другой или сумма и так совпадает с расчётом кассы).</summary>
    private double? TakeServerTotalHint(string? sessionId, double calcTotal)
    {
        var hint = _serverTotalHint;
        _serverTotalHint = null;
        // 2026-12-21 (ревью денег Н-1): без связи итог сервера сверить нечем — чек ляжет в очередь по расчёту кассы, окно должно показать его же.
        if (hint is null || OfflineModeHelper.SellLocally || _cart.IsLocalOffline)
            return null;
        return hint.ForDialog(sessionId, calcTotal, DateTime.UtcNow, ServerTotalHint.CartFingerprint(_cart.Root));
    }

    /// <summary>Плашка в окне оплаты: сервер насчитал другую сумму, чем касса (акция, бонусы, округление на сервере) — видны обе.
    /// 2026-12-22 (аудит №2, Д-2): кассиру — без слова «сервер», деньги — через MoneyText (как во всей кассе).</summary>
    public static string ServerTotalNotice(double calcTotal, double serverTotal)
    {
        var pay = MoneyText.Som(serverTotal);
        var cart = MoneyText.Som(calcTotal);
        // 2026-12-24 (аудит №8, п. 3): плашка — одна короткая строка (на 1024×600 было 3–4 строки над кнопками оплаты).
        return Tr.T(
            $"К оплате {pay} (в чеке {cart}) — акция или округление.",
            $"Төлөөгө {pay} (чекте {cart}) — акция же тегеректөө.",
            $"To pay {pay} (receipt {cart}) — promotion or rounding.",
            $"Ödenecek {pay} (fişte {cart}) — kampanya veya yuvarlama.",
            $"To'lovga {pay} (chekda {cart}) — aksiya yoki yaxlitlash.");
    }

    private async Task PayCoreAsync(int priceRetry = 0)
    {
        if (priceRetry == 0)
            _priceChangeNotice = null;
        // Способ оплаты от кнопок «Наличные»/«Безнал» раскладки (2026-09-28) — одноразовый:
        // забираем сразу, чтобы следующее обычное «Оплатить» открылось как всегда.
        var preferredMethod = PreferredPaymentMethod;
        PreferredPaymentMethod = null;

        if (Lines.Count == 0)
            return;

        // 2026-11-13 (Н-1): учебный режим — отдельный путь без сервера, смены, склада, очереди и журналов (ни одна строка ниже не выполняется).
        if (TrainingMode.IsActive)
        {
            await TrainingPayAsync(preferredMethod).ConfigureAwait(false);
            return;
        }

        // 2026-10-27 (ревью денег, К-6): «занято» ДО сверки цен (она идёт до 2 с): за это время кассир не должен нажать «+», удалить строку или
        // переключить вкладку — чек под ногами у оплаты не меняется. Снимается в finally основной оплаты ниже, а при раннем выходе (или сбое
        // до неё) — этим защитником, чтобы касса не осталась «занятой» навсегда.
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(true);
        using var busyGuard = new BusyReset(() => _dispatcher.Post(() => IsBusy = false));

        // 2026-10-27, жалоба «на складе 195, а касса продаёт за 205»: цены обычных строк — с сервера, до акций и итога окна оплаты.
        // Нет связи / сервер молчит больше 2 с — оплата идёт как раньше (см. CartPriceSync).
        await SyncPricesBeforePaymentAsync().ConfigureAwait(true);

        // 2026-09-28, денежный баг продажи №1136: акции товаров NurCRM — по последнему каталогу,
        // ДО того как посчитан итог окна оплаты (строка могла попасть в чек раньше, чем касса
        // узнала об акции). Иначе окно показало бы полную цену, а сервер провёл бы со скидкой.
        var promotionsRefreshed = false;
        await RunOnUiThreadAsync(() =>
        {
            if (!ReceiptSnapshotCartEditor.RefreshPromotionRules(_cart))
                return;
            promotionsRefreshed = true;
            SyncLinesAndTotals();
        }).ConfigureAwait(true);
        if (promotionsRefreshed)
            PosLogger.Log("PAY: акции товаров в чеке обновлены по каталогу перед оплатой.", "PAYMENT");

        // 2026-09-21, живой баг владельца: чек из одной «Доп. услуги» типа «Расход» (без единого
        // товара) реально уходит в минус, но экран показывал «Итог: 0.00» как бесплатную продажу —
        // после клика «Оплатить» сервер отвечал «Внутренняя ошибка сервера (500)» на нонсенсной для
        // него отрицательной продаже. Ловим это здесь, ДО похода на сервер, с понятным сообщением
        // вместо непонятной серверной ошибки (см. CartTotalsCalculator.RawTotal).
        var precheckTotals = CartTotalsCalculator.Calculate(_cart.Root);
        // 2026-12-05 (строгий режим сервера): «Расход» / Trade-in уходят скидкой на чек — ровно 0 тоже не отправить (раньше такой чек шёл на сервер и отклонялся пустой продажей).
        if (!OfflineModeHelper.UseLocalOperations && ExpenseLines.Has(_cart.Root) && precheckTotals.RawTotalMoney is >= -0.005m and < 0.005m)
        {
            CartMessage = ExpenseLines.UnpayableText();
            return;
        }

        if (precheckTotals.RawTotalMoney < -0.005m)
        {
            CartMessage = Tr.T(
                "Итог чека отрицательный из-за «Расхода» — добавьте товар или уменьшите сумму расхода.",
                "«Чыгаша» себебинен чектин жыйынтыгы терс болуп калды — товар кошуңуз же чыгаша суммасын азайтыңыз.",
                "The receipt total is negative because of an “Expense” line — add a product or reduce the expense amount.",
                "«Gider» satırı yüzünden fiş toplamı negatif — bir ürün ekleyin veya gider tutarını azaltın.",
                "Chek summasi «Xarajat» sababli manfiy — mahsulot qo'shing yoki xarajat summasini kamaytiring.");
            return;
        }

        PosLogger.Log("PAY start", "PAYMENT");

        // 2026-09-26, лог магазина: после ответа «Смена не открыта» касса сбрасывала смену, но
        // следующее «Оплатить» снова шло без смены — и так раз за разом, пока кассир сам не
        // нажмёт «Открыть смену» или не отсканирует новый товар. Теперь без смены оплата сначала
        // сверяется с сервером и при необходимости предлагает открыть смену.
        if (EnsureShiftBeforePayment is { } ensureShift && !await ensureShift().ConfigureAwait(true))
        {
            PosLogger.Log("PAY aborted: shift not open", "PAYMENT");
            return;
        }

        // 2026-12-26 (аудит кассы, п.4): запрет по часам мог начаться после добавления товара, 18+ — не подтверждён в этом чеке.
        if (ConfirmRestrictionsBeforePayment is { } confirmRestrictions && !await confirmRestrictions().ConfigureAwait(true))
        {
            PosLogger.Log("PAY aborted: sale restriction", "PAYMENT");
            return;
        }

        // 2026-12-10: купон чека проверяется заново до оплаты (срок, остаток, клиент, минимум); не прошёл — снят из чека и оплата остановлена.
        string? couponStop = null;
        var couponSessionId = GetActiveSession()?.Id;
        if (_appliedCoupons.Count > 0)
            await Task.Run(CouponUseJournal.Default.Warm).ConfigureAwait(true); // 2026-12-11 (аудит 11.12, п. 9): журнал купонов читается вне UI-потока, проверка ниже берёт его из памяти
        await RunOnUiThreadAsync(() => couponStop = PrepareCouponForPayment(couponSessionId)).ConfigureAwait(true);
        if (couponStop is not null)
        {
            PosLogger.Log("PAY aborted: coupon no longer valid", "PAYMENT");
            CartMessage = couponStop;
            return;
        }

        // Захватываем ID сессии ДО сетевого запроса оплаты: пока он в полёте (может занять
        // секунду и больше), UI-поток свободен, и кассир вполне может успеть переключиться на
        // другую вкладку чека (обычное дело — параллельно обслуживает другого покупателя).
        // Если определять "какую вкладку только что оплатили" уже ПОСЛЕ ответа сервера через
        // "текущая активная сессия", можно по ошибке удалить не оплаченный, а тот чек, на
        // который кассир успел переключиться, — включая чужие ещё не оплаченные товары.
        _paidSessionId = GetActiveSession()?.Id;
        _paidSessionPreviousId = _previousSessionId;
        // 2026-10-04: клиент, выбранный в этом чеке сканом QR клиента NurCRM, и сам чек — чтобы
        // после оплаты снять клиента именно с него (_paidSessionId обнуляется позже).
        var receiptClient = GetActiveSession()?.Client;
        var paidSessionId = _paidSessionId;

        await RunOnUiThreadAsync(() =>
        {
            IsBusy = true;
            // 2026-10-26: новая оплата — итог прошлой на экране покупателя больше не нужен, а его отложенный сброс не должен задеть эту.
            ForgetPaymentOnCustomerDisplay();
            _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Processing, Tr.T("Идёт оплата...", "Төлөм жүрүп жатат...", "Processing payment...", "Ödeme işleniyor...", "To'lov amalga oshirilmoqda..."));
        }).ConfigureAwait(false);

        var paymentStatusActive = false;
        try
        {
            if (_checkoutUiFlow != null)
            {
                PosLogger.Log("PAY prepare checkout (stock check)", "PAYMENT");
                var prepared = await _checkoutUiFlow.PrepareCheckoutAsync().ConfigureAwait(false);
                if (!prepared)
                {
                    PosLogger.Log("PAY aborted: stock blocked", "PAYMENT");
                    await RunOnUiThreadAsync(() =>
                        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle)).ConfigureAwait(false);
                    return;
                }
            }

            // 2026-11-12 (ХМ8): клиент чека (QR) — прораб: опт по всем строкам ДО подсчёта итога окна оплаты, иначе окно и сервер разошлись бы в цене.
            if (receiptClient != null)
            {
                var repriceReceiptClient = false;
                await RunOnUiThreadAsync(() => repriceReceiptClient = ForemanRepriceNeeded(receiptClient)).ConfigureAwait(false);
                if (repriceReceiptClient)
                    await ApplyClientPricesAsync(receiptClient).ConfigureAwait(false); // 2026-11-13: уровень цен сервера / локальная отметка (только с правом на цену)
            }

            var totals = CartTotalsCalculator.Calculate(_cart.Root);
            PosLogger.Log(
                $"PAY dialog open: lines={_cart.LineCount}, total={totals.TotalDue:0.00}",
                "PAYMENT");
            var serverTotalForDialog = TakeServerTotalHint(paidSessionId, totals.TotalDue); // 2026-12-21: после отказа «сумма на сервере другая» — итог сервера

            // Диалог оплаты всегда открывается через AvaloniaWindowService на UI-потоке.
            var checkoutVm = new CheckoutViewModel(totals, _orderDiscountPercent, _orderDiscountSum, _clientsApi, _customerDisplay);
            if (preferredMethod == "transfer")
                checkoutVm.IsTransfer = true;
            checkoutVm.PriceChangeNotice = _priceChangeNotice ?? ""; // 2026-10-27 (Д-6)
            // 2026-11-13 (находка проверяющего п. 4): скидка на чек вводится в этом окне — проверка «ниже закупки» идёт при каждом её изменении, до приёма денег (QR/карта).
            // Право выдали на сайте при открытом чеке — окно один раз перечитывает профиль и проверяет заново. Блок после окна (ниже) остаётся страховкой.
            checkoutVm.BelowCostRecheck = BelowCostGuard.RecheckProfileAsync;
            checkoutVm.BelowCostCheck = discountAndPoints =>
                CanSellBelowCost || FindBelowCostHits(discountAndPoints) is not { Count: > 0 } hits ? null : BelowCostGuard.BlockedText(hits);
            checkoutVm.ScanSink = EnqueueBarcode; // 2026-10-27 (Д-7): скан во время оплаты — в очередь, оплата удержана (_scanGate.Hold)
            if (receiptClient != null)
                checkoutVm.PreselectClient(receiptClient);
            if (serverTotalForDialog is { } serverTotalToUse)
            {
                // 2026-12-21 (страховка от петли отказов): итог окна — итог сервера, а не новый пересчёт кассы; кассир видит обе суммы до подтверждения, сумма не меняется тихо.
                // 2026-12-21 (ревью денег Н-2): после клиента чека; плашка видна, только пока окно действительно по сумме сервера (CheckoutViewModel.ServerTotalNotice).
                checkoutVm.ServerTotalNotice = ServerTotalNotice(totals.TotalDue, serverTotalToUse);
                checkoutVm.UseServerTotal(serverTotalToUse);
                PosLogger.Log($"PAY dialog: итог сервера {serverTotalToUse:0.00} вместо расчёта кассы {totals.TotalDue:0.00} (после отказа «сумма чека на сервере другая»).", "PAYMENT");
            }
            // 2026-11-12 (ХМ8): клиент-прораб выбран уже В окне оплаты — окно закрывается, чек пересчитывается по опту и окно открывается снова (см. ниже).
            checkoutVm.ForemanRepriceCheck = ForemanRepriceNeeded;
            // 2026-10-02: после «Оформить как прокат» в чеке только строка проката — кнопку больше не показываем.
            checkoutVm.HasRentableItems = CartDisplayHelper.EnumerateItems(_cart.Root).Any(it => !CartDisplayHelper.IsCustomLine(it));
            await RunOnUiThreadAsync(() => AttachCheckoutDisplay(checkoutVm)).ConfigureAwait(false); // 2026-10-27 (В-2)
            var confirmed = await _windowService
                .ShowDialogAsync<CheckoutViewModel, bool?>(checkoutVm)
                .ConfigureAwait(false);

            if (confirmed != true && checkoutVm.ForemanClient is { } foremanClient)
            {
                PosLogger.Log($"PAY: выбран клиент-прораб {foremanClient.Id} — чек пересчитан по опту, окно оплаты открывается снова.", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true);
                    var session = GetActiveSession();
                    if (session != null)
                        session.Client = foremanClient;
                }).ConfigureAwait(false);
                await ApplyClientPricesAsync(foremanClient).ConfigureAwait(false); // 2026-11-13: уровень цен сервера / локальная отметка (только с правом на цену)
                PreferredPaymentMethod = preferredMethod;
                await PayCoreAsync(priceRetry).ConfigureAwait(false);
                return;
            }

            if (confirmed != true && checkoutVm.RentalRequested)
            {
                PosLogger.Log("PAY: кассир выбрал «Оформить как прокат».", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2)
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                }).ConfigureAwait(false);
                var clientId = checkoutVm.ClientId;
                var clientName = checkoutVm.HasSelectedClient ? checkoutVm.SelectedClientName : null;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300).ConfigureAwait(false);   // окно оплаты закрылось, IsBusy снят
                    await _dispatcher.InvokeAsync(() => ConvertCartToRentalAsync(clientId, clientName)).ConfigureAwait(false);
                });
                return;
            }

            if (confirmed != true)
            {
                PosLogger.Log("PAY canceled by cashier", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2)
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                }).ConfigureAwait(false);
                // 2026-11-06 (аудит №5, Л4-09): прокат из чека уже оформлен на сервере (вещи списаны, залог принят), а оплату отменили — предлагаем отменить прокат, а не оставлять его висеть.
                // 2026-11-06 (аудит Этапа 2, С-2): прокат привязан к чеку — спрашиваем только про тот чек, который оплачивали.
                await OfferCancelUnpaidRentalAsync(paidSessionId).ConfigureAwait(false);
                return;
            }

            // 2026-12-10 (аудит 10.12, дыра 6): скидка/баллы, изменённые в окне оплаты, при серверном купоне сервер отбросил бы молча — купон снимается, дальше скидка окна идёт как ручная.
            await RunOnUiThreadAsync(() => DropServerCouponIfDiscountEdited(checkoutVm)).ConfigureAwait(false);

            var cashReceived = checkoutVm.CashReceivedForApi;
            // 2026-11-21 («Базар», модуль currencies): наличные приняты в валюте — в снимок чека (fx_payment), оттуда в payment.payments[] тела продажи и в офлайн-очередь; сомы — поле убирается.
            await RunOnUiThreadAsync(() => ReceiptSnapshotCartEditor.SetFxPayment(_cart, checkoutVm.FxPaymentForApi)).ConfigureAwait(false);

            PosLogger.Log(
                // 2026-09-28: итог окна оплаты в журнале — по нему кассир взял деньги (см. продажу №1136).
                $"PAY API checkout: method={checkoutVm.PaymentMethod}, window_total={checkoutVm.EffectiveTotalDue:0.00}, cash={cashReceived}, print={checkoutVm.IsPrintReceiptEnabled}, " +
                $"consultant={checkoutVm.ConsultantIdForApi ?? "-"}",
                "PAYMENT");

            // 2026-11-13 (сервер bc1112): скидка (на строку или на чек из окна оплаты) увела цену ниже закупочной, а права «Продажа ниже закупки» (can_sell_below_cost) нет —
            // продажу НЕ отправляем: сервер откажет, а офлайн-очередь взяла бы деньги за чек, который потом не проведут. Закупочной цены нет — строка не проверяется.
            var belowCostNoRight = !CanSellBelowCost;
            if (belowCostNoRight)
            {
                IReadOnlyList<BelowCostHit>? belowCostHits = null;
                var belowCostDiscount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
                await RunOnUiThreadAsync(() => belowCostHits = FindBelowCostHits(belowCostDiscount)).ConfigureAwait(false);
                // 2026-12-03 (оплата не ждёт сервер): профиль (до 6 с при медленном сервере) перечитываем ТОЛЬКО если строки ниже закупки найдены — у кассира без права и без скидки оплата не ждёт.
                // 2026-11-13: перед отказом — перечитать профиль (право могли выдать на сайте).
                if (belowCostHits is { Count: > 0 })
                {
                    // 2026-12-05 (ТЗ «оплата на плохой связи», п. 6): профиль не ответил за 1,5 с — отказываем по правам, что есть (запрос доработает сам; повторная «Оплатить» увидит новое право).
                    await Task.WhenAny(BelowCostGuard.RecheckProfileAsync(), Task.Delay(BelowCostRecheckWait)).ConfigureAwait(false);
                    belowCostNoRight = !CanSellBelowCost;
                }
                if (belowCostNoRight && belowCostHits is { Count: > 0 })
                {
                    PosLogger.Log($"PAY aborted: цена со скидкой ниже закупки по {belowCostHits.Count} поз., права can_sell_below_cost нет.", "WARNING");
                    var belowCostText = BelowCostGuard.BlockedText(belowCostHits);
                    await RunOnUiThreadAsync(() =>
                    {
                        ClearCheckoutDisplay(push: true);
                        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                        _prompts.ShowWarning(belowCostText);
                    }).ConfigureAwait(false);
                    return;
                }
            }

            // 2026-11-01 (К-08, code-review): состояние ожидания ЭТОЙ оплаты — окно «Проводим оплату…» берёт из него текст про медленный сервер.
            var paymentWait = new PaymentWaitState();
            // 2026-12-24 (аудит кассы №9, У-1/Б-3): окно «Проводим оплату…» (и экран покупателя) — сумма окна оплаты (скидка окна, баллы, подтверждённая сумма сервера),
            // а не расчёт кассы до окна (totals.TotalDue): кассир подтвердил «Да, взять 1 260» — и на экране 1 260. Так во всех повторных показах ниже.
            if (_checkoutUiFlow != null)
            {
                await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                paymentStatusActive = true;
            }

            // 2026-10-15: убыточные строки — снимком ДО оплаты и на UI-потоке: после CheckoutAsync корзина
            // уже новая (скидка на чек потеряна), а мы — на потоке пула. Скидка на чек — из окна оплаты.
            List<LossSaleLine>? lossLines = null;
            var lossOrderDiscount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
            await RunOnUiThreadAsync(() => lossLines = CaptureLossLines(lossOrderDiscount)).ConfigureAwait(false);

            var payRequest = new PosCheckoutRequest
            {
                PaymentMethod = checkoutVm.PaymentMethod,
                CashReceived = cashReceived,
                PrintReceipt = checkoutVm.IsPrintReceiptEnabled,
                OrderDiscountBody = checkoutVm.PendingOrderDiscountBody,
                ClientId = checkoutVm.ClientId,
                NonCashReceived = checkoutVm.NonCashReceivedForApi,
                ConsultantId = checkoutVm.ConsultantIdForApi,
                ConsultantCommissionEnabled = checkoutVm.ConsultantCommissionEnabledForApi,
                ConsultantCommissionPercent = checkoutVm.ConsultantCommissionPercentForApi,
                ConsultantName = checkoutVm.ConsultantNameForReceipt,
                ClientObjectId = checkoutVm.ClientObjectIdForApi, // 2026-11-14: объект прораба (хозмаг)
                // 2026-09-28, продажа №1136: сумма, которую кассир видел и взял, — с ней сервис
                // оплаты сверяет итог запроса/серверной корзины перед отправкой.
                ExpectedTotal = checkoutVm.EffectiveTotalDue,
                DebtSchedule = checkoutVm.DebtScheduleForApi,
                // 2026-10-20, владелец (долг Д5): клиент — в чек продажи «в долг» (имя и телефон маской).
                ClientNameForReceipt = checkoutVm.IsDebtMode ? checkoutVm.SelectedClient?.Name : null,
                ClientPhoneForReceipt = checkoutVm.IsDebtMode ? checkoutVm.SelectedClient?.Phone : null,
                Wait = paymentWait,
                // 2026-12-03 (владелец: «оплата моментальная, отправка в фоне»): чек оформляется сразу, на сервер уходит в фоне.
                BackgroundSend = CanSendInBackground(UserPreferences.Instance.LoyaltyEnabled, checkoutVm.ClientId, checkoutVm.PointsRedeemed),
            };
            var result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);

            // 2026-10-30 (приёмка 1.17.66, «Важно» 1): сервер отвечает 429 дольше срока оплаты — он ЖИВ, но занят (автономный режим не включался). Кассир выбирает:
            // «Повторить» или «Отложить в очередь» (только наличные/безнал; чек уйдёт тем же ключом, дубля не будет). Ключ повтора сохранён сервисом оплаты.
            for (var busyRound = 0; !result.IsSuccess && result.ServerBusy && busyRound < 5; busyRound++)
            {
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }

                // Esc/закрытие окна = «Повторить» (безопасно: тот же ключ); в очередь чек уходит только явной кнопкой. Без очереди: «Повторить» / «Отмена».
                var retryText = Tr.T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish");
                var busyAnswer = await _prompts.ConfirmAsync(result.ErrorMessage ?? "",
                    result.CanDeferToQueue ? Tr.T("Отложить в очередь", "Кезекке коюу", "Defer to queue", "Kuyruğa al", "Navbatga qo'yish") : retryText,
                    result.CanDeferToQueue ? retryText : Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                var retryNow = result.CanDeferToQueue ? !busyAnswer : busyAnswer;
                if (!retryNow && !result.CanDeferToQueue)
                {
                    PosLogger.Log("PAY: кассир отказался повторять оплату после «Сервер занят» (способ без очереди).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }

                    result = PosCheckoutResult.Failed(Tr.T("Оплата не проведена: сервер был занят. Чек остался в кассе — повторите оплату позже.",
                        "Төлөм өткөрүлгөн жок: сервер бош эмес болчу. Чек кассада калды — төлөмдү кийинчерээк кайталаңыз.",
                        "The payment was not made: the server was busy. The receipt is kept in the till — retry the payment later.",
                        "Ödeme yapılmadı: sunucu meşguldü. Fiş kasada kaldı — ödemeyi daha sonra tekrar deneyin.",
                        "To'lov o'tkazilmadi: server band edi. Chek kassada qoldi — to'lovni keyinroq qaytaring."));
                    break;
                }

                if (!retryNow)
                {
                    payRequest.DeferToQueue = true;
                    PosLogger.Log("PAY: кассир выбрал «Отложить в очередь» после «Сервер занят».", "PAYMENT");
                }

                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                    paymentStatusActive = true;
                }

                result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
            }

            // 2026-10-29: «в долг» без связи, лимит клиента неизвестен или данные старые — касса спрашивает кассира; согласился — оплата повторяется с подтверждением
            // (сервис оплаты сам не оформит такую продажу без него). Корзина после отказа восстановлена сервисом оплаты.
            if (!result.IsSuccess && result.OfflineDebtConfirmRequired)
            {
                var question = result.ErrorMessage ?? "";
                var accepted = await _prompts.ConfirmAsync(question,
                    Tr.T("Оформить в долг", "Карызга жазуу", "Record on credit", "Veresiye kaydet", "Qarzga rasmiylashtirish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (accepted)
                {
                    payRequest.OfflineDebtConfirmed = true;
                    PosLogger.Log("PAY: кассир подтвердил «в долг» без связи при неполной проверке клиента.", "PAYMENT");
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
                else
                {
                    PosLogger.Log("PAY: кассир отказался от «в долг» без связи при неполной проверке клиента.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Продажа «в долг» без связи отменена. Чек сохранён — выберите другой способ оплаты или повторите позже.",
                        "Байланышсыз «карызга» сатуу жокко чыгарылды. Чек сакталды — башка төлөм ыкмасын тандаңыз же кийинчерээк кайталаңыз.",
                        "The credit sale without a connection was canceled. The receipt is kept — choose another payment method or try again later.",
                        "Bağlantısız veresiye satış iptal edildi. Fiş kayıtlı — başka bir ödeme yöntemi seçin veya daha sonra tekrar deneyin.",
                        "Aloqasiz «qarzga» sotuv bekor qilindi. Chek saqlandi — boshqa to'lov usulini tanlang yoki keyinroq qayta urinib ko'ring."));
                }
            }

            // 2026-11-14 (ответ Умара 13.11 вечер): клиент превысил лимит долга (409 credit_limit_exceeded). Владелец/админ может провести продажу с override_credit_limit — спрашиваем;
            // кассир видит текст ошибки (ниже). Согласие касается только этой оплаты.
            if (!result.IsSuccess && result.CreditLimitExceeded && EmployeeAccessGate.CurrentUserIsOwnerOrAdmin())
            {
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                var allowOver = await _prompts.ConfirmAsync(result.ErrorMessage ?? "",
                    Tr.T("Провести с превышением", "Ашыруу менен өткөрүү", "Record over the limit", "Limiti aşarak kaydet", "Limitdan oshirib o'tkazish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (allowOver)
                {
                    payRequest.OverrideCreditLimit = true;
                    PosLogger.Log("PAY: владелец/админ подтвердил продажу в долг сверх лимита клиента (override_credit_limit).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
                else
                {
                    PosLogger.Log("PAY: владелец отказался проводить продажу сверх лимита долга.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Продажа «в долг» не проведена: превышен лимит долга клиента. Чек сохранён — выберите другой способ оплаты или уменьшите долг.",
                        "«Карызга» сатуу өткөрүлгөн жок: кардардын карыз лимити ашты. Чек сакталды — башка төлөм ыкмасын тандаңыз же карызды азайтыңыз.",
                        "The credit sale was not recorded: the client's debt limit is exceeded. The receipt is kept — choose another payment method or reduce the debt.",
                        "Veresiye satış kaydedilmedi: müşterinin borç limiti aşıldı. Fiş saklandı — başka bir ödeme yöntemi seçin veya borcu azaltın.",
                        "«Qarzga» sotuv o'tkazilmadi: mijozning qarz limiti oshdi. Chek saqlandi — boshqa to'lov usulini tanlang yoki qarzni kamaytiring."));
                }
            }

            // 2026-12-23 (решение владельца): сервер отказал 400 insufficient_stock — продажа НЕ создана. Владелец/админ подтверждает «Продать в минус»,
            // кассир — «Продать по PIN владельца» (тот же PIN, что у старого чека и просрочки). Повтор той же оплаты с allow_negative_stock: true ТЕМ ЖЕ ключом (2026-12-23, ответ бэкенда #0019a: отказ ключ не занимает, флаг в отпечаток ключа не входит).
            // Один раз за оплату; согласие касается только этого чека. Кто, какие товары и нехватка — в журнал «Некорректные чеки» после успешной продажи.
            // 2026-12-23 (ответ бэкенда #0019a): онлайн-оплата больше не шлёт allow_negative_stock заранее (флаг снимает и запреты просрочки/резерва). Настройка «Продавать без остатка»
            // ВКЛЮЧЕНА — как раньше, без вопроса: тот же чек сразу повторяется с флагом (окно «Оплата…» не закрывается, в журнал «Некорректные чеки» не пишется — так было и до правки).
            // 2026-12-24 (аудит №8, п. 2): флаг снимает и запреты просрочки/резерва, а сервер мог вернуть только insufficient_stock — автоповтор лишь когда эти запреты
            // в магазине не включены (NegativeStockPolicy.AutoRetryFlagAllowed, как у хвоста пачки). Иначе — явное решение ниже (владелец/админ или PIN).
            // 2026-12-24 (аудит кассы №11, п. 5, О-2): решение о повторе — одно место (CheckoutRetryPolicy, там же порядок всех путей); условия прежние.
            var stockRetry = CheckoutRetryPolicy.Decide(result, payRequest.AllowNegativeStock);
            if (stockRetry == CheckoutRetryAction.AutoRetryIntoMinus)
            {
                payRequest.AllowNegativeStock = true;
                PosLogger.Log($"PAY: сервер отказал insufficient_stock, «Продавать без остатка» включена — повтор с allow_negative_stock. Нехватка: {(string.IsNullOrEmpty(result.InsufficientStockNote) ? "список не пришёл" : result.InsufficientStockNote)}.", "PAYMENT");
                result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                // флаг уже ушёл — второго автоповтора нет. 2026-12-25 (negative_sale_pin): сервер не принял флаг без PIN (pin_required) — один раз окно PIN, дальше повторов нет.
                stockRetry = CheckoutRetryPolicy.AfterAutoRetry(result);
            }
            if (stockRetry == CheckoutRetryAction.AskSaleIntoMinus)
            {
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                var shortage = result.InsufficientStockNote;
                // 2026-12-24 (аудит кассы №9, Б-1): флаг allow_negative_stock снимает и запреты продажи просрочки/резерва — если они в магазине включены (или ещё не прочитаны),
                // в вопросе об этом сказано прямо (раньше PIN молча продавал и просрочку, а в вопросе было только «остаток станет отрицательным»).
                var liftsStockBans = !NegativeStockPolicy.FlagAllowedByStockPolicies("продажа в минус по подтверждению", log: false);
                if (liftsStockBans)
                    PosLogger.Log("PAY: продажа в минус — флаг снимет и запрет просрочки/резерва магазина; кассир и подтверждающий предупреждены в вопросе.", "PAYMENT");
                var approver = await ConfirmSaleIntoMinusCoreAsync(result.ErrorMessage, liftsStockBans).ConfigureAwait(false);
                if (approver is not null)
                {
                    payRequest.AllowNegativeStock = true;
                    PosLogger.Log($"PAY: продажа в минус после insufficient_stock подтверждена ({approver}), кассир {CashierForJournal()}. Нехватка: {(string.IsNullOrEmpty(shortage) ? "список не пришёл" : shortage)}.", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }
                    var hadPinToken = !string.IsNullOrEmpty(OwnerPinConfirm.Current); // 2026-12-25 (аудит кассы №16, п. 6): для журнала, если сервер снова потребует PIN
                    try
                    {
                        result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                    }
                    finally
                    {
                        OwnerPinConfirm.Clear(); // 2026-12-23 (#0019a): токен PIN не одноразовый (5 мин) — забываем сразу после повтора этого чека
                    }
                    result = PinAcceptedButRefusedAgain(result, approver, hadPinToken); // 2026-12-25 (аудит кассы №16, п. 6)
                    if (result.IsSuccess)
                        _pendingInsufficientStockNotes.Add(SaleIntoMinusJournalNote(approver, shortage));
                }
                else
                {
                    OwnerPinConfirm.Clear();
                    PosLogger.Log("PAY: продажа в минус после insufficient_stock не подтверждена — чек остался в кассе.", "PAYMENT");
                    result = PosCheckoutResult.Failed(SaleIntoMinusCancelledText(checkoutVm.PaymentMethod)); // 2026-12-24 (аудит №9, Ф-2): безнал — «верните деньги»
                }
            }

            // 2026-12-16 (аудит 16.12, дыра 3): сервер отказал «смена не открыта» — продажа НЕ создана. Раньше: ошибка → снова «Оплатить» → открыть смену → платить заново.
            // Теперь одна кнопка: открываем смену тем же путём, что и перед оплатой (EnsureShiftBeforePayment — сверка с сервером, окно «Открыть смену» с начальной суммой),
            // и повторяем ТУ ЖЕ оплату тем же запросом (сумма и способ те же). Дубля нет: отказ по существу ничего не создаёт, а тело с новой сменой — новый ключ идемпотентности.
            // Один раз за оплату. Не открылась смена или кассир отказался — чек остаётся в корзине, дальше обычное сообщение об ошибке.
            // 2026-12-17: отказ shift_closed с data.last_shift (сервер прислал, когда и почему закрыта смена) — это тоже «смена не открыта», даже если текст отказа непонятен по словам.
            if (!result.IsSuccess && (LooksLikeShiftNotOpenError(result.ErrorMessage) || result.LastShift is not null) && EnsureShiftBeforePayment is { } openShiftAndRetry)
            {
                PosLogger.Log("PAY: сервер отказал «смена не открыта» — предложено открыть смену и провести этот же чек.", "PAYMENT");
                ShiftDesyncDetected?.Invoke(this, EventArgs.Empty); // касса приводит локальную смену в соответствие серверу (откроется заново ниже)
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                // 2026-12-17 (ответ Умара 16–17.12): «Смена закрыта в ЧЧ:ММ (местное время) — автоматически в полночь / через 24 ч / вручную / сотрудник удалён». Нет данных — текст как раньше.
                var shiftNote = ShiftRefusal.ClosedNote(result.LastShift);
                var openAndPay = await _prompts.ConfirmAsync(
                    (shiftNote is null ? "" : shiftNote + " ") +
                    Tr.T("Смена не открыта на сервере — продажа НЕ проведена, чек остался в кассе. Открыть смену и провести этот чек?",
                        "Смена серверде ачык эмес — сатуу ӨТКӨРҮЛГӨН ЖОК, чек кассада калды. Сменаны ачып, ушул чекти өткөрөлүбү?",
                        "The shift is not open on the server — the sale was NOT recorded, the receipt is kept in the till. Open the shift and record this receipt?",
                        "Vardiya sunucuda açık değil — satış KAYDEDİLMEDİ, fiş kasada kaldı. Vardiyayı açıp bu fişi işleyelim mi?",
                        "Smena serverda ochiq emas — sotuv O'TKAZILMADI, chek kassada qoldi. Smenani ochib, shu chekni o'tkazamizmi?"),
                    Tr.T("Открыть смену и провести этот чек", "Сменаны ачып, ушул чекти өткөрүү", "Open shift and record this receipt", "Vardiyayı aç ve bu fişi işle", "Smenani ochib, shu chekni o'tkazish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (!openAndPay)
                {
                    PosLogger.Log("PAY: кассир отказался открывать смену — чек остался в корзине.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Оплата не проведена: нет открытой смены. Чек остался в кассе — откройте смену и оплатите ещё раз.",
                        "Төлөм өткөрүлгөн жок: ачык смена жок. Чек кассада калды — сменаны ачып, кайра төлөңүз.",
                        "The payment was not made: there is no open shift. The receipt is kept in the till — open the shift and pay again.",
                        "Ödeme yapılmadı: açık vardiya yok. Fiş kasada kaldı — vardiyayı açıp tekrar ödeyin.",
                        "To'lov o'tkazilmadi: ochiq smena yo'q. Chek kassada qoldi — smenani ochib, qayta to'lang."));
                    await ReopenProcessingForResultAsync(checkoutVm.EffectiveTotalDue, paymentWait).ConfigureAwait(false);
                    paymentStatusActive = _checkoutUiFlow != null;
                }
                else if (!await openShiftAndRetry().ConfigureAwait(false))
                {
                    PosLogger.Log("PAY: смену открыть не удалось — оплата не повторена, чек остался в корзине.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Смену открыть не удалось — оплата не проведена. Чек остался в кассе: проверьте связь, откройте смену и оплатите ещё раз.",
                        "Сменаны ачуу мүмкүн болгон жок — төлөм өткөрүлгөн жок. Чек кассада калды: байланышты текшерип, сменаны ачып, кайра төлөңүз.",
                        "The shift could not be opened — the payment was not made. The receipt is kept in the till: check the connection, open the shift and pay again.",
                        "Vardiya açılamadı — ödeme yapılmadı. Fiş kasada kaldı: bağlantıyı kontrol edin, vardiyayı açıp tekrar ödeyin.",
                        "Smenani ochib bo'lmadi — to'lov o'tkazilmadi. Chek kassada qoldi: aloqani tekshiring, smenani ochib, qayta to'lang."));
                    await ReopenProcessingForResultAsync(checkoutVm.EffectiveTotalDue, paymentWait).ConfigureAwait(false);
                    paymentStatusActive = _checkoutUiFlow != null;
                }
                else
                {
                    PosLogger.Log("PAY: смена открыта — повтор оплаты того же чека (та же сумма и способ).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(checkoutVm.EffectiveTotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
            }

            if (!result.IsSuccess)
            {
                var error = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? PaymentErrorMessages.GenericFailure
                    : result.ErrorMessage;
                // 2026-10-27 (Б-03 сервера, PRICE_SYNC): сервер не провёл чек — цена строки устарела (409 price_changed). Берём актуальные цены
                // (из ответа сервера или карточек товаров), обновляем чек и после сообщения возвращаем кассира в окно оплаты с новым итогом.
                // Новая оплата — новое тело, значит новый ключ идемпотентности (PosCheckoutService.Quick), второго списания нет: сервер ничего не создал.
                IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange>? rejectedChanges = null;
                // 2026-11-27 (expected_total): 409 total_mismatch — продажа НЕ проведена; строки сервера ложатся на чек (корзина не теряется), кассир снова в окне оплаты с новым итогом.
                var totalMismatchRecalculated = false;
                if (result.TotalMismatchRejected)
                {
                    var payload = result.TotalMismatchPayload;
                    await RunOnUiThreadAsync(() => totalMismatchRecalculated = ApplyTotalMismatch(payload)).ConfigureAwait(false);
                }
                if (result.PriceChanged)
                {
                    rejectedChanges = await ApplyServerRejectedPricesAsync(result.PriceChanges).ConfigureAwait(false);
                    if (rejectedChanges.Count > 0)
                    {
                        error = CartPriceSync.ToastText(rejectedChanges) + " " + Tr.T(
                            "Продажа НЕ проведена — проверьте новый итог и оплатите ещё раз.",
                            "Сатуу ӨТКӨРҮЛГӨН ЖОК — жаңы жыйынтыкты текшерип, кайра төлөңүз.",
                            "The sale was NOT recorded — check the new total and pay again.",
                            "Satış KAYDEDİLMEDİ — yeni toplamı kontrol edip tekrar ödeyin.",
                            "Sotuv O'TKAZILMADI — yangi jami summani tekshirib, yana to'lang.");
                    }
                    else
                    {
                        var names = result.PriceChanges is { Count: > 0 } pc ? string.Join(", ", pc.Take(3).Select(m => m.Name)) : "—";
                        error = Tr.T(
                            // 2026-10-29 (приёмка 1.17.65, В-2): без «удалите позиции и добавьте заново» — обычные строки (в том числе чека, начатого без связи)
                            // обновляются выше сами; сюда доходят только особые строки (опт, упаковка, своя цена), и повтор оплаты сверит их снова.
                            $"Цена изменилась на сервере ({names}), но касса не смогла сама пересчитать эти строки. Продажа НЕ проведена. Нажмите «Обновить» в каталоге и оплатите ещё раз — цены будут запрошены повторно.",
                            $"Сервердеги баа өзгөрдү ({names}), бирок касса бул саптарды өзү кайра эсептей алган жок. Сатуу ӨТКӨРҮЛГӨН ЖОК. Каталогдо «Жаңыртуу» баскычын басып, кайра төлөңүз — баалар кайра суралат.",
                            $"The price changed on the server ({names}), but the till could not recalculate these lines itself. The sale was NOT recorded. Press “Refresh” in the catalog and pay again — prices will be requested again.",
                            $"Fiyat sunucuda değişti ({names}) ancak kasa bu satırları kendisi yeniden hesaplayamadı. Satış KAYDEDİLMEDİ. Katalogda «Yenile»ye basıp tekrar ödeyin — fiyatlar yeniden istenecek.",
                            $"Narx serverda o'zgardi ({names}), lekin kassa bu qatorlarni o'zi qayta hisoblay olmadi. Sotuv O'TKAZILMADI. Katalogda «Yangilash»ni bosib, yana to'lang — narxlar qayta so'raladi.");
                    }
                }

                PosLogger.Log($"PAY failed result: {error}", "PAYMENT");
                // 2026-12-10 (аудит 10.12, дыра 1): сервер отказал по купону — продажа не проведена, купон со скидкой снимается из чека (кассир решает, продавать ли без него).
                if (result.CouponRejected)
                    await RunOnUiThreadAsync(() => DropRefusedCoupon(paidSessionId)).ConfigureAwait(false);
                // 2026-09-28: после отказа (в том числе сверки суммы с сервером) чек мог
                // обновиться данными серверной корзины — экран показывает то, что реально в чеке.
                // 2026-12-21 (страховка от петли отказов): отказ из-за суммы — запоминаем итог сервера (локальная сверка или 409 total_mismatch.server_total); окно оплаты откроется с ним
                var serverTotalHint = result.ServerTotalHint
                    ?? (result.TotalMismatchRejected && result.TotalMismatchPayload is { ValueKind: JsonValueKind.Object } mismatchPayload
                        && ServerErrorCodes.Number(mismatchPayload, "server_total") is { } mismatchServerTotal ? (double)mismatchServerTotal : (double?)null);
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: false); // 2026-10-27 (В-2): ниже SyncLinesAndTotals сам обновит экран покупателя
                    SyncLinesAndTotals();
                    RememberServerTotalHint(paidSessionId, serverTotalHint);
                }).ConfigureAwait(false);
                if (LooksLikeShiftNotOpenError(error))
                    ShiftDesyncDetected?.Invoke(this, EventArgs.Empty);
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ShowPaymentResultAsync(false, error).ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                await RunOnUiThreadAsync(() =>
                {
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Failed, error);
                    if (_checkoutUiFlow == null)
                        _prompts.ShowError(error);
                }).ConfigureAwait(false);
                // 2026-10-27: цены обновлены — назад в окно оплаты (не больше двух раз подряд: дальше ошибка, чтобы не крутиться вхолостую).
                if ((rejectedChanges is { Count: > 0 } || totalMismatchRecalculated) && priceRetry < 2)
                {
                    PosLogger.Log($"PRICE_SYNC: цены чека обновлены после отказа сервера — окно оплаты открыто снова (повтор {priceRetry + 1}).", "PRICE_SYNC");
                    PreferredPaymentMethod = preferredMethod;
                    await PayCoreAsync(priceRetry + 1).ConfigureAwait(false);
                }

                return;
            }

            _serverTotalHint = null; // 2026-12-21: продажа проведена — итог сервера от прежнего отказа больше не нужен
            PosLogger.Log(
                $"PAY success: offline={result.SavedOffline}, total={result.TotalAmount:0.00}",
                "PAYMENT");
            // 2026-10-27 (Б-03): сервер провёл чек и заметил расхождение цены — только журнал (PRICE_SYNC уже написан) и тост.
            if (!string.IsNullOrWhiteSpace(result.PriceMismatchNote))
            {
                var mismatchNote = result.PriceMismatchNote;
                await RunOnUiThreadAsync(() => MainStatusViewModel.TryShowInfoToast(mismatchNote)).ConfigureAwait(false);
            }
            // 2026-11-05 (сервер ceba67c): сервер объединил одинаковые строки — ненавязчивый тост, чек не ломается.
            if (!string.IsNullOrWhiteSpace(result.ServerWarningNote))
            {
                var warningNote = result.ServerWarningNote;
                await RunOnUiThreadAsync(() => MainStatusViewModel.TryShowInfoToast(warningNote)).ConfigureAwait(false);
            }

            LogPendingInsufficientStockOverrideIfAny(result);
            // 2026-10-29 (ревью, В-7): онлайн-продажа «в долг» — долг клиента в кэше растёт сразу (для проверки лимита «в долг» без связи).
            if (!result.SavedOffline && checkoutVm.IsDebtMode && !string.IsNullOrWhiteSpace(checkoutVm.ClientId))
            {
                try
                {
                    decimal.TryParse(cashReceived, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var prepaidNow);
                    var debtNow = Math.Round((decimal)result.TotalAmount, 2, MidpointRounding.AwayFromZero) - Math.Max(0m, prepaidNow); // 2026-11-01: половина вверх, как сервер (раньше банковское)
                    if (debtNow > 0m)
                        NurMarketKassa.Services.OfflineClientCache.ApplyConfirmed(checkoutVm.ClientId, "sale:" + (TryReadSaleId(result) ?? Guid.NewGuid().ToString("N")), debtNow);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Кэш клиентов: долг после онлайн-продажи не пересчитан: {ex.Message}", "WARNING");
                }
            }
            // 2026-12-03: чек в очереди (фоновая отправка или без связи) номера продажи ещё не имеет — привязки пишутся под временной ссылкой и переносятся после отправки
            var queuedId = result.SavedOffline ? result.QueueEntryId : null;
            var saleRef = TryReadSaleId(result) ?? (string.IsNullOrWhiteSpace(queuedId) ? null : QueuedSaleRef.Of(queuedId));
            RecordSoldLineItemsForHistory(saleRef);
            RecordLossSale(saleRef, lossLines);
            FraudMonitor.OnSaleCompleted(saleRef, TryReadSaleNumber(result), (double)result.TotalAmount, checkoutVm.ClientId, lossOrderDiscount); // 2026-12-18: «ИИ-контроль кассы» — чеки/выручка кассира для нормы, скидки одному клиенту (всё в фоне)
            CreditOrRedeemLoyaltyPoints(checkoutVm, result, saleRef);
            RecordCouponUseAfterSale(checkoutVm, saleRef, result); // 2026-12-10: применение скидочного купона — только после успешной оплаты
            if (!string.IsNullOrWhiteSpace(queuedId))
                QueuedSaleRef.RelinkIfSynced(queuedId); // фоновая отправка успела раньше этих записей
            // 2026-10-04, стресс-тест на Android: касса, закрытая сразу после оплаты (сбой, разряд, смахнули из
            // недавних), при запуске восстанавливала ОПЛАЧЕННЫЙ чек с товарами — риск продать их второй раз.
            // Корзина к этому месту уже новая (PosCheckoutService), а на диск состояние попадало только после окна
            // «Платёж принят» и ещё 0,4 с. Теперь окно кассы пишет его сразу (MainWindow, PaymentCommitted).
            await RunOnUiThreadAsync(() => PaymentCommitted?.Invoke(this, EventArgs.Empty)).ConfigureAwait(false);
            // Каталог должен мгновенно отразить проданный остаток (та же логика, что и после
            // пополнения склада при нулевом остатке — RefreshCatalogCommand делает полную
            // синхронизацию с сервером, а не только точечный пересчёт проданных позиций).
            // ОБЯЗАТЕЛЬНО через диспетчер: к этому месту метод уже выполняется в продолжении
            // после ConfigureAwait(false) (см. комментарий ниже про OpenNextDeferredCartIfAnyAsync)
            // — прямой вызов ICommand.Execute трогает Avalonia UI не с UI-потока и рушит
            // приложение ("Call from invalid thread").
            if (_onCheckoutSuccess != null)
                await _dispatcher.InvokeAsync(_onCheckoutSuccess).ConfigureAwait(false);

            if (_checkoutUiFlow != null)
            {
                // 2026-12-03: фоновая отправка — для кассира это обычная прошедшая оплата (не «сохранено до восстановления связи»).
                var successMessage = result.SavedOffline && !result.SentInBackground
                    ? OfflineModeHelper.IsServerOutage
                        // 2026-09-29: авария сервера — кассиру коротко, что с чеком, без причин сбоя.
                        ? Tr.T("Чек сохранён, отправится автоматически.", "Чек сакталды, автоматтык түрдө жөнөтүлөт.",
                            "Receipt saved, it will be sent automatically.", "Fiş kaydedildi, otomatik olarak gönderilecek.",
                            "Chek saqlandi, avtomatik ravishda yuboriladi.")
                        : Tr.T(
                        "Оплата сохранена. Данные будут отправлены при восстановлении связи.",
                        "Төлөм сакталды. Байланыш калыбына келгенде маалымат жиберилет.", "Payment saved. The data will be sent once the connection is restored.", "Ödeme kaydedildi. Veriler bağlantı yeniden kurulunca gönderilecek.", "To'lov saqlandi. Ma'lumotlar aloqa tiklanganda yuboriladi.")
                    : Tr.T("Платёж принят. Открываем новый чек.", "Төлөм кабыл алынды. Жаңы чек ачылууда.", "Payment accepted. Opening a new receipt.", "Ödeme alındı. Yeni fiş açılıyor.", "To'lov qabul qilindi. Yangi chek ochilmoqda.");
                await _checkoutUiFlow.ShowPaymentResultAsync(true, successMessage).ConfigureAwait(false);
                paymentStatusActive = false;
            }

            // 2026-09-28, продажа №1136: сервер провёл продажу не на ту сумму, что была в окне
            // оплаты, — кассир должен увидеть это сразу и вернуть/добрать разницу, а не узнать
            // из Z-отчёта. Окно модальное (после окна «Платёж принят»): пропустить его нельзя.
            if (!string.IsNullOrWhiteSpace(result.TotalMismatchWarning))
            {
                PosLogger.Log(
                    $"PAY total mismatch shown to cashier: window={checkoutVm.EffectiveTotalDue:0.00}, server={result.TotalAmount:0.00}",
                    "WARNING");
                await _dialogService.ShowErrorAsync(result.TotalMismatchWarning).ConfigureAwait(false);
            }

            await RunOnUiThreadAsync(() =>
            {
                // 2026-10-20, владелец (долг Д5): продажа «в долг» — покупатель видит, сколько в долг и до какого числа.
                var thanks = Tr.T("Спасибо за покупку!", "Сатып алганыңыз үчүн рахмат!", "Thank you for your purchase!", "Alışverişiniz için teşekkürler!", "Xaridingiz uchun rahmat!");
                if (checkoutVm.IsDebtMode && checkoutVm.DebtScheduleForApi is { } debtPlan)
                {
                    var debtSum = MoneyText.Som(debtPlan.Payments.Sum(p => p.Amount));
                    var dueText = debtPlan.LastDueDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    thanks += "\n" + Tr.T($"В долг {debtSum} — до {dueText}", $"Карызга {debtSum} — {dueText} чейин", $"On credit {debtSum} — until {dueText}",
                        $"Veresiye {debtSum} — {dueText} tarihine kadar", $"Qarzga {debtSum} — {dueText} gacha");
                }
                ClearCheckoutDisplay(push: false); // 2026-10-27 (В-2): чек оплачен — дальше экран строится по новому чеку
                // 2026-10-26: внесено / сдача / оплачено и «Оплата принята» — одним вызовом (раньше здесь стояли суммы для наличных и статус).
                ShowPaymentResultOnCustomerDisplay(checkoutVm.PaymentMethod, cashReceived,
                    result.TotalMismatchWarning != null ? result.TotalAmount : checkoutVm.EffectiveTotalDue, thanks);
                // 2026-10-04: чек оплачен — клиент QR остаётся у этого покупателя, а не переходит к следующему.
                ForgetReceiptClient(paidSessionId);
                SyncLinesAndTotals();
                // 2026-12-03: фоновая отправка могла пройти, пока шло окно «Платёж принят», — тогда плашка сразу с номером продажи
                var sentId = result.SentInBackground && result.QueueEntryId is { } bgId && OfflineOperationsStore.ServerIdOf(bgId) is { Length: > 0 } serverId ? serverId : null;
                // 2026-10-18, ревью этапа 6: что реально проведено — для плашки «Продажа прошла» и копии именно этого чека.
                LastSale = new LastSaleInfo(
                    result.TotalAmount,
                    checkoutVm.PaymentMethod,
                    _lastCashReceivedForDisplay,
                    cashReceived,
                    _lastChangeDueForDisplay,
                    result.SavedOffline && sentId is null,
                    TryReadSaleId(result) ?? sentId,
                    result.CartJsonSnapshot,
                    DateTime.Now,
                    // 2026-10-21 (ревью денег, п. 1): безналичная часть — для журнала возвратов.
                    checkoutVm.NonCashReceivedForApi,
                    TryReadSaleNumber(result),
                    result.SentInBackground ? result.QueueEntryId : null);
                // 2026-11-05 (волна 2-Б, функция 8): клиент с привязанным к боту телефоном получает чек в Telegram (в фоне; выключено — ничего).
                TelegramReceiptDelivery.AfterSale(checkoutVm.ClientId, checkoutVm.SelectedClient?.Phone, result.CartJsonSnapshot, TryReadSaleNumber(result), result.TotalAmount,
                    checkoutVm.PaymentMethod, cashReceived, DateTime.Now, result.SavedOffline);
                CheckoutSucceeded?.Invoke(this, EventArgs.Empty);
                CartMessage = result.SavedOffline
                    ? result.InfoMessage ?? Tr.T("Оплата сохранена локально.", "Төлөм локалдык түрдө сакталды.", "Payment saved locally.", "Ödeme yerel olarak kaydedildi.", "To'lov shu kompyuterda saqlandi.")
                    : result.InfoMessage ?? Tr.T("Оплата выполнена. Новый чек открыт.", "Төлөм аткарылды. Жаңы чек ачылды.", "Payment completed. A new receipt has been opened.", "Ödeme tamamlandı. Yeni fiş açıldı.", "To'lov amalga oshirildi. Yangi chek ochildi.");
                if (!string.IsNullOrEmpty(paidSessionId) && _rentalsAwaitingPayment.Remove(paidSessionId, out var paidRental))
                {
                    var rentalNo = paidRental.Number;
                    CartMessage = Tr.T($"Прокат №{rentalNo} оплачен. Он закроется, когда клиент вернёт вещь: «Прокат» → номер с чека → «Принять возврат».",
                        $"Прокат №{rentalNo} төлөндү. Кардар буюмду кайтарганда жабылат: «Прокат» → чектеги номер → «Кайтарууну кабыл алуу».",
                        $"Rental #{rentalNo} paid. It closes when the client returns the item: “Rentals” → number from the receipt → “Take back”.",
                        $"Kiralama №{rentalNo} ödendi. Müşteri ürünü iade edince kapanır: «Kiralama» → fişteki numara → «İadeyi al».",
                        $"Prokat №{rentalNo} to'landi. Mijoz buyumni qaytarganda yopiladi: «Prokat» → chekdagi raqam → «Qaytarishni qabul qilish».");
                }
            }).ConfigureAwait(false);

            // 2026-10-04, отчёт о производительности (п. 9): чек печатается в фоне, уже после сброса чека —
            // не напечатался, кассир видит то же сообщение, что раньше показывалось сразу после оплаты.
            if (result.ReceiptPrintTask is { } printTask)
                ReportReceiptNotPrintedAsync(printTask, result.SavedOffline).FireAndForget("продажа: чек не напечатан");
            // 2026-12-05: долг с предоплатой — итог фоновой проверки заменяет «касса проверяет».
            if (result.DebtPrepaymentTask is { } debtPrepayment)
                ReportDebtPrepaymentAsync(debtPrepayment, result.InfoMessage).FireAndForget("продажа: предоплата долга");

            if (_checkoutUiFlow != null)
            {
                // Нажатие "Оплатить" в диалоге чекаута уже было подтверждением кассира —
                // чек уже напечатан выше (если PrintReceipt был включён), доп. модалка
                // "Оплата выполнена" с кнопками печати/закрытия только добавляла лишний клик.
                PosLogger.Log("PAY success, no extra confirmation dialog", "PAYMENT");

                // Если у кассира есть другие отложенные чеки (например, очередь ожидающих клиентов),
                // открываем самый старый вместо пустого нового чека.
                // Must run via the dispatcher: by this point we're on a thread-pool continuation
                // (every await above uses ConfigureAwait(false)), but everything this call chain
                // touches (RefreshFromCart -> SyncLinesFromCart -> RaiseCartCommands, window
                // creation) requires the UI thread and previously threw "Call from invalid thread".
                await _dispatcher.InvokeAsync(() => _checkoutUiFlow.OpenNextDeferredCartIfAnyAsync())
                    .ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(result.InfoMessage) && result.SavedOffline)
            {
                await _dialogService.ShowInfoAsync(result.InfoMessage).ConfigureAwait(false);
            }

            PosLogger.Log("PAY finished", "PAYMENT");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY failed: {ex}", "PAYMENT");
            var error = PaymentErrorMessages.ForCashier(ex);
            if (LooksLikeShiftNotOpenError(error))
                ShiftDesyncDetected?.Invoke(this, EventArgs.Empty);
            var errorShownInStatus = false;
            if (_checkoutUiFlow != null && paymentStatusActive)
            {
                try
                {
                    await _checkoutUiFlow.ShowPaymentResultAsync(false, error).ConfigureAwait(false);
                    errorShownInStatus = true;
                }
                catch (Exception statusEx)
                {
                    PosLogger.Log($"PAY error status dialog failed: {statusEx}", "PAYMENT");
                }
                finally
                {
                    paymentStatusActive = false;
                }
            }
            await RunOnUiThreadAsync(() =>
            {
                _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Failed, error);
                if (!errorShownInStatus)
                    _prompts.ShowError(error);
            }).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() =>
            {
                IsBusy = false;
                ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2): ошибка до результата — экран покупателя снова по чеку
            }).ConfigureAwait(false);
            _ = ResetCustomerDisplayStatusAfterDelayAsync();
        }
    }
}
