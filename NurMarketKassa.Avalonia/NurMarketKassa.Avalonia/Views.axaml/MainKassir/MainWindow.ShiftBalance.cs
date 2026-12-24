// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — остаток наличных смены, контроль кассы после продажи, открытие/закрытие смены из меню
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Converters;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using ApiThrottle = NurMarketKassa.Services.Api.ApiThrottle; // 2026-10-30: «Сервер занят» (429), общий щит запросов
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow
{
    // 2026-10-27: обработчик голосовых команд (OnVoiceCommandRecognized) и обучение фразам убраны вместе с голосовым управлением — есть ИИ-ассистент.

    /// <summary>Ставит окно на основной монитор и применяет реальный режим полного экрана.
    /// РАНЬШЕ последняя строка жёстко ставила WindowState.Maximized — это откатывало
    /// WindowState.FullScreen, выставленный конструктором через ApplyFullscreenPreference
    /// (эта функция вызывается заново из OnLoaded, ПОСЛЕ конструктора), поэтому кассир видел
    /// обычное развёрнутое окно с рамкой и панелью задач Windows, даже когда включён
    /// "Настоящий полноэкранный режим". FullscreenHelper.Apply — единственный источник истины
    /// для перевода Fullscreen/TrueFullscreen в реальное состояние окна, здесь и в конструкторе
    /// он должен давать один и тот же результат.</summary>
    internal void PlaceOnPrimaryScreen()
    {
        var primary = Screens?.Primary;
        if (primary is null)
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        Position = primary.WorkingArea.TopLeft;
        if (UserPreferences.Instance.Fullscreen)
            FullscreenHelper.ApplyToMainWindow(this); // 2026-10-27: + повторная проверка после показа окна
        else
            WindowState = WindowState.Maximized; // 2026-10-27: без «Полного экрана» окно оставалось обычным 1280×840 в углу — как в XAML, развёрнутое с рамкой
    }

    /// <summary>
    /// Остаток кассы с учётом локальных внесений/изъятий текущей смены,
    /// которых нет в балансе с сервера/офлайн-состояния.
    /// </summary>
    private DispatcherTimer? _balanceRefreshTimer;

    /// <summary>2026-11-06 (Б2-4, живой тест Этапа 2): сколько повторов остатка смены осталось после продажи. Медленный сервер не успевал ответить за 8 с, и «Касса: N» ждала
    /// следующего тихого запроса (до ~4 мин, когда окно без ввода). Теперь после неудачи — ещё до двух попыток с паузой 20 с (запрос тихий, лишней нагрузки нет).</summary>
    private int _balanceRetriesLeft;

    /// <summary>2026-10-23 (аудит, круг 7): после возврата «Касса: N сом» обновлялась через 20–30 с — запомненный список смен
    /// «после продажи» снят до возврата. Сбрасываем его (как после оплаты долга) и обновляем баланс сразу.</summary>
    private void OnReturnFinished()
    {
        try { App.ShiftApi.NoteSaleRecorded(); } catch { }
        OnCheckoutSucceeded(this, EventArgs.Empty);
    }

    /// <summary>2026-11-21: «Очистить неотправленные чеки» убрала чеки из очереди — значок «В очереди / Не отправлено» в шапке и «Касса: N» (чеки очереди входят в итог) пересчитываются сразу.</summary>
    public void RefreshQueueBadge()
    {
        _viewModel.Toolbar.Status.RefreshQueuedCount();
        if (_session.IsShiftOpen)
            UpdateShiftBalanceUi();
    }

    /// <summary>2026-09-25, живой случай: за смену прошло 10 продаж на 112 255 сом, а в шапке и
    /// в меню «Касса: 0.00 сом» — остаток смены спрашивался у сервера только при запуске.
    /// Теперь после оплаты он подтягивается в фоне; несколько продаж подряд дают один запрос
    /// (таймер перезапускается), оплату это не задерживает.</summary>
    private void OnCheckoutSucceeded(object? sender, EventArgs e)
    {
        // Офлайн-чек мог встать в очередь — значок «В очереди» в шапке обновляем сразу.
        _viewModel.Toolbar.Status.RefreshQueuedCount();
        TrackSaleForCashCheck();

        // 2026-10-04, живой тест: после офлайн-продажи «Касса: N сом» обновлялась только по таймеру, хотя
        // сумма уже считается локально (остаток + внесения/изъятия + чеки очереди). Пересчитываем шапку
        // сразу, без запроса к серверу; остаток с сервера — как раньше, через 2 с, и только если продажа
        // ушла на сервер (в аварии и без связи его не спрашиваем).
        if (_session.IsShiftOpen)
            UpdateShiftBalanceUi();
        if (OfflineModeHelper.SellLocally)
            return;

        if (_balanceRefreshTimer == null)
        {
            _balanceRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            // 2026-12-24 (аудит кассы №14, п. 7): обработчик таймера — async void; RefreshShiftBalanceQuietAsync пропускает ошибку при закрытии окна (фильтр по _windowCts)
            // и до своего try (досылка внесений) — ловим здесь. Тихое фоновое обновление: только журнал, без окна кассиру; отмена — молча.
            _balanceRefreshTimer.Tick += async (_, _) =>
            {
                _balanceRefreshTimer.Stop();
                try
                {
                    await RefreshShiftBalanceQuietAsync(afterSale: true).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PosLogger.Log($"Остаток смены после оплаты не обновлён (таймер): {ex.Message}", "DEBUG");
                }
            };
        }

        _balanceRefreshTimer.Stop();
        _balanceRefreshTimer.Interval = TimeSpan.FromSeconds(2); // новая продажа — снова быстрый первый запрос и свежие повторы
        _balanceRetriesLeft = 2;
        _balanceRefreshTimer.Start();
    }

    /// <summary>2026-10-20 (живой аудит кассы, К1–К3, К6): проведённая на сервере продажа — как её заплатили (итог, наличные
    /// и безнал, получено и сдача, сумма строк до скидки на чек) — в журнал возвратов (SaleReturnLedger): по нему окно
    /// возврата считает долю скидки на чек, потолок «не больше оплаченного» и что выдать, а «История чеков» после
    /// возврата показывает продажу как была. Запись в фоне — оплату не задерживает.</summary>
    private void RememberSaleForReturns(object? sender, EventArgs e)
    {
        try
        {
            if (_viewModel.Basket.LastSale is not { SavedOffline: false, SaleId: { Length: > 0 } saleId } sale)
                return;
            var total = (decimal)sale.Total;
            var method = (sale.PaymentMethod ?? "").Trim().ToLowerInvariant();
            decimal.TryParse(sale.CashReceivedText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var cashPart);
            decimal paidCash = 0m, paidNonCash = 0m;
            switch (method)
            {
                case "cash":
                    paidCash = total;
                    break;
                case "mixed":
                    paidCash = Math.Min(Math.Max(0m, cashPart), total);
                    paidNonCash = total - paidCash;
                    break;
                case "debt":
                    // 2026-10-21 (ревью денег, п. 1): предоплата долга безналом (cash_received несёт её же целиком) —
                    // в безнал, иначе возврат такого чека велел выдать её наличными из ящика.
                    var prepaid = Math.Min(Math.Max(0m, cashPart), total);
                    decimal.TryParse(sale.NonCashReceivedText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var nonCashPart);
                    paidNonCash = Math.Min(Math.Max(0m, nonCashPart), prepaid);
                    paidCash = prepaid - paidNonCash;
                    break;
                default:
                    paidNonCash = total;
                    break;
            }

            var linesTotal = 0m;
            DateTime? dueDate = null;
            var schedule = new List<SaleLedgerDuePayment>();
            string? clientName = null, clientPhone = null;
            if (!string.IsNullOrWhiteSpace(sale.CartJson))
            {
                using var doc = JsonDocument.Parse(sale.CartJson);
                var root = doc.RootElement;
                var totals = CartTotalsCalculator.Calculate(root);
                linesTotal = (decimal)Math.Max(0, totals.Subtotal - totals.LineDiscounts);
                // 2026-10-20, владелец (долг Д5): срок и график долга, клиент — из снимка чека (PosCheckoutService), для копии чека.
                static string? S(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (S(root, "debt_due_date") is { } dd && DateTime.TryParseExact(dd, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var due))
                    dueDate = due;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("debt_schedule", out var ds) && ds.ValueKind == JsonValueKind.Object
                    && ds.TryGetProperty("payments", out var pays) && pays.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in pays.EnumerateArray())
                    {
                        if (S(p, "due_date") is { } pd && DateTime.TryParseExact(pd, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pdate)
                            && decimal.TryParse(S(p, "amount"), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var pam))
                            schedule.Add(new SaleLedgerDuePayment { Date = pdate, Amount = pam });
                    }
                }
                clientName = S(root, "debt_client_name");
                clientPhone = S(root, "debt_client_phone");
            }

            decimal? received = method == "cash" && sale.CashReceived is { } got ? (decimal)got : null;
            decimal? change = method == "cash" && sale.ChangeDue is { } back ? (decimal)back : null;
            var soldAt = new DateTimeOffset(sale.SoldAt);
            var soldInShift = NurMarketKassa.PosApp.ActiveShiftId; // 2026-10-30: смена продажи — для Z-отчёта без связи (LocalShiftTotals)
            var saleNumber = sale.SaleNumber; // 2026-11-03 (Д3-04): номер чека из ответа оплаты — для «Истории чеков» без сервера
            var cartJson = sale.CartJson; // 2026-12-22 (аудит Д-1): штуки/пачки строк — для возврата
            _ = Task.Run(() =>
            {
                SaleReturnLedger.RememberPayment(saleId, total, method, paidCash, paidNonCash, received, change, linesTotal, soldAt,
                    dueDate, schedule, clientName, clientPhone, soldInShift);
                if (!string.IsNullOrWhiteSpace(saleNumber))
                    SaleReturnLedger.RememberNumber(saleId, saleNumber);
                SaleReturnLedger.RememberPackLines(saleId, ReturnLinePack.FromCart(cartJson)); // 2026-12-22 (аудит Д-1)
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Продажа не записана в журнал возвратов: {ex.Message}", "WARNING");
        }
    }

    /// <summary>2026-10-20 (живой аудит кассы, К12): после оплаты долга «Касса» в шапке не менялась до следующей продажи.
    /// Долг изменился (оплата в этой кассе, в программе владельца, на соседней кассе) — остаток смены с сервера, как после продажи.</summary>
    private void OnClientDebtChangedRefreshBalance(string? clientId, string? operationKey) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_session.IsShiftOpen)
                return;
            // 2026-10-23 (живой аудит, Б-2): «Касса» не росла после оплаты долга — OnCheckoutSucceeded берёт запомненный
            // список смен «после продажи» (до 30 с), а он снят ДО оплаты долга. Помечаем, что остаток изменился: спросим сервер заново.
            try { App.ShiftApi.NoteSaleRecorded(); } catch { }
            OnCheckoutSucceeded(this, EventArgs.Empty);
        });

    /// <param name="afterSale">2026-10-04, отчёт о производительности (п. 8): после оплаты список открытых смен
    /// уже спросила проверка смены кассы (ShiftStateService) — остаток берём из её ответа, а не вторым
    /// таким же запросом.</param>
    private async Task RefreshShiftBalanceQuietAsync(bool afterSale = false)
    {
        // 2026-09-29: в аварии сервера не спрашиваем — остаток в шапке считается по кассе, а
        // внесения/изъятия уйдут по событию восстановления связи (OnServerRecovered).
        if (!_session.IsShiftOpen
            || App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous
            || ServerOutageMonitor.IsOutage)
        {
            // 2026-10-04: но шапку пересчитываем — к остатку прибавляются наличные чеков офлайн-очереди
            // (EffectiveShiftCashBalance); раньше «Касса: N сом» без сервера не менялось после продаж.
            if (_session.IsShiftOpen)
                UpdateShiftBalanceUi();
            return;
        }

        // Внесения/изъятия, ещё не записанные на сервер (не было сети), — до запроса остатка:
        // иначе остаток пришёл бы без них. Повтор идёт после каждой продажи.
        await ShiftCashFlowSync.PushPendingAsync(_session.ActiveShiftId).ConfigureAwait(true);
        // 2026-10-27 (аудит кассы, В-5): и хвосты уже закрытых смен (закрыты без связи или сервером в 01:00) — иначе они не уходили никогда.
        ShiftCashFlowSync.PushPendingForOtherShiftsAsync(_session.ActiveShiftId).FireAndForget("смена: досылка кассовых операций");

        try
        {
            // 2026-10-04: чеки очереди, которых ещё нет на сервере, — снимок ДО запроса остатка
            // (см. OfflineQueueCash: так отправленные чеки не считаются дважды).
            var queueAtBalance = OfflineQueueCash.Snapshot(_session.ActiveShiftId);
            var balanceRequestedAt = DateTime.UtcNow; // 2026-11-05 (Р3-06): возвраты, выданные раньше этого момента, в полученном остатке уже есть
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            var recent = afterSale
                ? await App.ShiftApi.OpenShiftsListAfterSaleAsync(TimeSpan.FromSeconds(30), cts.Token).ConfigureAwait(true)
                : null;
            var list = recent ?? await App.ShiftApi.ConstructionShiftsListAsync(openOnly: true, ct: cts.Token).ConfigureAwait(true);
            if (ShiftBalanceHelper.FindOpenShiftBalance(list, App.PosCashboxId) is not { } balance)
            {
                // 2026-10-04: остатка нет (офлайн-смена) — шапка всё равно учитывает новые чеки очереди.
                UpdateShiftBalanceUi();
                return;
            }

            // 2026-10-22 (аудит 1.17.59, П-А): сверка с реальным движением наличных (предоплата долга безналом).
            CheckSaleCashAgainstServer(_shiftCashBalance, balance);
            _shiftCashBalance = balance;
            ExchangeCashCorrections.ClearPendingServerCash(_session.ActiveShiftId, balanceRequestedAt); // 2026-11-05 (Р3-06)
            _queueCashAtBalance = queueAtBalance;
            _shiftTotals = ShiftBalanceHelper.FindOpenShiftTotals(list, App.PosCashboxId) ?? _shiftTotals;
            UpdateShiftBalanceUi();
        }
        catch (Exception ex) when (!_windowCts.IsCancellationRequested)
        {
            PosLogger.Log($"Остаток смены после оплаты не обновлён: {ex.Message}", "DEBUG");
            // 2026-11-06 (Б2-4): сервер не ответил за 8 с — не ждём следующего тихого запроса, пробуем ещё раз через 20 с (не больше двух раз за продажу).
            if (afterSale && _balanceRefreshTimer is { } retryTimer && _balanceRetriesLeft > 0)
            {
                _balanceRetriesLeft--;
                retryTimer.Stop();
                retryTimer.Interval = TimeSpan.FromSeconds(20);
                retryTimer.Start();
            }
            // 2026-10-04: без связи — прежний остаток + чеки офлайн-очереди (см. EffectiveShiftCashBalance).
            UpdateShiftBalanceUi();
        }
    }

    // 2026-10-22 (аудит 1.17.59, П-А, Б1): сервер считает в expected_cash безналичную предоплату долга наличными, из-за чего
    // «Касса: …» в шапке росла без денег в ящике. Запоминаем, сколько наличных реально прошло через ящик за проведённые
    // продажи с прошлого запроса остатка, и сколько из них — безнал-предоплата долга (подозрительная сумма).
    private decimal _pendingSaleCashDelta;
    private decimal _pendingSaleSuspect;
    private string? _pendingSaleKey;
    private string? _lastTrackedSaleId;

    private void TrackSaleForCashCheck()
    {
        try
        {
            if (_viewModel.Basket.LastSale is not { SavedOffline: false, SaleId: { Length: > 0 } saleId } sale
                || string.Equals(saleId, _lastTrackedSaleId, StringComparison.OrdinalIgnoreCase))
                return;
            _lastTrackedSaleId = saleId;
            var total = (decimal)sale.Total;
            var method = (sale.PaymentMethod ?? "").Trim().ToLowerInvariant();
            decimal.TryParse(sale.CashReceivedText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var cashPart);
            decimal.TryParse(sale.NonCashReceivedText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var nonCashPart);
            switch (method)
            {
                case "cash":
                    _pendingSaleCashDelta += total;
                    break;
                case "mixed":
                    _pendingSaleCashDelta += Math.Min(Math.Max(0m, cashPart), total);
                    break;
                case "debt":
                    var prepaid = Math.Min(Math.Max(0m, cashPart), total);
                    var nonCash = Math.Min(Math.Max(0m, nonCashPart), prepaid);
                    _pendingSaleCashDelta += prepaid - nonCash;
                    _pendingSaleSuspect += nonCash;
                    break;
            }
            _pendingSaleKey = (_pendingSaleKey is null ? "debtprepay:" : _pendingSaleKey + "+") + saleId;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сверка наличных продажи не подготовлена: {ex.Message}", "WARNING");
        }
    }

    private void CheckSaleCashAgainstServer(decimal? before, decimal after)
    {
        var key = _pendingSaleKey;
        var suspect = _pendingSaleSuspect;
        var cashDelta = _pendingSaleCashDelta;
        _pendingSaleKey = null;
        _pendingSaleSuspect = 0m;
        _pendingSaleCashDelta = 0m;
        if (key is null || suspect <= 0m || before is not { } prev)
            return;
        ExchangeCashCorrections.RecordIfKnownServerError(_session.ActiveShiftId, key, (after - prev) - cashDelta, suspect, "Предоплата долга безналом");
    }

    /// <summary>2026-10-04, ТЗ P0-2: наличные в кассе для проверки изъятия (CashWithdrawalGuard) — как в шапке.</summary>
    internal decimal? CurrentDrawerCash => EffectiveShiftCashBalance;

    private decimal? EffectiveShiftCashBalance
    {
        get
        {
            if (!_session.IsShiftOpen)
                return _shiftCashBalance;

            // 2026-10-29: + наличные возвратов (минус) и оплат долга (плюс), оформленных без связи и ещё не отправленных.
            var net = ShiftCashOperationsStore.NetForShift(_session.ActiveShiftId) + OfflineOperationsStore.PendingCashDelta(_session.ActiveShiftId);
            // 2026-10-04, живой тест 04.10: без сервера шапка стояла на 10181.50, хотя прошла продажа
            // 42.50 наличными, — остаток смены знает только проведённые на сервере чеки. Прибавляем
            // наличные офлайн-очереди этой смены, которых в остатке ещё нет.
            var queued = OfflineQueueCash.NotInServerBalance(_queueCashAtBalance, _session.ActiveShiftId);
            if (_shiftCashBalance is null && net == 0m && queued == 0m)
                return null;

            // 2026-11-05 (Р3-06 / Д3-11): наличные только что проведённого возврата сервер уже вычел, а остаток он нам ещё не прислал — вычитаем сразу.
            var pendingReturnCash = _shiftCashBalance is null ? 0m : ExchangeCashCorrections.PendingServerCash(_session.ActiveShiftId);
            return (_shiftCashBalance ?? 0m) + net + queued - pendingReturnCash;
        }
    }

    /// <summary>2026-10-18, аудит доступов: открыть/закрыть смену — доступ «Смены».</summary>
    private bool AuthorizeShifts()
    {
        if (_permissions.HasPermission(PosPermissions.ViewShifts))
            return true;
        PosLogger.Log($"Permission denied: {PosPermissions.ViewShifts}", "WARNING");
        _prompts.ShowWarning(PermissionService.DeniedMessage(_permissions, PosPermissions.ViewShifts)); // 2026-11-13: при can_use_pos=false — «Работа на кассе»
        return false;
    }

    /// <summary>2026-10-18, ревью безопасности: выход с «Закрыть смену», а доступа «Смены» нет — явно сказать,
    /// что смена ОСТАЛАСЬ открытой (выход при этом продолжается, как при «Выйти без закрытия»). true — доступа нет, смену не закрываем.</summary>
    private bool WarnShiftLeftOpenIfDenied()
    {
        if (!_session.IsShiftOpen || _permissions.HasPermission(PosPermissions.ViewShifts))
            return false;
        _prompts.ShowWarning(Tr.T(
            "Смена осталась ОТКРЫТОЙ: у вас нет доступа «Смены». Закрыть её может владелец или сотрудник с этим доступом.",
            "Смена АЧЫК бойдон калды: сизде «Сменалар» укугу жок. Аны ээси же ушул укугу бар кызматкер жаба алат.",
            "The shift is still OPEN: you don't have the “Shifts” permission. The owner or an employee with this permission can close it.",
            "Vardiya AÇIK kaldı: «Vardiyalar» erişiminiz yok. Sahibi veya bu erişime sahip bir personel kapatabilir.",
            "Smena OCHIQ qoldi: sizda «Smenalar» huquqi yo'q. Uni egasi yoki shu huquqqa ega xodim yopishi mumkin."));
        return true;
    }

    /// <summary>2026-11-01 (К-02, code-review): плашка «смена, открытая без связи, передана серверу» (событие ShiftStateService приходит с потока пула).</summary>
    private static MainWindow? _shiftNoticeTarget;

    /// <summary>2026-11-02: сообщение сверки смены кассиру — предупреждение окном, обычное — тостом (событие приходит с потока пула).</summary>
    private static void OnShiftNotice(string text, bool warning) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (warning && _shiftNoticeTarget is { } w)
                w._prompts.ShowWarning(text);
            else
                MainStatusViewModel.TryShowInfoToast(text);
        });

    private static void OnOtherCompanyDetected(string? _) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_shiftNoticeTarget is { } w)
                w._prompts.ShowWarning(Tr.T("Сервер сообщил, что этот аккаунт относится к другой компании, а на кассе ещё данные прежней. Не продавайте: закройте кассу и откройте снова — данные заменятся.",
                    "Сервер бул аккаунт башка компанияга таандык экенин билдирди, ал эми кассада мурунку компаниянын маалыматтары. Сатпаңыз: кассаны жаап, кайра ачыңыз — маалыматтар алмашат.",
                    "The server says this account belongs to another company, but the till still holds the previous company's data. Do not sell: close the till and open it again — the data will be replaced.",
                    "Sunucu bu hesabın başka bir şirkete ait olduğunu bildirdi, ancak kasada hâlâ önceki şirketin verileri var. Satış yapmayın: kasayı kapatıp yeniden açın — veriler değiştirilecek.",
                    "Server bu akkaunt boshqa kompaniyaga tegishli ekanini bildirdi, kassada esa hali oldingi kompaniya ma'lumotlari. Sotmang: kassani yopib qayta oching — ma'lumotlar almashtiriladi."));
        });

    private static void OnOfflineShiftHandedToServer(string text) =>
        Dispatcher.UIThread.Post(() => MainStatusViewModel.TryShowInfoToast(text));

    internal async Task OpenShiftAsync()
    {
        if (!_session.IsShiftOpen && !AuthorizeShifts())
            return;

        if (_session.IsShiftOpen)
        {
            // Вторая смена поверх незакрытой осиротила бы продажи прежней смены.
            _prompts.ShowWarning(Tr.T("Смена уже открыта. Закройте текущую смену перед открытием новой.", "Смена мурунтан эле ачык. Жаңысын ачуудан мурун учурдагы сменаны жабыңыз.", "A shift is already open. Close the current shift before opening a new one.", "Vardiya zaten açık. Yeni bir vardiya açmadan önce mevcut vardiyayı kapatın.", "Smena allaqachon ochiq. Yangisini ochishdan oldin joriy smenani yoping."));
            return;
        }

        // 2026-11-08: рабочее время ограниченного кассира — вне его смену не открыть (у остальных проверка ничего не делает).
        if (!AuthorizeWorkTimeForShift())
            return;

        var dlg = App.GetRequiredService<OpenShiftDialog>();
        dlg.SuggestedBalance = EffectiveShiftCashBalance;
        // 2026-10-23 (аудит, круг 5): остатка нет в памяти — диалог покажет «загрузка…» и подтянет его в фоне (до 20 с, 2 попытки).
        dlg.LoadBalanceAsync = async () =>
        {
            // 2026-10-23 (аудит, круг 6): смена закрыта — открытых смен на сервере нет, остаток берём из closing_cash последней
            // закрытой смены кассы (один запрос, кэш в ShiftApiService); локальное значение — запасное без связи.
            if (!_session.IsShiftOpen && !ServerOutageMonitor.IsOutage
                && !App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)); // 2026-11-01 (приёмка 1.17.72, С-3): было 20 с × 2 попытки — «Открыть смену» стояла до ~40 с
                try
                {
                    ShiftBalanceHelper.LastClosedCashEstimated = false;
                    if (await App.ShiftApi.LastClosedShiftCashAsync(App.PosCashboxId, cts.Token).ConfigureAwait(true) is { } closed)
                        return closed;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || cts.IsCancellationRequested)
                {
                    PosLogger.Log($"Остаток закрытой смены не получен: {ex.Message}", "SHIFT");
                }

                return EffectiveShiftCashBalance ?? OfflinePosStateStore.ReadShiftCashBalance();
            }

            ShiftBalanceHelper.LastClosedCashEstimated = false;
            await RefreshShiftStateAsync(CancellationToken.None, balanceTimeout: TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            return EffectiveShiftCashBalance;
        };
        // 2026-10-04: ShowModalAsync — в Windows прежний синхронный показ, на Android — без вложенного цикла.
        if (await PosDialogHost.ShowModalAsync(dlg, this).ConfigureAwait(true) != true)
            return;

        await ApplyShiftOpenedAsync(dlg.OpeningCash).ConfigureAwait(true);
    }

    internal Task CloseShiftAsync() => CloseShiftAsync(confirmUnfinishedReceipt: true);

    /// <param name="allowWithoutShiftsRight">2026-10-18, решение владельца: true — только из «Сменить кассира»: кассиру без
    /// доступа «Смены» разрешено передать кассу (закрыть смену при передаче). Обычное закрытие — с проверкой доступа.</param>
    private async Task CloseShiftAsync(bool confirmUnfinishedReceipt, bool allowWithoutShiftsRight = false)
    {
        if (!_session.IsShiftOpen)
            return;

        if (!allowWithoutShiftsRight && !AuthorizeShifts())
            return;

        if (confirmUnfinishedReceipt && !await ConfirmDiscardUnfinishedReceiptAsync().ConfigureAwait(true))
            return;

        var dlg = App.GetRequiredService<CloseShiftDialog>();
        // 2026-09-12, реальный баг с живого теста: "Остаток по системе" в Z-отчёте показывал
        // 0.00, хотя за смену прошло множество продаж — _shiftCashBalance обновлялся только при
        // СТАРТЕ кассы, а не перед закрытием, так что продажи за время работы в него не попадали.
        // Первая попытка (await RefreshShiftStateAsync ПЕРЕД показом диалога) сама стала новой
        // жалобой — "очень долгая реакция на нажатие" — клик на кнопку блокировался сетевым
        // запросом. Правильно: показать диалог СРАЗУ с уже известным балансом, а свежий
        // подтянуть в фоне и обновить прямо в открытом диалоге, когда он придёт (см.
        // CloseShiftDialog.UpdateSystemBalance) — RefreshShiftStateAsync уже защищён
        // 6-секундным таймаутом, так что фон в худшем случае просто ничего не успеет.
        dlg.SuggestedBalance = EffectiveShiftCashBalance;
        dlg.Totals = _shiftTotals;
        RefreshBalanceInBackgroundAsync(dlg).FireAndForget("закрытие смены: свежий баланс"); // 2026-12-18: ошибка фоновой задачи попадает в журнал
        ReconcileReturnsForCloseAsync(dlg).FireAndForget("закрытие смены: сверка возвратов"); // 2026-11-13 (проверка денег, п. 2/п. 3): возвраты изменили вне кассы — поправка в смену до того, как кассир пересчитает ящик
        if (await PosDialogHost.ShowAsync(dlg, this).ConfigureAwait(true) != true)
            return;

        // 2026-11-27 (живой проход 27.11, Диктор): продолжение после «Закрыть смену» шло прямо внутри нажатия кнопки окна (UIA Invoke ждал всё закрытие смены,
        // досылку и сообщения). Сначала отпускаем нажатие — закрытие идёт следующим проходом цикла диспетчера.
        await Task.Yield();
        // 2026-11-27 (живой проход, A): итоги сервера, которые окно закрытия уже получило, — для Z, если сервер не ответит на само закрытие.
        await ApplyShiftClosedAsync(dlg.ClosingCash, allowWithoutShiftsRight, dlg.ServerReport, dlg.Totals).ConfigureAwait(true);
    }

    /// <summary>2026-11-13 (проверка денег, п. 2/п. 3): при закрытии смены один раз сверить возвраты кассы с сервером (фоном, не задерживая окно, до 8 с): возврат, изменённый или аннулированный
    /// в программе владельца, на сайте или на другой кассе, меняет «в ящике должно быть». Появились поправки — строки операций и раскладка ящика в открытом окне перечитываются.</summary>
    private static async Task ReconcileReturnsForCloseAsync(CloseShiftDialog dlg)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var report = await Task.Run(() => ReturnJournalSync.TickAsync(force: true, cts.Token), cts.Token).ConfigureAwait(true);
            if (report is { Any: true })
                dlg.RefreshShiftOperations();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Закрытие смены: сверка возвратов с сервером не выполнена ({ex.GetType().Name}).", "SHIFT");
        }
    }

    /// <summary>Фоновая часть исправления из CloseShiftAsync — см. её комментарий.</summary>
    private async Task RefreshBalanceInBackgroundAsync(CloseShiftDialog dlg)
    {
        try
        {
            // 2026-09-12: живой случай — этот запрос молча не укладывался в общий 6-секундный
            // таймаут (тот же "протухший" эффект, что чинили для входа), из-за чего разбивка в
            // закрытии смены никогда не успевала дойти. Здесь это уже фон — диалог показан и
            // кассир может печатать сумму, ничего не блокируется, поэтому можно подождать дольше.
            // Смена закрывается по серверным итогам — незаписанное внесение/изъятие отправляем до них.
            await ShiftCashFlowSync.PushPendingAsync(_session.ActiveShiftId).ConfigureAwait(true);
            await RefreshShiftStateAsync(CancellationToken.None, balanceTimeout: TimeSpan.FromSeconds(20)).ConfigureAwait(true);
            dlg.UpdateSystemBalance(EffectiveShiftCashBalance ?? 0m);
            dlg.UpdateTotals(_shiftTotals);
        }
        catch (Exception ex)
        {
            // Диалог и так уже показан с прежним (возможно чуть устаревшим) балансом —
            // фоновое обновление просто не удалось, это не повод что-либо ломать кассиру.
            PosLogger.Log($"Background shift balance refresh (close dialog) failed: {ex.Message}", "SHIFT");
        }
    }

    /// <summary>
    /// Закрытие смены очищает корзину и вкладки чеков (ClearAfterShiftClose),
    /// поэтому набранный, но не проведённый чек нужно подтвердить к потере.
    /// </summary>
    /// <summary>Экран покупателя включён, а задний экран у Windows в режиме «Дублировать» —
    /// предлагаем один раз за запуск переключить в «Расширить». После переключения Windows сообщит
    /// о новом экране, и OnCashierScreensChanged откроет экран покупателя сам.</summary>
    private async Task OfferExtendClonedDisplayAsync()
    {
        if (_extendDisplayOffered || !AvaloniaCustomerDisplayService.IsWindowsDisplayCloned())
            return;
        _extendDisplayOffered = true;

        var ok = await _prompts.ConfirmAsync(
            Tr.T("Задний экран сейчас повторяет экран кассы, поэтому покупатель не видит цену.\n\n" +
            "Переключить экраны Windows в режим «Расширить», чтобы на заднем экране показывался экран покупателя?", "Арткы экран азыр кассанын экранын кайталап жатат, ошондуктан сатып алуучу бааны көрбөйт.\n\nАрткы экранда сатып алуучунун экраны көрүнүшү үчүн Windows экрандарын «Расширить» режимине которосузбу?", "The rear screen is currently mirroring the till screen, so the customer can't see the price.\n\nSwitch Windows displays to “Extend” mode so the customer display appears on the rear screen?", "Arka ekran şu anda kasa ekranını yansıtıyor, bu yüzden müşteri fiyatı göremiyor.\n\nArka ekranda müşteri ekranının görünmesi için Windows ekranları «Genişlet» moduna geçirilsin mi?", "Orqa ekran hozir kassa ekranini takrorlayapti, shuning uchun xaridor narxni ko'rmaydi.\n\nOrqa ekranda xaridor ekrani ko'rinishi uchun Windows ekranlari «Kengaytirish» rejimiga o'tkazilsinmi?"),
            // 2026-10-22 (модалки, пакет 1): глаголы вместо «Продолжить» / «Отмена».
            Tr.T("Расширить экраны", "Экрандарды кеңейтүү", "Extend displays", "Ekranları genişlet", "Ekranlarni kengaytirish"),
            Tr.T("Не сейчас", "Азыр эмес", "Not now", "Şimdi değil", "Hozir emas"))
            .ConfigureAwait(true);
        if (ok)
            AvaloniaCustomerDisplayService.TryExtendWindowsDisplays();
    }

    private bool _extendDisplayOffered;

    private async Task<bool> ConfirmDiscardUnfinishedReceiptAsync()
    {
        var cart = ResolveCartService();
        if (!cart.HasCart || cart.LineCount <= 0)
            return true;

        return await _prompts
            .ConfirmAsync(Tr.T("В текущем чеке есть незавершённые позиции. Закрыть смену и потерять чек?", "Учурдагы чекте аягына чыкпаган позициялар бар. Сменаны жаап, чекти жоготосузбу?", "The current receipt has unfinished items. Close the shift and lose the receipt?", "Mevcut fişte tamamlanmamış kalemler var. Vardiyayı kapatıp fişi kaybetmek istiyor musunuz?", "Joriy chekda yakunlanmagan pozitsiyalar bor. Smenani yopib, chekni yo'qotasizmi?"),
            // 2026-10-22 (модалки, пакет 1): чек пропадёт — красная «Закрыть смену», рядом «Отмена».
            Tr.T("Закрыть смену", "Сменаны жабуу", "Close shift", "Vardiyayı kapat", "Smenani yopish"),
            danger: true)
            .ConfigureAwait(true);
    }
}
