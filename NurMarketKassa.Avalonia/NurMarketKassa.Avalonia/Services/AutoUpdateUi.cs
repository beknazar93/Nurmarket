using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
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
    }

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
                    "Hozir yangilab bo'lmaydi: chekda mahsulotlar bor, to'lov ketmoqda yoki yuborilmagan sotuvlar bor. Yangilanish keyinroq o'rnatiladi."), warning: true);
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
                "Güncelleme arka planda indiriliyor — çalışmanıza engel olmaz.", "Yangilanish fonda yuklanmoqda — ishga xalaqit bermaydi."));
            var ok = await c.EnsureDownloadedAsync(null, manual: true).ConfigureAwait(true);
            if (!ok || c.DownloadedVersion is not { } version)
            {
                MainStatusViewModel.TryShowInfoToast(Tr.T("Не удалось скачать обновление. Попробуйте ещё раз позже или в Настройки → Обновления.",
                    "Жаңыртууну жүктөө мүмкүн болгон жок. Кийинчерээк же Жөндөөлөр → Жаңыртуулар аркылуу кайра аракет кылыңыз.",
                    "Could not download the update. Try again later or in Settings → Updates.",
                    "Güncelleme indirilemedi. Daha sonra veya Ayarlar → Güncellemeler'den tekrar deneyin.",
                    "Yangilanishni yuklab bo'lmadi. Keyinroq yoki Sozlamalar → Yangilanishlar orqali qayta urinib ko'ring."), warning: true);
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
