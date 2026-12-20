// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — проверка подписки при запуске и в сеансе, офлайн-льгота, «Что нового»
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
    /// <summary>После обновления кассы (текущая версия отличается от той, что кассир уже
    /// видел) один раз показывает список изменений. На самой первой установке ничего не
    /// показывает — просто запоминает версию.
    ///
    /// ВАЖНО: вызывать только когда окно уже видимо (например из OnLoaded) — ShowDialog с
    /// owner, который ещё не показан, бросает "Cannot show window with non-visible owner" и
    /// раньше валил весь InitializeApplicationAsync (окно кассы вызывало этот метод до Show()),
    /// из-за чего _appInitialized оставался false и дальнейшие окна (Клиенты, Оплата долга)
    /// оставались нерабочими. Обёрнуто в try/catch на случай новых похожих ошибок в будущем —
    /// показ списка изменений не должен ронять запуск кассы.</summary>
    private void ShowWhatsNewIfUpdated()
    {
        try
        {
            var currentVersion = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
                ?? System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString()
                ?? "";
            if (string.IsNullOrEmpty(currentVersion))
                return;

            var prefs = UserPreferences.Instance;
            var alreadySeen = prefs.LastSeenAppVersion;
            prefs.LastSeenAppVersion = currentVersion;
            prefs.SaveToDisk();

            if (string.IsNullOrEmpty(alreadySeen) || alreadySeen == currentVersion)
                return;

            PosMessageBox.Show(
                this,
                Tr.T(
                    $"Версия {currentVersion}. Что изменилось:\n\n{AppChangelog.LatestAsBulletedText()}",
                    $"Версия {currentVersion}. Эмне өзгөрдү:\n\n{AppChangelog.LatestAsBulletedText()}",
                    $"Version {currentVersion}. What's new:\n\n{AppChangelog.LatestAsBulletedText()}",
                    $"Sürüm {currentVersion}. Neler değişti:\n\n{AppChangelog.LatestAsBulletedText()}",
                    $"Versiya {currentVersion}. Nimalar o'zgardi:\n\n{AppChangelog.LatestAsBulletedText()}"),
                Tr.T("Касса обновлена", "Касса жаңыртылды", "Till updated", "Kasa güncellendi", "Kassa yangilandi"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ShowWhatsNewIfUpdated failed (non-fatal): {ex}", "WARNING");
        }
    }

    /// <summary>Показывает предупреждение (близко к окончанию оплаты) или блокирует вход
    /// (подписка уже просрочена). Возвращает false, если кассу открывать нельзя.</summary>
    private bool ProceedPastSubscriptionCheck(SubscriptionStatus subscription)
    {
        if (subscription.IsExpired)
        {
            // 2026-11-30 (задача H): без окна-«ошибки» и браузера — только помечаем причину; запуск (App) / окно входа (LoginWindow) показывают экран входа
            // с текстом «Срок подписки истёк …». Блокировать вход обязаны всегда — раньше исключение из PosAlertDialog.Show (owner ещё не виден)
            // уходило в общий catch выше по стеку и проверка тихо пропускалась (касса открывалась на просроченном аккаунте); теперь диалога нет.
            NurMarketKassa.AvaloniaHost.Services.SubscriptionLoginGate.Block(subscription);
            return false;
        }

        // 2026-12-19 (решение владельца: льгота 3 дня): срок кончился, но касса работает ещё до конца 3-го дня — заметное предупреждение, нажатие → оплата.
        if (subscription.InGrace)
        {
            PosLogger.Log($"Subscription grace: end_date={subscription.EndDate:yyyy-MM-dd}, graceDaysLeft={subscription.GraceDaysLeft}", "WARNING");
            var graceRoute = NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Route();
            ShowSubscriptionAlertSafe(GraceTitle(),
                WithPayHint(NurMarketKassa.Services.Billing.BillingAccess.GraceText(subscription.EndDate, subscription.GraceDaysLeft), graceRoute),
                PosAlertKind.Warning,
                buttonText: Tr.T("Продолжить", "Улантуу", "Continue", "Devam", "Davom etish"),
                onMessageClick: graceRoute == NurMarketKassa.Services.Billing.SubscriptionPayRoute.OpenPayment ? () => NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(null) : null);
        }
        else if (subscription.IsNearExpiry)
        {
            PosLogger.Log(
                $"Subscription near expiry: end_date={subscription.EndDate:yyyy-MM-dd}, daysRemaining={subscription.DaysRemaining}",
                "WARNING");
            var payRoute = NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Route(); // 2026-12-17: нажатие на сообщение — оплата тарифа (владельцу/админу) или «Попросите владельца…» (кассиру)
            ShowSubscriptionAlertSafe(
                Tr.T("Скоро истекает подписка", "Жазылуунун мөөнөтү жакында бүтөт", "Subscription expiring soon", "Abonelik yakında sona eriyor", "Obuna tez orada tugaydi"),
                WithPayHint(Tr.T(
                    $"Подписка NurCRM истекает {subscription.EndDate:dd.MM.yyyy} (осталось {subscription.DaysRemaining} дн.).\n" +
                    "Пожалуйста, оплатите абонентскую плату заранее.",
                    $"NurCRM жазылуусунун мөөнөтү {subscription.EndDate:dd.MM.yyyy} бүтөт ({subscription.DaysRemaining} күн калды).\n" +
                    "Абоненттик төлөмдү мөөнөтүнөн мурда төлөңүз.", $"Your NurCRM subscription expires on {subscription.EndDate:dd.MM.yyyy} ({subscription.DaysRemaining} days left).\nPlease pay the subscription fee in advance.", $"NurCRM aboneliğiniz {subscription.EndDate:dd.MM.yyyy} tarihinde sona eriyor (kalan gün: {subscription.DaysRemaining}).\nLütfen abonelik ücretini önceden ödeyin.", $"NurCRM obunasi muddati tugaydi: {subscription.EndDate:dd.MM.yyyy} ({subscription.DaysRemaining} kun qoldi).\nIltimos, abonent to'lovini oldindan to'lang."), payRoute),
                PosAlertKind.Warning,
                buttonText: Tr.T("Пропустить", "Өткөрүп жиберүү", "Skip", "Atla", "O'tkazib yuborish"),
                onMessageClick: payRoute == NurMarketKassa.Services.Billing.SubscriptionPayRoute.OpenPayment ? () => NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(null) : null);
        }

        return true;
    }

    private static string GraceTitle() => Tr.T("Подписка закончилась", "Жазылуу бүттү", "Subscription ended", "Abonelik bitti", "Obuna tugadi");

    /// <summary>2026-12-17: к сообщению о сроке подписки — строка «Нажмите на это сообщение — откроется оплата» (владельцу/админу) или «Попросите владельца оплатить тариф» (кассиру).</summary>
    private static string WithPayHint(string message, NurMarketKassa.Services.Billing.SubscriptionPayRoute route)
    {
        var hint = NurMarketKassa.Services.Billing.BillingAccess.ClickHintText(route);
        return hint.Length == 0 ? message : message + "\n\n" + hint;
    }

    /// <summary>owner=null (не this): на этапе InitializeApplicationAsync, вызванном ДО
    /// mainWindow.Show() (из LoginWindow или автологина при старте), это окно ещё не видимо —
    /// ShowDialog(this) бросает "Cannot show window with non-visible owner". PosDialogHost
    /// с owner=null сам находит текущее видимое окно (splash/логин/касса) через
    /// desktop.MainWindow. Обёрнуто в try/catch, чтобы сбой показа диалога никогда не мешал
    /// вызывающему коду (в первую очередь — блокировке просроченного аккаунта).</summary>
    private static void ShowSubscriptionAlertSafe(string title, string message, PosAlertKind kind, string buttonText, Action? onMessageClick = null)
    {
        try
        {
            PosAlertDialog.Show(null, title, message, kind, buttonText, onMessageClick: onMessageClick);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Subscription alert dialog failed: {ex}", "WARNING");
        }
    }

    /// <summary>Фоновый мониторинг срока подписки компании во время активной работы кассы —
    /// работает и офлайн (см. CompanyInfoService.GetCachedSubscriptionStatus), пока не истечёт
    /// _windowCts (окно закрывается/выходим на логин). Отдельно от разового показа в
    /// ProceedPastSubscriptionCheck: тот срабатывает только при входе, этот — постоянно.</summary>
    private async Task MonitorSubscriptionAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(SubscriptionCheckInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (ct.IsCancellationRequested)
                break;

            // 2026-11-06 (Б2-1): страховка — компания так и не загрузилась (старт без связи, сбой запроса): перезапрашиваем на каждом такте (не чаще раза в 10 с, один запрос).
            if (CompanyInfoService.LastCompany is null)
                _ = CompanyInfoService.EnsureLoadedAsync(App.AuthApi, TimeSpan.FromSeconds(10));

            SubscriptionStatus? status;
            try
            {
                status = CompanyInfoService.GetCachedSubscriptionStatus();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Subscription monitor check failed: {ex}", "WARNING");
                continue;
            }

            if (status is null)
                continue;

            // Живой пересчёт (выше) не ходит на сервер — если подписку продлили (оплатили),
            // локальный кэш об этом не узнает сам. Пока подписка близка к концу, периодически
            // спрашиваем сервер заново; в последний час — гораздо чаще, чтобы факт оплаты
            // подхватился быстро, а не оставался "залипшим" до следующего входа.
            if (!status.IsExpired && (status.IsNearExpiry || status.InGrace)) // 2026-12-19: и в льготные дни — оплату подхватываем быстро
            {
                var syncNow = DateTimeOffset.Now;
                var syncInterval = status.EndDate - syncNow <= SubscriptionServerSyncUrgentThreshold
                    ? SubscriptionServerSyncIntervalUrgent
                    : SubscriptionServerSyncIntervalNormal;
                var dueForSync = _lastSubscriptionServerSyncAt is not { } lastSync || syncNow - lastSync >= syncInterval;
                if (dueForSync)
                {
                    _lastSubscriptionServerSyncAt = syncNow;
                    try
                    {
                        var refreshed = await CompanyInfoService.RefreshAsync(App.AuthApi, ct).ConfigureAwait(true);
                        if (refreshed != null)
                            status = refreshed;
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Subscription server sync failed: {ex}", "WARNING");
                    }
                }
            }

            if (status.IsExpired)
            {
                if (_subscriptionExpiryHandled)
                    continue;
                // 2026-12-19 (аудит тарифов): срок и льгота кончились, а смена открыта — НЕ выкидываем посреди смены: предупреждение (раз в 15 мин) и ждём закрытия смены;
                // как только смена закрыта, следующий такт выходит на экран входа как раньше. Продажу внезапно не блокируем.
                if (_session.IsShiftOpen)
                {
                    var nowOpen = DateTimeOffset.Now;
                    if (_lastSubscriptionAlertAt is { } lastOpen && nowOpen - lastOpen < SubscriptionAlertInterval)
                        continue;
                    _lastSubscriptionAlertAt = nowOpen;
                    var stillExpired = await NurMarketKassa.AvaloniaHost.Services.SubscriptionLoginGate.ExpiredAfterServerCheckAsync(App.AuthApi, ct).ConfigureAwait(true);
                    if (stillExpired is null)
                        continue; // оплатили — не пугаем
                    try
                    {
                        var openRoute = NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Route();
                        PosLogger.Log("Subscription expired, shift is open — не выходим посреди смены, показываем предупреждение.", "WARNING");
                        await PosAlertDialog.ShowAsync(
                            this,
                            GraceTitle(),
                            WithPayHint(NurMarketKassa.Services.Billing.BillingAccess.ExpiredOpenShiftText(stillExpired.EndDate), openRoute),
                            PosAlertKind.Warning,
                            buttonText: Tr.T("Продолжить", "Улантуу", "Continue", "Devam", "Davom etish"),
                            onMessageClick: openRoute == NurMarketKassa.Services.Billing.SubscriptionPayRoute.OpenPayment ? () => NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(this) : null).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Subscription expired-with-shift dialog failed: {ex}", "WARNING");
                    }
                    continue;
                }
                // 2026-11-30 (задача H): перед выходом — сверка с сервером (оплатили — не выкидываем по старой дате; сервер недоступен — решаем по сохранённой).
                var confirmed = await NurMarketKassa.AvaloniaHost.Services.SubscriptionLoginGate.ExpiredAfterServerCheckAsync(App.AuthApi, ct).ConfigureAwait(true);
                if (confirmed is null)
                    continue;
                _subscriptionExpiryHandled = true;

                await HandleSubscriptionExpiredDuringSessionAsync(confirmed).ConfigureAwait(true);
                return;
            }

            if (!status.IsNearExpiry && !status.InGrace)
                continue;

            // Последние 3 часа до истечения — здесь уже держит внимание постоянный отсчёт
            // в статус-баре (MainStatusViewModel.SubscriptionCountdownText), периодическая
            // модалка поверх него была бы лишней. В льготные дни (после срока) отсчёта нет — модалка нужна.
            if (!status.InGrace && status.EndDate - DateTimeOffset.Now <= SubscriptionModalCutoff)
                continue;

            var now = DateTimeOffset.Now;
            // 2026-12-19: частота окна — по ступени единого правила напоминаний (7 дней — раз в 12 ч, 3 — раз в 4 ч, последний день и льгота — раз в 15 мин).
            var alertInterval = status.InGrace ? SubscriptionAlertInterval : NurMarketKassa.Services.Billing.BillingAccess.ReminderInterval(NurMarketKassa.Services.Billing.BillingAccess.ReminderStep(status.EndDate, now));
            if (_lastSubscriptionAlertAt is { } lastAlert && now - lastAlert < alertInterval)
                continue;

            _lastSubscriptionAlertAt = now;
            try
            {
                var payRoute = NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Route(); // 2026-12-17: нажатие на сообщение — оплата тарифа (владельцу/админу) или «Попросите владельца…» (кассиру)
                if (status.InGrace)
                {
                    await PosAlertDialog.ShowAsync(
                        this,
                        GraceTitle(),
                        WithPayHint(NurMarketKassa.Services.Billing.BillingAccess.GraceText(status.EndDate, status.GraceDaysLeft), payRoute),
                        PosAlertKind.Warning,
                        buttonText: Tr.T("Продолжить", "Улантуу", "Continue", "Devam", "Davom etish"),
                        onMessageClick: payRoute == NurMarketKassa.Services.Billing.SubscriptionPayRoute.OpenPayment ? () => NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(this) : null).ConfigureAwait(true);
                    continue;
                }
                await PosAlertDialog.ShowAsync(
                    this,
                    Tr.T("Скоро истекает подписка", "Жазылуунун мөөнөтү жакында бүтөт", "Subscription expiring soon", "Abonelik yakında sona eriyor", "Obuna tez orada tugaydi"),
                    WithPayHint(Tr.T(
                        $"Подписка NurCRM истекает {status.EndDate:dd.MM.yyyy} (осталось {status.DaysRemaining} дн.).\n" +
                        "Пожалуйста, оплатите абонентскую плату.",
                        $"NurCRM жазылуусунун мөөнөтү {status.EndDate:dd.MM.yyyy} бүтөт ({status.DaysRemaining} күн калды).\n" +
                        "Абоненттик төлөмдү төлөңүз.", $"Your NurCRM subscription expires on {status.EndDate:dd.MM.yyyy} ({status.DaysRemaining} days left).\nPlease pay the subscription fee.", $"NurCRM aboneliğiniz {status.EndDate:dd.MM.yyyy} tarihinde sona eriyor (kalan gün: {status.DaysRemaining}).\nLütfen abonelik ücretini ödeyin.", $"NurCRM obunasi muddati tugaydi: {status.EndDate:dd.MM.yyyy} ({status.DaysRemaining} kun qoldi).\nIltimos, abonent to'lovini to'lang."), payRoute),
                    PosAlertKind.Warning,
                    buttonText: Tr.T("Пропустить", "Өткөрүп жиберүү", "Skip", "Atla", "O'tkazib yuborish"),
                    onMessageClick: payRoute == NurMarketKassa.Services.Billing.SubscriptionPayRoute.OpenPayment ? () => NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(this) : null).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Subscription reminder dialog failed: {ex}", "WARNING");
            }
        }
    }

    /// <summary>Подписка истекла прямо во время работы кассы (не только при входе) — по
    /// требованию: автоматически сохранить текущий чек (без подтверждений) и сразу выйти
    /// на экран входа с текстом «Срок подписки истёк …» (2026-11-30, задача H: сохранённый вход не стирается — после продления войти можно без
    /// перезапуска; раньше экран входа не говорил, почему кассира выкинуло, а при следующем входе показывалось окно-«ошибка»).</summary>
    private async Task HandleSubscriptionExpiredDuringSessionAsync(SubscriptionStatus status)
    {
        PosLogger.Log("Subscription expired during active session — auto-saving cart and forcing logout.", "WARNING");
        try
        {
            if (_viewModel.Basket.HasItems)
            {
                try
                {
                    await _viewModel.Basket.DeferCartAsync().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Auto-defer cart on subscription expiry failed: {ex}", "ERROR");
                }
            }

            NurMarketKassa.ViewModels.AuthViewModel.StartupNotice = NurMarketKassa.AvaloniaHost.Services.SubscriptionLoginGate.Text(status.EndDate);
            await NavigateToLoginAsync(keepSavedLogin: true).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Forced logout on subscription expiry failed: {ex}", "ERROR");
        }
    }

    /// <summary>2026-09-09: 60-часовой потолок офлайн-работы для обычного (не автономного,
    /// NurCRM) режима — та же схема, что MonitorSubscriptionAsync/HandleSubscriptionExpiredDuring
    /// SessionAsync выше: пока идёт офлайн-работа, OnlineContactTracker.LastSuccessUtc не
    /// обновляется (нет ни одного успешного ответа сервера — см. NurMarketApiClient.SendOnceAsync);
    /// если пауза превысила лимит — принудительный выход на экран входа, где следующая попытка
    /// офлайн-входа получит отказ от OnlineOfflineAuthenticationService.OfflineOrExpiredAsync.
    /// TODO: когда появится автономный (ключ-активированный) режим — этот монитор должен
    /// пропускаться, пока активна именно автономная сессия (там офлайн без лимита — в этом весь
    /// смысл автономного режима).</summary>
    private async Task MonitorOfflineGraceAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(OfflineGraceCheckInterval);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (ct.IsCancellationRequested)
                break;

            var lastSuccess = OnlineContactTracker.LastSuccessUtc;
            if (lastSuccess is null)
                continue;

            if (DateTime.UtcNow - lastSuccess.Value <= OfflineAuthSessionStore.MaxOfflineDuration)
                continue;

            if (_offlineGraceExceededHandled)
                continue;
            _offlineGraceExceededHandled = true;

            await HandleOfflineGraceExceededDuringSessionAsync().ConfigureAwait(true);
            return;
        }
    }

    private async Task HandleOfflineGraceExceededDuringSessionAsync()
    {
        PosLogger.Log("Offline grace period (60h) exceeded during active session — auto-saving cart and forcing logout.", "WARNING");
        try
        {
            if (_viewModel.Basket.HasItems)
            {
                try
                {
                    await _viewModel.Basket.DeferCartAsync().ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Auto-defer cart on offline-grace exceed failed: {ex}", "ERROR");
                }
            }

            await NavigateToLoginAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Forced logout on offline-grace exceed failed: {ex}", "ERROR");
        }
    }
}
