using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-05 (просьба владельца): «Контроль удалений» → подтверждение удаления из чека бейджем администратора или владельца.
/// Включает тот, кто управляет защитой магазина (<see cref="ActionGuard.CanChangeProtection"/>); по умолчанию выключено. «QR для подтверждения удалений»
/// администратор или владелец выпускает только себе (роль из профиля) — войти в кассу по нему нельзя.</summary>
public partial class OperationsSettingsView
{
    private void RefreshRemovalBadgeUi()
    {
        // На Android бейдж со сканера окнам не доставляется — настройки там нет.
        RemovalBadgePanel.IsVisible = !OperatingSystem.IsAndroid();
        var prefs = UserPreferences.Instance;
        var canChange = ActionGuard.CanChangeProtection();

        RemovalBadgeCheck.Content = Tr.T("Подтверждать удаление бейджем старшего", "Өчүрүүнү улуунун бейджи менен ырастоо",
            "Approve removals with a senior's badge", "Silmeyi yetkili rozetiyle onayla", "O'chirishni katta xodim beydji bilan tasdiqlash");
        Avalonia.Automation.AutomationProperties.SetName(RemovalBadgeCheck, RemovalBadgeCheck.Content as string);
        RemovalBadgeCheck.IsChecked = prefs.RemovalBadgeApproval;
        RemovalBadgeCheck.IsEnabled = canChange;
        RemovalBadgeDesc.Text = Tr.T(
            "В окне кода доступа или PIN владельца при удалении из чека можно отсканировать бейдж администратора или владельца: его «QR для подтверждения удалений» или бейдж входа из списка магазина. Бейдж проверяется на сервере NurCRM; без связи — только прежний способ, кодом. Новых окон настройка не добавляет: окно появляется, когда задан личный код на удаление из корзины или включён PIN старшего за удаление («Подозрительные операции»).",
            "Чектен өчүрүүдө кирүү коду же ээсинин PIN коду терезесинде администратордун же ээсинин бейджин сканерлесе болот: анын «Өчүрүүнү ырастоо үчүн QR» же дүкөндүн тизмесиндеги кирүү бейджи. Бейдж NurCRM серверинде текшерилет; байланыш жок болсо — мурунку ыкма гана, код менен. Жөндөө жаңы терезе кошпойт: терезе себеттен өчүрүүгө жеке код коюлганда же өчүрүүгө улуунун PIN коду күйгүзүлгөндө («Шектүү операциялар») чыгат.",
            "In the access-code or owner-PIN window for a removal you can scan an administrator's or owner's badge: their “Removal approval QR” or a sign-in badge from the shop's list. The badge is checked on the NurCRM server; without a connection only the usual way, the code, works. The setting adds no new windows: the window appears when a personal cart-removal code is set or the senior's PIN for removals is on (“Suspicious operations”).",
            "Silme için erişim kodu veya sahip PIN'i penceresinde yönetici ya da sahip rozeti okutulabilir: «Silme onayı QR'ı» veya mağaza listesindeki giriş rozeti. Rozet NurCRM sunucusunda doğrulanır; bağlantı yoksa yalnızca eski yöntem, kod, geçerlidir. Ayar yeni pencere eklemez: pencere, sepetten silme için kişisel kod tanımlıysa veya silme için yetkili PIN'i açıksa («Şüpheli işlemler») çıkar.",
            "O'chirishda kirish kodi yoki egasining PIN kodi oynasida administrator yoki egasining beydjini skanerlash mumkin: uning «O'chirishni tasdiqlash QR'i» yoki do'kon ro'yxatidagi kirish beydji. Beydj NurCRM serverida tekshiriladi; aloqa bo'lmasa — faqat odatdagi usul, kod bilan. Sozlama yangi oyna qo'shmaydi: oyna savatdan o'chirishga shaxsiy kod qo'yilganda yoki o'chirishga katta xodim PIN'i yoqilganda («Shubhali operatsiyalar») chiqadi.");
        RemovalBadgeDesc.Text += " " + SharedForAllTillsNote();

        var active = CashierBadgeRegistry.Parse(prefs.RemovalApprovalBadgesJson).Count(r => r.IsActive(DateTimeOffset.UtcNow));
        MyRemovalBadgeButton.Content = Tr.T("Мой QR для подтверждения удалений", "Менин өчүрүүнү ырастоо QR'ым", "My removal approval QR", "Silme onayı QR'ım", "Mening o'chirishni tasdiqlash QR'im");
        MyRemovalBadgeButton.IsVisible = prefs.RemovalBadgeApproval && CanSeeAiKeys; // выпустить себе — только роль owner/admin из профиля
        RevokeRemovalBadgesButton.Content = Tr.T($"Отозвать все такие QR ({active})", $"Мындай QR'лардын баарын жокко чыгаруу ({active})", $"Revoke all such QRs ({active})",
            $"Bu QR'ların tümünü iptal et ({active})", $"Bunday QR'larning barchasini bekor qilish ({active})");
        RevokeRemovalBadgesButton.IsVisible = canChange && active > 0;
        Avalonia.Automation.AutomationProperties.SetName(MyRemovalBadgeButton, MyRemovalBadgeButton.Content as string);
        Avalonia.Automation.AutomationProperties.SetName(RevokeRemovalBadgesButton, RevokeRemovalBadgesButton.Content as string);
        RemovalBadgeButtons.IsVisible = MyRemovalBadgeButton.IsVisible || RevokeRemovalBadgesButton.IsVisible;
    }

    private void RemovalBadge_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = RemovalBadgeCheck.IsChecked == true;
        if (prefs.RemovalBadgeApproval == enabled)
            return;
        if (RefuseNewEnable(RemovalBadgeCheck, enabled)) // 2026-12-12: без покупки «Операций» новый контроль не включается
            return;
        if (!ActionGuard.EnsureCanChangeProtection())
        {
            RemovalBadgeCheck.IsChecked = prefs.RemovalBadgeApproval;
            return;
        }
        prefs.RemovalBadgeApproval = enabled;
        prefs.SaveToDisk();
        PosLogger.Log($"Защита магазина: подтверждение удаления бейджем старшего {(enabled ? "включено" : "выключено")}.", "SECURITY");
        RefreshRemovalBadgeUi();
    }

    private async void MyRemovalBadge_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!CanSeeAiKeys || string.IsNullOrWhiteSpace(App.CurrentUserId) || TopLevel.GetTopLevel(this) is not Window owner)
                return;
            var window = new CashierBadgeWindow(App.CurrentUserId!, App.CurrentUserDisplayName ?? "", null, removalApproval: true);
            await PosDialogHost.ShowAsync(window, owner);
            RefreshRemovalBadgeUi();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR для подтверждения удалений: окно не открылось ({ex.GetType().Name}).", "WARNING");
        }
    }

    private async void RevokeRemovalBadges_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await RevokeAllRemovalBadgesAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"QR для подтверждения удалений: отзыв не выполнен ({ex.GetType().Name}).", "WARNING");
        }
    }

    private async Task RevokeAllRemovalBadgesAsync()
    {
        if (!ActionGuard.EnsureCanChangeProtection() || TopLevel.GetTopLevel(this) is not Window owner)
            return;
        RemovalBadgeStatusText.IsVisible = false;
        if (!SettingsCloudSync.CompanySettingsLoaded || !SettingsCloudSync.CompanySettingsWritable)
        {
            RemovalBadgeStatusText.Text = Tr.T("Отозвать может владелец или администратор, когда настройки магазина получены с сервера.",
                "Дүкөндүн жөндөөлөрү серверден алынганда ээси же администратор жокко чыгара алат.",
                "The owner or an administrator can revoke once the shop settings are received from the server.",
                "Mağaza ayarları sunucudan alınınca sahip veya yönetici iptal edebilir.",
                "Do'kon sozlamalari serverdan olinganda egasi yoki administrator bekor qila oladi.");
            RemovalBadgeStatusText.IsVisible = true;
            return;
        }
        var ok = await PosConfirmDialog.ShowModalAsync(owner,
            Tr.T("Отозвать все QR для подтверждения удалений?", "Өчүрүүнү ырастоо QR'ларынын баары жокко чыгарылсынбы?", "Revoke all removal approval QRs?", "Tüm silme onayı QR'ları iptal edilsin mi?", "Barcha o'chirishni tasdiqlash QR'lari bekor qilinsinmi?"),
            Tr.T("Ни одним из них больше нельзя будет подтвердить удаление. Бейджи входа не меняются.", "Алардын бири менен да өчүрүүнү ырастоого болбой калат. Кирүү бейдждери өзгөрбөйт.",
                "None of them will approve removals any more. Sign-in badges are not changed.", "Hiçbiri artık silmeyi onaylayamaz. Giriş rozetleri değişmez.",
                "Ularning hech biri endi o'chirishni tasdiqlay olmaydi. Kirish beydjlari o'zgarmaydi."),
            Tr.T("Отозвать", "Жокко чыгаруу", "Revoke", "İptal et", "Bekor qilish"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
            PosConfirmAccent.Danger, enterCancels: true);
        if (!ok)
            return;
        var prefs = UserPreferences.Instance;
        var list = CashierBadgeRegistry.Parse(prefs.RemovalApprovalBadgesJson);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var record in list.Where(r => r.RevokedAt is null))
            record.RevokedAt = now;
        prefs.RemovalApprovalBadgesJson = CashierBadgeRegistry.Serialize(list);
        prefs.SaveToDisk();
        PosLogger.Log("Защита магазина: все QR для подтверждения удалений отозваны.", "SECURITY");
        RefreshRemovalBadgeUi();
    }
}
