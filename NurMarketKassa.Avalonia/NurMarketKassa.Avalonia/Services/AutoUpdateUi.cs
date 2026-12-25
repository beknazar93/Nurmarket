using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-16 (аудит 16.12, п. 2.2а, автообновление): окна и подсказки автообновления — вопрос «Установить сейчас?» после закрытия смены и по значку в шапке.
/// Решает, можно ли сейчас ставить, <see cref="AutoUpdateGate"/>; здесь только экран. Ничего не ставит посреди чека, при открытой оплате/окне или неотправленной очереди.</summary>
internal static class AutoUpdateUi
{
    private static bool _asking; // только поток интерфейса

    /// <summary>Подписка на «смена закрыта» (вызывается один раз при старте).</summary>
    public static void Install(AutoUpdateCoordinator? coordinator)
    {
        if (coordinator is null)
            return;
        coordinator.OfferRequested += () => Dispatcher.UIThread.Post(() => _ = OfferAfterShiftCloseAsync(coordinator));
        StartQuietInstallWatch(coordinator);
    }

    // 2026-12-17 (клиенты не закрывают смену и не выходят из кассы — обновление до них не доходило): раз в минуту смотрим, не наступил ли тихий момент
    // (пакет ждёт ≥ 24 ч, нет ввода ≥ 10 мин, чек пуст, окон и отправки нет). Тогда — окно с отсчётом 30 с и «Позже»; на нуле касса ставит обновление и перезапускается.
    // Смена хранится на сервере (после запуска касса читает её оттуда), отложенные чеки и очередь неотправленного — на диске, поэтому ничего не теряется.
    private static DispatcherTimer? _quietTimer;
    private const int QuietCountdownSeconds = 30;

    private static void StartQuietInstallWatch(AutoUpdateCoordinator c)
    {
        if (_quietTimer is not null || !c.Supported)
            return;
        _quietTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _quietTimer.Tick += (_, _) => _ = QuietInstallTickAsync(c);
        _quietTimer.Start();
    }

    private static async Task QuietInstallTickAsync(AutoUpdateCoordinator c)
    {
        if (_asking)
            return;
        try
        {
            if (MainWindowOrNull() is not { } owner || !c.IsQuietInstallMoment(AnyDialogOpen(), SyncCenter.InputIdle()))
                return;
            _asking = true;
            try
            {
                var version = c.DownloadedVersion;
                PosLogger.Log($"Автообновление: тихий момент (пакет {version} ждёт ≥ 24 ч, касса простаивает) — показываю окно с отсчётом {QuietCountdownSeconds} с.", "UPDATE");
                var dlg = new PosConfirmDialog(Title, ReadyText(version), Tr.T("Установить", "Орнотуу", "Install", "Yükle", "O'rnatish"),
                    Tr.T("Позже", "Кийинчерээк", "Later", "Sonra", "Keyinroq"), PosConfirmAccent.Primary, enterCancels: true);
                dlg.StartCountdown(QuietCountdownSeconds, s => CountdownText(version, s),
                    s => Tr.T($"Установить ({s})", $"Орнотуу ({s})", $"Install ({s})", $"Yükle ({s})", $"O'rnatish ({s})"));
                var yes = await PosDialogHost.ShowModalAsync(dlg, owner).ConfigureAwait(true) == true;
                if (!yes)
                {
                    c.PostponeQuietInstall();
                    PosLogger.Log("Автообновление: тихая установка отложена кассиром («Позже»).", "UPDATE");
                    return;
                }
                // Пока шёл отсчёт, мог начаться приход в фоне или появиться окно — перепроверяем.
                if (!AutoUpdateGate.CanInstallNow(c.BuildContext(dialogOpen: AnyDialogOpen())))
                {
                    c.PostponeQuietInstall();
                    PosLogger.Log("Автообновление: тихая установка не состоялась — за время отсчёта появились дела (приход, окно, чек).", "UPDATE");
                    return;
                }
                c.InstallNowAndRestart();
            }
            finally
            {
                _asking = false;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: тихая установка не удалась: {ex.Message}", "WARNING");
        }
    }

    private static string CountdownText(string? version, int seconds) => Tr.T(
        $"Обновление {version} готово, касса простаивает. Установка через {seconds} с, касса перезапустится. Смена и отложенные чеки сохранятся. «Позже» — отложить.",
        $"{version} жаңыртуусу даяр, касса бош турат. {seconds} секундадан кийин орнотулат, касса кайра ачылат. Смена жана кечиктирилген чектер сакталат. «Кийинчерээк» — кечеңдетүү.",
        $"Update {version} is ready and the till is idle. Installing in {seconds} s, the till will restart. The shift and held receipts are kept. «Later» postpones it.",
        $"{version} güncellemesi hazır, kasa boşta. {seconds} sn sonra kurulacak, kasa yeniden başlayacak. Vardiya ve bekletilen fişler korunur. «Sonra» — ertele.",
        $"{version} yangilanishi tayyor, kassa bo'sh turibdi. {seconds} soniyadan keyin o'rnatiladi, kassa qayta ishga tushadi. Smena va kechiktirilgan cheklar saqlanadi. «Keyinroq» — kechiktirish.");

    private static Window? MainWindowOrNull() =>
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { IsVisible: true } w ? w : null;

    /// <summary>Открыто окно поверх кассы (оплата, возврат, отчёт смены…): у диалогов есть владелец. Окно экрана покупателя и подобные без владельца не считаются.</summary>
    private static bool AnyDialogOpen() =>
        (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .Any(w => w.IsVisible && w.Owner is not null) ?? false;

    private static string ReadyText(string? version) => Tr.T(
        $"Обновление {version} готово. Установить сейчас (касса перезапустится)?",
        $"{version} жаңыртуусу даяр. Азыр орнотолубу (касса кайра ачылат)?",
        $"Update {version} is ready. Install now (the till will restart)?",
        $"{version} güncellemesi hazır. Şimdi yüklensin mi (kasa yeniden başlatılacak)?",
        $"{version} yangilanishi tayyor. Hozir o'rnatilsinmi (kassa qayta ishga tushadi)?");

    private static string Title => Tr.T("Обновление кассы", "Кассаны жаңыртуу", "Till update", "Kasa güncellemesi", "Kassani yangilash");

    /// <summary>После закрытия смены: подождать, пока закроются окна отчёта, и один раз ненавязчиво спросить. Не вышло за ~2 минуты — молча отложить до следующего раза.</summary>
    private static async Task OfferAfterShiftCloseAsync(AutoUpdateCoordinator c)
    {
        if (_asking)
            return;
        try
        {
            for (var attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(attempt == 0 ? 3000 : 10000).ConfigureAwait(true);
                if (!c.IsDownloaded)
                    return;
                var owner = MainWindowOrNull();
                if (owner is null || !AutoUpdateGate.ShouldOfferAfterShiftClose(c.BuildContext(dialogOpen: AnyDialogOpen())))
                    continue;

                await AskAndInstallAsync(c, owner).ConfigureAwait(true);
                return;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: вопрос после закрытия смены не показан: {ex.Message}", "WARNING");
        }
    }

    private static async Task AskAndInstallAsync(AutoUpdateCoordinator c, Window owner)
    {
        if (_asking)
            return;
        _asking = true;
        try
        {
            var yes = await PosDialogs.ConfirmYesNoModalAsync(owner, ReadyText(c.DownloadedVersion), Title,
                confirmText: Tr.T("Установить", "Орнотуу", "Install", "Yükle", "O'rnatish"),
                cancelText: Tr.T("Позже", "Кийинчерээк", "Later", "Sonra", "Keyinroq"),
                enterCancels: true).ConfigureAwait(true);
            if (!yes)
                return;

            // Пока кассир думал, мог появиться чек или окно оплаты — перепроверяем и не ставим.
            if (!AutoUpdateGate.CanInstallNow(c.BuildContext(dialogOpen: AnyDialogOpen())))
            {
                MainStatusViewModel.TryShowInfoToast(Tr.T(
                    "Сейчас обновить нельзя: в чеке есть товары, идёт оплата или есть неотправленные продажи. Обновление встанет позже.",
                    "Азыр жаңыртууга болбойт: чекте товарлар бар, төлөм жүрүп жатат же жөнөтүлбөгөн сатуулар бар. Жаңыртуу кийинчерээк орнотулат.",
                    "Can't update right now: the receipt has items, a payment is in progress or sales are not sent yet. The update will install later.",
                    "Şu an güncellenemez: fişte ürün var, ödeme sürüyor veya gönderilmemiş satışlar var. Güncelleme daha sonra kurulacak.",
                    "Hozir yangilab bo'lmaydi: chekda mahsulotlar bor, to'lov ketmoqda yoki yuborilmagan sotuvlar mavjud. Yangilanish keyinroq o'rnatiladi."), warning: true);
                return;
            }

            c.InstallNowAndRestart();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: установка не удалась: {ex}", "WARNING");
            PosDialogs.Warning(owner, Tr.T($"Не удалось обновить: {ex.Message}", $"Жаңыртуу мүмкүн болгон жок: {ex.Message}",
                $"Could not update: {ex.Message}", $"Güncellenemedi: {ex.Message}", $"Yangilab bo'lmadi: {ex.Message}"), Title);
        }
        finally
        {
            _asking = false;
        }
    }

    /// <summary>Значок «версия доступна» в шапке. true — обработано здесь (спросили / начали скачивание), false — фонового обновления нет (Linux-архив, запуск из папки, Android): вызывающий
    /// открывает Настройки → Обновления, как раньше. Право на Настройки не требуется: обновление настроек не меняет.</summary>
    public static bool HandleBadgeClick(Window owner, Action<string> onReady)
    {
        var c = App.AppHost?.Services.GetService<AutoUpdateCoordinator>();
        if (c is null || !c.Supported)
            return false;

        if (c.IsDownloaded)
        {
            _ = AskAndInstallAsync(c, owner);
            return true;
        }

        if (c.IsDownloading)
        {
            MainStatusViewModel.TryShowInfoToast(Tr.T("Обновление уже скачивается — значок покажет, когда оно будет готово.",
                "Жаңыртуу жүктөлүп жатат — даяр болгондо белги көрсөтөт.", "The update is already downloading — the icon will show when it is ready.",
                "Güncelleme zaten indiriliyor — hazır olunca simge gösterecek.", "Yangilanish allaqachon yuklanmoqda — tayyor bo'lganda belgi ko'rsatadi."));
            return true;
        }

        _ = DownloadThenAskAsync(c, owner, onReady);
        return true;
    }

    private static async Task DownloadThenAskAsync(AutoUpdateCoordinator c, Window owner, Action<string> onReady)
    {
        try
        {
            MainStatusViewModel.TryShowInfoToast(Tr.T("Скачиваем обновление в фоне — это не мешает работе.",
                "Жаңыртуу фондо жүктөлүүдө — иштөөгө тоскоол болбойт.", "Downloading the update in the background — you can keep working.",
                "Güncelleme arka planda indiriliyor — çalışmanıza engel olmaz.", "Yangilanish fonda yuklanmoqda — bu ishga xalaqit bermaydi."));
            var ok = await c.EnsureDownloadedAsync(null, manual: true).ConfigureAwait(true);
            if (!ok || c.DownloadedVersion is not { } version)
            {
                MainStatusViewModel.TryShowInfoToast(Tr.T("Не удалось скачать обновление. Попробуйте ещё раз позже или в Настройки → Обновления.",
                    "Жаңыртууну жүктөө мүмкүн болгон жок. Кийинчерээк же Жөндөөлөр → Жаңыртуулар аркылуу кайра аракет кылыңыз.",
                    "Could not download the update. Try again later or in Settings → Updates.",
                    "Güncelleme indirilemedi. Daha sonra veya Ayarlar → Güncellemeler'den tekrar deneyin.",
                    "Yangilanishni yuklab bo'lmadi. Keyinroq yoki Sozlamalar → Yangilanishlar orqali yana urinib ko'ring."), warning: true);
                return;
            }

            onReady(version);
            await AskAndInstallAsync(c, owner).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Автообновление: скачивание по значку: {ex.Message}", "WARNING");
        }
    }
}
