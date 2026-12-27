// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — закрытие окна, Telegram-бот, сохранение состояния окна, модульные окна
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
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 2026-11-05 (аудит №3, Р3-02): выключение Windows / установщик («--close-quiet») — «Смена не закрыта» не показываем (вопрос без срока,
        // через 15 с процесс убивали). Смена остаётся открытой, состояние сохраняем и выходим; кнопка ✕ пользователя — как раньше.
        if (!_allowMainWindowClose && QuietShutdown.ShouldSkipPrompts(e))
        {
            PosLogger.Log("Закрытие по сигналу системы/установщика: выходим без вопросов, смена остаётся открытой.", "INFO");
            App.ExitWithoutLoginRedirect = true;
        }

        if (!App.ExitWithoutLoginRedirect && !_allowMainWindowClose)
        {
            e.Cancel = true;
            if (_closeFlowActive)
                return;
            _closeFlowActive = true;
            _ = HandleCloseRequestAsync();
            return;
        }

        if (_abandonedBeforeShow)
            return;
        SaveApplicationState();
        try
        {
            _windowCts.Cancel();
        }
        catch (ObjectDisposedException ex)
        {
            PosLogger.Log($"Window cancellation source already disposed: {ex.GetType().Name}", "DEBUG");
        }
    }

    private async Task HandleCloseRequestAsync()
    {
        try
        {
            if (_session.IsShiftOpen)
            {
                var shiftResult = ShiftNotClosedDialog.Prompt(this);
                if (shiftResult == Views.Dialogs.ShiftNotClosedDialogResult.Cancel)
                    return;
                if (shiftResult == Views.Dialogs.ShiftNotClosedDialogResult.CloseShift)
                {
                    // 2026-10-18: без доступа «Смены» — смена остаётся открытой (сказано явно), чек не трогаем.
                    if (!WarnShiftLeftOpenIfDenied())
                    {
                        if (!await ConfirmDiscardUnfinishedReceiptAsync().ConfigureAwait(true))
                            return;

                        await CloseShiftAsync(confirmUnfinishedReceipt: false).ConfigureAwait(true);
                        // 2026-11-01 (К-13, контрольный аудит): «Отмена» в окне закрытия смены или отказ закрытия — смена осталась открытой, выход не продолжаем.
                        if (_session.IsShiftOpen)
                            return;
                    }
                }
            }

            // 2026-09-28, владелец: «открыть кассу, закрыть — потом не откроешь просто так».
            // Крестик окна раньше выходил из учётной записи и стирал сохранённый вход — кассира
            // встречал экран входа с паролем. Теперь крестик = «Выйти на рабочий стол»: программа
            // закрывается, вход сохраняется (если была отмечена «Запомнить меня»). Выйти из
            // учётной записи можно отдельно — «Сменить кассира».
            // 2026-11-06: вход истекает в ближайшие сутки — перед выходом предложить войти заново (согласился — выходим на экран входа вместо закрытия).
            if (await NurMarketKassa.AvaloniaHost.Services.RefreshExpiryPrompt.OfferAsync(this, () => NavigateToLoginAsync()).ConfigureAwait(true))
                return;
            ExitApplication();
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Window close flow canceled.", "DEBUG");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Window close flow failed: {ex}", "ERROR");
            _prompts.ShowError(Tr.T("Не удалось корректно завершить текущую операцию.", "Учурдагы операцияны туура аяктоо мүмкүн болгон жок.", "Could not complete the current operation properly.", "Mevcut işlem düzgün şekilde tamamlanamadı.", "Joriy amalni to'g'ri yakunlab bo'lmadi."));
        }
        finally
        {
            _closeFlowActive = false;
        }
    }

    private TelegramBotPollingService? _telegramBot;
    private DispatcherTimer? _telegramRetryTimer;
    private DispatcherTimer? _shopAlertsFlushTimer;

    private static async Task FlushShopAlertsQuietAsync()
    {
        try { await ShopAlerts.FlushPendingAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Оповещения магазина: досылка очереди не удалась ({ex.GetType().Name}).", "WARNING"); }
    }

    /// <summary>Поднимает опрос команд бота. Вызывается при открытии окна и повторно после
    /// сохранения настроек бота — повторный вызов на уже запущенном опросе безвреден.</summary>
    internal void StartTelegramBot()
    {
        try
        {
            // 2026-09-30, «бот не работает»: бота подключили в программе владельца, а у неё свой файл
            // настроек — касса его не видела и команды никто не слушал. Берём оттуда, если у кассы пусто.
            // 2026-10-01: заказы, подтверждённые покупателем в боте, — в заказы витрины (решение владельца).
            TelegramAiChat.OrderCreator ??= (name, phone, items, comment, token) =>
                App.GetRequiredService<NurMarketKassa.Services.Api.ShowcaseApiService>().CreateBotOrderAsync(name, phone, items, comment, token);
            // 2026-10-02: бот видит размеры и цвета одежды (варианты товара с сервера).
            TelegramAssistant.VariantsLoader ??= (productId, token) => App.CatalogApi.GetProductVariantsAsync(productId, token);
            // 2026-10-02: бот отвечает и про прокат («кто не вернул», «залоги»).
            TelegramAssistant.RentalsLoader ??= (status, token) => App.GetRequiredService<NurMarketKassa.Services.Api.RentalsApi>().ListAsync(status, token);
            // 2026-10-02, владелец: «уведомление о приближении и окончании срока проката — и в боте тоже».
            // Касса шлёт напоминание в Телеграм, даже когда программа владельца закрыта (повтора нет — общий файл).
            RentalDueNotifier.Start(TelegramAssistant.RentalsLoader);
            UserPreferences.AdoptTelegramBotFromOtherApp();
            if (!TelegramBotService.IsConfigured || !UserPreferences.Instance.TelegramCommandsEnabled)
            {
                _telegramBot?.Stop();
                return;
            }

            // 2026-09-28: + новые адреса NurCRM (должники, chat_id клиента, остатки) — BE-03/04/05.
            _telegramBot ??= new TelegramBotPollingService(
                App.GetRequiredService<NurMarketKassa.Services.Api.ISalesApiService>(),
                App.GetRequiredService<NurMarketKassa.Services.Api.IClientsApiService>(),
                App.GetRequiredService<NurMarketKassa.Services.Api.ClientDebtsApiService>());
            _telegramBot.Start();
        }
        catch (Exception ex)
        {
            // Бот — дополнительная функция: его сбой не должен мешать работе кассы.
            PosLogger.Log($"Телеграм-бот: запустить не удалось ({ex.Message}).", "WARNING");
        }
    }

    private IDisposable? _sessionPrompt;
    private IDisposable? _refreshExpiryPrompt;

    private void OnClosed(object? sender, EventArgs e)
    {
        _sessionPrompt?.Dispose();
        _refreshExpiryPrompt?.Dispose();
        _applicationStateService.CancelPendingSave();
        // 2026-10-18, ревью этапа 6: таймер плашки «Продажа прошла» (40 мс) не должен пережить окно.
        SaleDoneBar.Dismiss();
        ServerOutageMonitor.Recovered -= OnServerRecovered;
        ShiftQueueGate.ClosedByServer -= OnQueueShiftClosedByServer; // 2026-12-17
        ShiftCashFlowSync.RefusalNotice -= OnCashFlowRefused; // 2026-12-26
        PermissionRecheck.PermissionsChanged -= OnAccessChangedFromSite; // 2026-12-28: статическое событие держало закрытое окно кассы после смены кассира (утечка, найдена LeakProbe)
        _shiftWatchTimer?.Stop(); // 2026-10-22 (П1)
        StopWorkTimeWatch(); // 2026-11-08: слежение за рабочим временем и бездействием
        StopMidnightShiftWatch(); // 2026-11-28
        _ownerShortcutTimer?.Stop(); // 2026-12-04
        PhoneRequestBar.Stop(); // 2026-12-05
        _balanceRefreshTimer?.Stop(); // 2026-10-27: разовый таймер обновления остатка не должен пережить окно
        ServerOutageMonitor.QueueFlushed -= OnQueueFlushed;
        MarketSpheres.Changed -= OnMarketSphereChanged;
        Tr.LanguageChanged -= OnLanguageChangedShiftBalance;
        TariffGate.PacksChanged -= OnPacksChangedHeaderCash; // 2026-12-07
        PosDataEvents.SalesChanged -= OnPosDataChangedShiftBalance;
        Screens.Changed -= OnCashierScreensChanged;
        _barcodeInputService.BarcodeScanned -= OnBarcodeScanned;
        PosDataEvents.ClientDebtChanged -= OnClientDebtChangedRefreshBalance;
        _telegramRetryTimer?.Stop();
        _telegramBot?.Stop();
        _customerDisplay.CloseForSession();
        _viewModel.Dispose();
        _windowDisposed = true;
        _windowCts.Dispose();
        if (ReferenceEquals(_hostBridge.Window, this))
            _hostBridge.Window = null;
    }

    private void OnCashierScreensChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            // 2026-10-29, Android: «при изменении масштаба/размера выходит ошибка». На Android это событие приходит при каждой смене
            // размера вида (масштаб, плотность, клавиатура), а исключение здесь уходило в общий диалог «Произошла ошибка в программе».
            // Окно кассы на Android и так на весь вид — переставлять его не нужно; остальное — с перехватом и записью в журнал.
            try
            {
                if (!OperatingSystem.IsAndroid())
                    PlaceOnPrimaryScreen();
                if (!CustomerDisplayGate.Active)
                    return;

                _customerDisplay.OpenForSession(this, "смена экранов Windows"); // 2026-10-27: итог пишет сервис
                Activate();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Смена экранов: окно кассы не перестроено: {ex}", "WARNING");
            }
        }, DispatcherPriority.Background);
    }

    private void OnSideMenuBackdropPressed(object? sender, PointerPressedEventArgs e) =>
        _viewModel.CloseSideMenu();

    /// <summary>2026-09-29: щелчок по уведомлению об аварии сервера закрывает его.</summary>
    private void OnOutageToastPressed(object? sender, PointerPressedEventArgs e) =>
        _viewModel.Toolbar.Status.DismissOutageToast();

    /// <summary>2026-09-29: сервер NurCRM снова отвечает — внесения/изъятия, записанные в аварии,
    /// уходят на сервер, остаток смены в шапке обновляется (продажи досылает SyncService).</summary>
    private void OnServerRecovered() =>
        Dispatcher.UIThread.Post(() =>
        {
            // 2026-10-22 (аудит новой сборки, П1): в аварии сервер мог закрыть смену — сверяемся сразу, до запроса остатка.
            _ = CheckShiftOnServerAsync(force: true).ContinueWith(_ => RefreshShiftBalanceQuietAsync(),
                TaskScheduler.FromCurrentSynchronizationContext());
            // 2026-10-27 (В-5): после аварии — и хвосты смен, закрытых за это время (RefreshShiftBalanceQuietAsync при закрытой смене выходит рано).
            ShiftCashFlowSync.PushPendingForOtherShiftsAsync(_session.ActiveShiftId).FireAndForget("смена: досылка кассовых операций");
        });

    private void RestoreApplicationState()
    {
        var state = _applicationStateService.Load();
        _viewModel.Catalog.RestoreState(state.Catalog);
        _viewModel.Basket.RestoreState(state.Basket);

        if (state.CatalogWidth is > 0 && state.CartWidth is > 0)
        {
            // Restore the splitter ratio, not stale pixel widths. Star-sized columns
            // always consume the full window width after maximize/resize.
            CatalogColumn.Width = new GridLength(state.CatalogWidth.Value, GridUnitType.Star);
            CartColumn.Width = new GridLength(state.CartWidth.Value, GridUnitType.Star);
        }
    }

    // 2026-11-13 (Н-1): пока включён учебный режим, состояние кассы (чек) на диск не пишется — учебные товары не должны «восстановиться» после перезапуска.
    private void ScheduleApplicationStateSave()
    {
        if (TrainingMode.IsActive)
            return;
        _applicationStateService.SaveDebounced(CaptureApplicationState);
    }

    private void SaveApplicationState()
    {
        if (TrainingMode.IsActive)
            return;
        _applicationStateService.Save(CaptureApplicationState());
    }

    private ApplicationState CaptureApplicationState() =>
        new()
        {
            // 2026-10-04: в вертикальной раскладке колонки не видны — сохраняем прежнюю пропорцию, а не ширины.
            CatalogWidth = _portraitLayout ? CatalogColumn.Width.Value : MainContentGrid.ColumnDefinitions[0].ActualWidth,
            CartWidth = _portraitLayout ? CartColumn.Width.Value : MainContentGrid.ColumnDefinitions[2].ActualWidth,
            Catalog = _viewModel.Catalog.CaptureState(),
            Basket = _viewModel.Basket.CaptureState(),
        };

    private void ShowModuleWindow<T>() where T : Window
    {
        _viewModel.CloseSideMenu();
        // 2026-11-19 (список владельца, п. 7): раздел уже открыт — повторное нажатие выводит его вперёд, а не открывает второй экземпляр.
        var singletonKey = NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.KeyOf<T>();
        if (NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.TryActivate(singletonKey))
            return;
        var window = App.GetRequiredService<T>();
        // 2026-10-21 (пакет 6, п. 68): немодальное «Некорректные чеки» закрывалось только мышью — Esc закрывает его, как
        // остальные окна (у тех Esc уже свой: IsCancel или обработчик клавиш).
        if (window is IrregularReceiptsWindow)
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && !e.Handled)
                {
                    e.Handled = true;
                    window.Close();
                }
            };
#if !NURANDROID
        // 2026-10-30 (приёмка 1.17.65, блокер 2): модальны по смыслу — «Тех поддержка NurCRM» и «Некорректные чеки» (фон размывается, окно поверх).
        // Остальные разделы (Склад, Продажи, «Приходы в фоне»…) — не модалки: фон не трогаем.
        if (window is RemoteSupportWindow or IrregularReceiptsWindow)
            // 2026-10-31 (приёмка 1.17.68, п. 3): «Тех поддержка» не модальна, пока нет вопроса «Разрешить доступ?» (см. OnNurSessionChanged).
            NurMarketKassa.AvaloniaHost.Views.Dialogs.ModalWindowManager.Track(window, suspended: window is RemoteSupportWindow);
#endif
        window.Show(this);
        NurMarketKassa.AvaloniaHost.Views.Dialogs.WindowSingleton.Register(singletonKey, window);
    }

    private static bool _accessibleNamesRegistered;

    /// <summary>2026-10-21 (пакет 6, п. 68): у кнопок-значков (☰, вид каталога, обновить, ⋮, шапка…) экранный диктор
    /// читал «Avalonia.Controls.PathIcon» — имени не было. Кнопке без своего имени при показе даётся имя из подсказки
    /// (ToolTip) или из подписи внутри (TextBlock, кроме значков шрифта Segoe MDL2). Заданные имена не трогаются.</summary>
    private static void RegisterAccessibleButtonNames()
    {
        if (_accessibleNamesRegistered)
            return;
        _accessibleNamesRegistered = true;
        Control.LoadedEvent.AddClassHandler<Button>((button, _) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetName(button)) || button.Content is string)
                    return;
                var name = ToolTip.GetTip(button) as string;
                if (string.IsNullOrWhiteSpace(name))
                    name = string.Join(" ", Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(button)
                        .OfType<TextBlock>()
                        .Select(t => t.Text?.Trim() ?? "")
                        .Where(t => t.Length > 0 && !t.All(ch => ch is >= '\uE000' and <= '\uF8FF')));
                if (!string.IsNullOrWhiteSpace(name))
                    Avalonia.Automation.AutomationProperties.SetName(button, name.Length > 120 ? name[..120] : name);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Имя кнопки для диктора не задано: {ex.Message}", "UI");
            }
        });
    }
}
