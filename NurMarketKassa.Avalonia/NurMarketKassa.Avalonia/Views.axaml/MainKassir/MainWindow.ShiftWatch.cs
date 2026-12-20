// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — сторож смены, возраст смены, плашка смены, закрытие смены сервером, обновление смены при запуске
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
    // 2026-10-22 (аудит новой сборки, П1): сверка смены с сервером. Сервер сам закрыл смену владельца в 23:00:00, а касса
    // показывала «Касса: 2 250,19» и «Закрыть смену». Вызывается: таймер 90 с, перед оплатой, при открытии «Внесения/изъятия»,
    // после возврата связи. Сеть недоступна/ошибка — ничего не меняем. Возвращает true, если смена закрыта сервером.
    private DispatcherTimer? _shiftWatchTimer;
    private int _shiftQuietTicks; // 2026-10-30: счётчик тактов сторожа смены в «тихом» режиме (Б3)
    private DateTime _lastShiftWatchUtc = DateTime.MinValue;
    private DateTime? _lastShiftTickUtc; // 2026-12-17: прошлый такт сторожа (сон / полночь, см. ShiftWatchWake)
    private DateTime _lastShiftTickDate = DateTime.Now.Date;
    private int _shiftWatchBusy;
    private int _shiftWatchTicks;

    internal async Task<bool> CheckShiftOnServerAsync(TimeSpan? timeout = null, bool force = false)
    {
        if (!_session.IsShiftOpen || _windowCts.IsCancellationRequested)
            return false;
        if (Interlocked.Exchange(ref _shiftWatchBusy, 1) == 1)
            return false;
        try
        {
            if (!force && DateTime.UtcNow - _lastShiftWatchUtc < TimeSpan.FromSeconds(15))
                return false;
            _lastShiftWatchUtc = DateTime.UtcNow;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
            cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(25));
            var info = await _shiftStateService.CheckServerClosedAsync(cts.Token).ConfigureAwait(true);
            if (info is null || !_session.IsShiftOpen
                || !string.Equals(_session.ActiveShiftId, info.ShiftId, StringComparison.OrdinalIgnoreCase))
                return false;
            ApplyShiftClosedByServer(info);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сверка смены с сервером: {ex.GetType().Name}: {ex.Message}", "SHIFT");
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _shiftWatchBusy, 0);
        }
    }

    // 2026-10-22 (смена 23 ч): предупреждение заранее. 2026-11-28: правило сервера теперь «23:59, если с 23:29 не было действий» (не «24 ч от открытия») — см. ApplyShiftAgeUi.
    // Время открытия и срок auto_close_at берём один раз на смену (ShiftStateService.GetActiveShiftOpenedAtAsync), дальше
    // уровень считается из памяти. Деньги и смену не трогает.
    private string? _shiftAgeToastShiftId;
    private string? _foreignShiftToastShiftId;

    // 2026-10-23 (аудит, круг 8, В-1): открытая на кассе смена принадлежит другому кассиру — продажи пойдут на неё. Один раз на смену
    // предупреждаем (info, без «Отложить ошибку») и пишем в журнал SHIFT. Деньги и смену не трогает.
    private void WarnIfShiftOfOtherCashier(System.Text.Json.JsonElement shiftsList)
    {
        try
        {
            var (cashierId, cashierName) = ShiftBalanceHelper.FindOpenShiftCashier(shiftsList, App.PosCashboxId);
            var me = NurMarketKassa.PosApp.CurrentUserId;
            if (string.IsNullOrWhiteSpace(cashierId) || string.Equals(cashierId.Trim(), me?.Trim(), StringComparison.OrdinalIgnoreCase))
                return;
            var key = !string.IsNullOrWhiteSpace(_session.ActiveShiftId) ? _session.ActiveShiftId : cashierId;
            if (string.Equals(_foreignShiftToastShiftId, key, StringComparison.OrdinalIgnoreCase))
                return;
            _foreignShiftToastShiftId = key;
            NurMarketKassa.Services.StaffNames.Remember(cashierId, cashierName);
            var who = NurMarketKassa.Services.StaffNames.Display(cashierId, cashierName); // 2026-12-05: имя, а не служебный номер (номер остаётся в журнале)
            PosLogger.Log($"Открытая смена {key} принадлежит другому кассиру ({who}, id {cashierId}); за кассой id {me}.", "SHIFT");
            _ = PosAlertDialog.ShowAsync(this, Tr.T("Внимание", "Көңүл буруңуз", "Warning", "Uyarı", "Diqqat"),
                Tr.T($"Смена открыта кассиром «{who}». Продажи запишутся на его смену. Если за кассой вы — закройте эту смену (Z) и откройте свою.",
                    $"Смена «{who}» кассири тарабынан ачылган. Сатуулар анын сменасына жазылат. Эгер кассада сиз болсоңуз — бул сменаны (Z) жаап, өзүңүздүкүн ачыңыз.",
                    $"The shift was opened by cashier \"{who}\". Sales will be recorded on their shift. If you are at the till, close this shift (Z) and open your own.",
                    $"Vardiya \"{who}\" kasiyeri tarafından açıldı. Satışlar onun vardiyasına kaydedilecek. Kasada siz iseniz, bu vardiyayı (Z) kapatıp kendi vardiyanızı açın.",
                    $"Smena \"{who}\" kassiri tomonidan ochilgan. Sotuvlar uning smenasiga yoziladi. Kassada siz bo'lsangiz, bu smenani (Z) yoping va o'zingiznikini oching."),
                PosAlertKind.Warning, null, info: true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Проверка кассира открытой смены не удалась: {ex.Message}", "SHIFT");
        }
    }
    private ShiftAgeLevel _shiftAgeLevel;

    private async Task RefreshShiftAgeAsync()
    {
        try
        {
            if (_session.IsShiftOpen && !_windowCts.IsCancellationRequested)
                await _shiftStateService.GetActiveShiftOpenedAtAsync(_windowCts.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Возраст смены: {ex.GetType().Name}: {ex.Message}", "SHIFT");
        }
        ApplyShiftAgeUi();
    }

    /// <summary>Без сети: плашка в шапке, уведомления за 30/15/5 минут до закрытия смены сервером, строка под чеком — по запомненным opened_at и auto_close_at.</summary>
    private void ApplyShiftAgeUi()
    {
        var level = ShiftAgeLevel.None;
        var line = "";
        var id = _session.ActiveShiftId;
        // 2026-11-28 (новое правило сервера: «24 ч от открытия» убрано): сервер в 23:59 закрывает смены, где с 23:29 не было действий, и предупреждает в 23:29, 23:44, 23:54.
        // Касса предупреждает за 30, 15 и 5 минут по сроку auto_close_at смены (нет поля — сегодня 23:59 по часам ПК); auto_close_at = null — сервер смену не закроет, молчим.
        // В «Продуктовом» с включённым автозакрытием кассы (23:59, только если было движение; серверное выключается записью ShiftAutoClose) — свой текст за 2 минуты, этих предупреждений нет.
        if (_session.IsShiftOpen && ShiftAgeWarning.Get(id) is { } opened
            && !OperationsGate.MidnightClose(UserPreferences.Instance.ShiftAutoCloseMidnight, MarketSpheres.IsGroceryShop))
        {
            var now = ShiftAgeWarning.Now();
            // Смену, открытую после 23:29, сервер в 23:59 не закрывает — предупреждать не о чем.
            if (ShiftAgeWarning.CloseAtFor(id, now) is { } closeAt && opened < closeAt - ShiftAgeWarning.WarnYellowLeft)
            {
                level = ShiftAgeWarning.LevelForClose(closeAt, now);
                if (level != ShiftAgeLevel.None)
                    line = MidnightShiftTexts.CloseWarning(closeAt);
            }
        }
        _shiftAgeLevel = level;
        _shiftAgeLine = line;
        ApplyShiftPill(); // 2026-11-06 (В7, Д4-01): «Смена 09:04 ▾» в шапке — по запомненному времени открытия
        var status = _viewModel.Toolbar.Status;
        // 2026-11-28: близко конец суток (23:59) — вместо строки про возраст смены плашка с предупреждением об автозакрытии, красная (MainWindow.MidnightShift.cs).
        var plateLine = _session.IsShiftOpen && _midnightWarnLine.Length > 0 ? _midnightWarnLine : line;
        status.SetShiftAge(plateLine, level == ShiftAgeLevel.Red || !ReferenceEquals(plateLine, line));
        // 2026-11-28: уведомление на каждой ступени (за 30, 15 и 5 минут) по одному разу на смену; тост, не модальное окно — оно не мешает закрытию смены и оплате.
        if (!string.Equals(_shiftAgeToastShiftId, id, StringComparison.OrdinalIgnoreCase))
        {
            _shiftAgeToastShiftId = id;
            _shiftAgeToastLevel = ShiftAgeLevel.None;
        }
        if (level == ShiftAgeLevel.None)
            _shiftAgeToastLevel = ShiftAgeLevel.None; // ступени кончились (смена пережила 23:59 с действиями) — на следующих сутках уведомления снова
        else if (level > _shiftAgeToastLevel)
        {
            _shiftAgeToastLevel = level;
            _prompts.ShowNotice(line); // 2026-12-04: раньше ShowToast(isWarning) на Windows открывал окно «Внимание»
        }
    }

    private ShiftAgeLevel _shiftAgeToastLevel;

    /// <summary>2026-11-06 (В7, Д4-01): текст, подсказка и имя для диктора у пилюли смены в шапке. Видимость пилюли — от Toolbar.CanCloseShift (в XAML).</summary>
    private void ApplyShiftPill()
    {
        DateTime? opened = _session.IsShiftOpen ? ShiftAgeWarning.Get(_session.ActiveShiftId) : null;
        ShiftPillText.Text = KassaMainViewRules.ShiftPillLabel(opened);
        // 2026-12-12 (решение владельца, аудит 12.12): «X-отчёт» и «Внесение / изъятие» в меню смены бесплатны на всех тарифах — пункты всегда есть.
        var tip = KassaMainViewRules.ShiftPillTooltip(opened);
        ToolTip.SetTip(ShiftPillButton, tip);
        Avalonia.Automation.AutomationProperties.SetName(ShiftPillButton, ShiftPillText.Text + ". " + tip);
    }

    /// <summary>2026-11-06 (В7, Д4-01): «X-отчёт» из меню пилюли смены — то же окно, что в меню ☰.</summary>
    private void XReport_Click(object? sender, RoutedEventArgs e) => ShowXReport();

    /// <summary>Сервер закрыл смену сам: шапка и кнопки сразу «Смена закрыта сервером в ЧЧ:ММ», «Открыть смену» активна,
    /// «Закрыть смену» скрыта (всё это от IsShiftOpen), корзина НЕ трогается, локальные данные смены (внесения/изъятия
    /// ShiftCashOperationsStore, запасной остаток) остаются. Одно уведомление с итогом — без модального окна.</summary>
    private void ApplyShiftClosedByServer(ShiftClosedByServer info)
    {
        PosLogger.Log($"Сервер закрыл смену {info.ShiftId} в {ServerShiftClosedState.TimeText(info)} (ожидалось {info.ExpectedCash}, закрыто на {info.ClosingCash}, продаж {info.SalesCount}) — касса переведена в «смена не открыта».", "SHIFT");
        ServerShiftClosedState.Current = info;
        NurMarketKassa.PosApp.ActiveShiftId = null;
        ShiftService.IsShiftOpen = false;
        NurMarketKassa.App.SyncToSession(_session);
        // Остаток смены на диске остаётся (запасной), меняется только признак открытой смены.
        OfflinePosStateStore.SaveFromApp(OfflinePosStateStore.ReadShiftCashBalance());
        UpdateShiftBalanceUi();
        _viewModel.Toolbar.NotifyShiftStateChanged();
        _viewModel.Catalog.StatusText = ServerShiftTexts.Block(info);
        _prompts.ShowNotice(ServerShiftTexts.Summary(info), keep: true); // 2026-12-04: окно «Внимание» задерживало окно Z и сводку, пока не нажмут «ОК»

        // 2026-10-27 (аудит кассы, Н-13): автозакрытие сервером раньше давало только тост — без Z-окна, без сводки в Telegram, а экран
        // покупателя продолжал показывать закрытую смену. Теперь: экран покупателя закрывается, хвосты внесений/изъятий этой смены
        // уходят на сервер (В-5), открывается окно Z (если кассир не посреди операции), сводка уходит как при обычном закрытии.
        try
        {
            _customerDisplay.CloseForSession();
            ShiftCashFlowSync.PushPendingForOtherShiftsAsync(null).FireAndForget("смена: досылка кассовых операций");
            var shift = new ShiftModel
            {
                Id = info.ShiftId,
                ShiftNumber = info.ShiftId,
                ClosedAt = info.ClosedAt ?? DateTime.Now,
                Cashier = NurMarketKassa.PosApp.CurrentUserDisplayName ?? "—",
                Status = "Закрыта",
                Revenue = info.TotalSales ?? 0m,
                SalesCount = info.SalesCount,
                ClosingCash = info.ClosingCash,
                ExpectedCash = info.ExpectedCash,
            };
            SendShiftSummaryToTelegram(shift, info.ShiftId);
            if (!_viewModel.Basket.IsBusy)
                PosDialogHost.Show(new ShiftDetailsDialog(shift), this);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автозакрытие сервером: окно Z/сводка не показаны: {ex.Message}", "SHIFT");
        }
    }

    /// <summary>2026-10-04: очередь дослана после аварии — остаток смены с сервера уже включает эти
    /// чеки; новый запрос остатка заменяет их учёт в шапке (см. OfflineQueueCash).</summary>
    private void OnQueueFlushed(int sent, int left)
    {
        if (sent > 0)
            Dispatcher.UIThread.Post(() => _ = RefreshShiftBalanceQuietAsync());
    }
    private void OnViewModelStateChanged(object? sender, EventArgs e) =>
        ScheduleApplicationStateSave();

    private void OnMarketSphereChanged() =>
        Dispatcher.UIThread.Post(() => ApplyMarketSphereToCatalog(fromSettings: true));

    /// <summary>Сфера «Услуги» (Настройки → Операции): каталог открывается на вкладке «Услуги» —
    /// при запуске и сразу после переключения. Уход из этой сферы возвращает на «Все товары».</summary>
    private void ApplyMarketSphereToCatalog(bool fromSettings)
    {
        var catalog = _viewModel.Catalog;
        if (MarketSpheres.IsServices)
            catalog.SelectedTabIndex = CatalogPanelViewModel.ServicesTabIndex;
        else if (fromSettings && catalog.SelectedTabIndex == CatalogPanelViewModel.ServicesTabIndex)
            catalog.SelectedTabIndex = 0;
    }

    private int _busyRefreshScheduled;

    /// <summary>2026-10-30 (приёмка 1.17.65, «Важно» 2): сервер ответил 429 при сверке смены — состояние смены и кассы остаётся прежним, а сверка повторяется
    /// после паузы сервера (один отложенный повтор за раз, не штурм).</summary>
    private void ScheduleShiftRefreshAfterBusy()
    {
        if (Interlocked.Exchange(ref _busyRefreshScheduled, 1) == 1)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ApiThrottle.RemainingBlock + TimeSpan.FromSeconds(3), _windowCts.Token).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() => RefreshShiftStateAsync(_windowCts.Token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Повтор сверки смены после «Сервер занят» не удался: {ex.Message}", "SHIFT");
            }
            finally
            {
                Interlocked.Exchange(ref _busyRefreshScheduled, 0);
            }
        });
    }

    /// <summary>2026-11-06 (шаг 32, 20.3): сверка смены на запуске. Сервер ответил быстро — всё как раньше. Медленный сервер (список касс, смены и остаток — до 6 с каждый): если на этом ПК сохранена
    /// открытая смена ЭТОГО кассира (не старше суток, не стоит в очереди закрытия), окно открывается по сохранённому состоянию через <see cref="StartupShiftWait"/>, а ТА ЖЕ сверка (она не прерывается)
    /// сама исправляет экран, когда сервер ответит. Нет сохранённой смены этого кассира — ждём сервер полностью, как раньше. Продажа без связи со сменой и так идёт по сохранённому состоянию, а оплата перед
    /// отправкой проверяет смену на сервере (EnsureShiftBeforePayment) — новых денежных путей нет.</summary>
    private async Task RefreshShiftStateAtStartupAsync(CancellationToken cancellationToken)
    {
        var localFirst = !App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous
                         && !ServerOutageMonitor.IsOutage
                         && StartupShiftLocalState.CanShow(OfflinePosStateStore.TryLoad(), PosApp.CurrentUserId, DateTimeOffset.Now);
        if (!localFirst)
        {
            await RefreshShiftStateAsync(cancellationToken).ConfigureAwait(true);
            return;
        }

        // Сохранённая смена возвращается ДО сверки: сверка запоминает смену в начале и не применит свой итог, если смена изменится в её ходе (К2-02).
        if (string.IsNullOrEmpty(PosApp.ActiveShiftId))
            OfflinePosStateStore.RestoreToApp();
        var refresh = RefreshShiftStateAsync(cancellationToken);
        PaymentStartupGate.TrackShiftRefresh(refresh); // 2026-12-11: оплата ждёт итог этой сверки, если окно открылось раньше неё
        var first = StartupShiftWait <= TimeSpan.Zero && !refresh.IsCompleted
            ? (Task)Task.Delay(0, cancellationToken)
            : await Task.WhenAny(refresh, Task.Delay(StartupShiftWait, cancellationToken)).ConfigureAwait(true);
        if (ReferenceEquals(first, refresh))
        {
            await refresh.ConfigureAwait(true);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        PosLogger.Log($"Смена: сервер отвечает медленно (> {StartupShiftWait.TotalSeconds:0} с) — окно открыто по сохранённой смене, сверка с сервером идёт в фоне.", "SHIFT");
        NurMarketKassa.App.SyncToSession(_session);
        _shiftCashBalance = OfflinePosStateStore.ReadShiftCashBalance();
        _viewModel.Toolbar.RefreshUserTitle();
        _viewModel.Toolbar.Status.RefreshFromSession();
        UpdateShiftBalanceUi();
        _viewModel.Toolbar.NotifyShiftStateChanged();
        ObserveStartupShiftRefreshAsync(refresh).FireAndForget("смена: обновление при старте");
    }

    private static async Task ObserveStartupShiftRefreshAsync(Task refresh)
    {
        try
        {
            await refresh.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Смена: фоновая сверка на запуске не удалась: {ex.GetType().Name}: {ex.Message}", "SHIFT");
        }
    }
}
