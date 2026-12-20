using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.ViewModels.Settings;

#nullable enable

namespace NurMarketKassa.AvaloniaHost.Views
{
    // 2026-12-19: часть окна настроек вынесена из PosSettingsWindow.axaml.cs без изменений логики (оптимизация, аудит 19.12).
    public partial class PosSettingsWindow
    {
        /// <summary>2026-11-29: страница выпуска, найденная ручной проверкой (Linux-архив / запуск без установщика) — для кнопки «Скачать».</summary>
        private string? _manualUpdateUrl;

        private void ManualDownload_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_manualUpdateUrl))
                PlatformLauncher.OpenUrl(_manualUpdateUrl);
        }

        /// <summary>2026-11-29: «Как обновить» на Linux — те же шаги, что в README-LINUX.txt.</summary>
        private void ManualHow_Click(object? sender, RoutedEventArgs e) =>
            PosMessageBox.Show(this, ManualUpdateHowText(), Tr.T("Как обновить", "Кантип жаңыртуу", "How to update", "Nasıl güncellenir", "Qanday yangilash"),
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);

        internal static string ManualUpdateHowText() => Tr.T(
            "1. Нажмите «Скачать» и сохраните файл nurmarket-kassa-linux-x64-….tar.gz со страницы выпуска (раздел Assets).\n2. Закройте кассу.\n3. Откройте терминал в папке с файлом и выполните:\nmkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh\n4. Запустите кассу снова. Настройки и данные лежат вне папки программы — они сохранятся.",
            "1. «Жүктөө» баскычын басып, чыгарылыш бетинен (Assets бөлүмү) nurmarket-kassa-linux-x64-….tar.gz файлын сактаңыз.\n2. Кассаны жабыңыз.\n3. Файл турган папкада терминалды ачып, аткарыңыз:\nmkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh\n4. Кассаны кайра ишке киргизиңиз. Жөндөөлөр жана маалымат программа папкасынан тышкары турат — алар сакталат.",
            "1. Press “Download” and save nurmarket-kassa-linux-x64-….tar.gz from the release page (Assets section).\n2. Close the till.\n3. Open a terminal in the folder with the file and run:\nmkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh\n4. Start the till again. Settings and data live outside the program folder — they are kept.",
            "1. «İndir» düğmesine basın ve sürüm sayfasından (Assets bölümü) nurmarket-kassa-linux-x64-….tar.gz dosyasını kaydedin.\n2. Kasayı kapatın.\n3. Dosyanın bulunduğu klasörde terminal açıp çalıştırın:\nmkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh\n4. Kasayı yeniden başlatın. Ayarlar ve veriler program klasörünün dışındadır — korunur.",
            "1. «Yuklab olish» tugmasini bosib, reliz sahifasidan (Assets bo'limi) nurmarket-kassa-linux-x64-….tar.gz faylini saqlang.\n2. Kassani yoping.\n3. Fayl turgan papkada terminalni ochib, bajaring:\nmkdir -p ~/nurmarket && tar -xzf nurmarket-kassa-linux-x64-*.tar.gz -C ~/nurmarket && chmod +x ~/nurmarket/NurMarketKassa.Avalonia ~/nurmarket/*.sh\n4. Kassani qayta ishga tushiring. Sozlamalar va ma'lumotlar dastur papkasidan tashqarida — ular saqlanadi.");

        /// <summary>2026-11-29: текст «Доступна версия X» для обновления вручную (Linux — архив; Windows без установщика — страница выпуска).</summary>
        internal static string ManualUpdateAvailableText(string? version) => OperatingSystem.IsLinux()
            ? Tr.T($"Доступна версия {version}. Обновление на Linux — вручную: скачайте архив, распакуйте в папку программы поверх старой (настройки сохранятся).",
                $"{version} версиясы жеткиликтүү. Linux'та жаңыртуу кол менен: архивди жүктөп, программа папкасына эскисинин үстүнөн чыгарыңыз (жөндөөлөр сакталат).",
                $"Version {version} is available. On Linux the update is manual: download the archive and unpack it over the old one in the program folder (settings are kept).",
                $"{version} sürümü mevcut. Linux'ta güncelleme elle yapılır: arşivi indirin ve program klasörüne eskisinin üzerine çıkarın (ayarlar korunur).",
                $"{version} versiyasi mavjud. Linux'da yangilash qo'lda: arxivni yuklab, dastur papkasiga eskisining ustidan oching (sozlamalar saqlanadi).")
            : Tr.T($"Доступна версия {version}. Эта копия запущена не из установщика, поэтому обновление — вручную: скачайте новую версию на странице выпуска и поставьте поверх (настройки сохранятся).",
                $"{version} версиясы жеткиликтүү. Бул нускадан орнотуучу аркылуу ишке киргизилген эмес, ошондуктан жаңыртуу кол менен: чыгарылыш бетинен жаңы версияны жүктөп, үстүнөн коюңуз (жөндөөлөр сакталат).",
                $"Version {version} is available. This copy is not running from the installer, so the update is manual: download the new version from the release page and install it over this one (settings are kept).",
                $"{version} sürümü mevcut. Bu kopya yükleyiciden çalıştırılmadığı için güncelleme elle yapılır: yeni sürümü sürüm sayfasından indirip üzerine kurun (ayarlar korunur).",
                $"{version} versiyasi mavjud. Bu nusxa o'rnatuvchidan ishga tushirilmagan, shuning uchun yangilash qo'lda: yangi versiyani reliz sahifasidan yuklab, ustidan o'rnating (sozlamalar saqlanadi).");

        private async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is Button btn) btn.IsEnabled = false;
            UpdateNowButton.IsVisible = false;
            ManualUpdatePanel.IsVisible = false;
            _manualUpdateUrl = null;
            UpdateProgressBar.IsVisible = true;
            UpdateProgressBar.IsIndeterminate = true;
            UpdateStatusText.IsVisible = true;
            UpdateStatusText.Text = Tr.T("Проверка обновлений…", "Жаңыртуулар текшерилүүдө…", "Checking for updates…", "Güncellemeler kontrol ediliyor…", "Yangilanishlar tekshirilmoqda…");

            try
            {
                var result = await App.GetRequiredService<IAppUpdateService>()
                    .CheckAsync().ConfigureAwait(true);

                UpdateStatusText.Text = !result.IsConfigured
                    ? Tr.T(
                        "Проверка обновлений не настроена (не задан адрес манифеста).",
                        "Жаңыртууларды текшерүү жөндөлгөн эмес (манифесттин дареги көрсөтүлгөн эмес).",
                        "Update checking is not configured (no manifest address set).",
                        "Güncelleme kontrolü yapılandırılmamış (manifest adresi belirtilmemiş).",
                        "Yangilanishlarni tekshirish sozlanmagan (manifest manzili ko'rsatilmagan).")
                    : result.ManualUpdateUrl is not null && result.IsUpdateAvailable
                        ? ManualUpdateAvailableText(result.LatestVersion)
                    : result.ErrorMessage != null
                        ? Tr.T(
                            $"Не удалось проверить обновления: {result.ErrorMessage}",
                            $"Жаңыртууларды текшерүү мүмкүн болгон жок: {result.ErrorMessage}",
                            $"Couldn't check for updates: {result.ErrorMessage}",
                            $"Güncellemeler kontrol edilemedi: {result.ErrorMessage}",
                            $"Yangilanishlarni tekshirib bo'lmadi: {result.ErrorMessage}")
                        : result.IsUpdateAvailable
                            ? Tr.T(
                                $"Доступна новая версия {result.LatestVersion}.",
                                $"Жаңы версия жеткиликтүү: {result.LatestVersion}.",
                                $"New version {result.LatestVersion} is available.",
                                $"Yeni sürüm mevcut: {result.LatestVersion}.",
                                $"Yangi versiya mavjud: {result.LatestVersion}.")
                            : result.TestingVersion is { } testing
                                ? Tr.T(
                                    $"Версия {testing} сейчас находится в тестировании. По его завершении можно будет обновиться.",
                                    $"{testing} версиясы азыр текшерүүдөн өтүүдө. Текшерүү бүткөндөн кийин жаңыртууга болот.",
                                    $"Version {testing} is currently being tested. You'll be able to update once testing is complete.",
                                    $"{testing} sürümü şu anda test ediliyor. Test tamamlandığında güncelleyebileceksiniz.",
                                    $"{testing} versiyasi hozir sinovdan o'tmoqda. Sinov tugagach yangilash mumkin bo'ladi.")
                                : Tr.T("У вас установлена последняя версия.", "Сизде акыркы версия орнотулган.", "You have the latest version.", "En son sürüm yüklü.", "Sizda eng so'nggi versiya o'rnatilgan.");

                // 2026-11-29: ручное обновление (Linux-архив, запуск без установщика) — вместо «Обновить» кнопки «Скачать» и «Как обновить» (последняя — на Linux).
                var manual = result.ManualUpdateUrl is not null && result.IsUpdateAvailable;
                UpdateNowButton.IsVisible = result.IsUpdateAvailable && !manual;
                if (manual)
                {
                    _manualUpdateUrl = result.ManualUpdateUrl;
                    ManualDownloadButton.Content = Tr.T("Скачать", "Жүктөө", "Download", "İndir", "Yuklab olish");
                    ManualHowButton.Content = Tr.T("Как обновить", "Кантип жаңыртуу", "How to update", "Nasıl güncellenir", "Qanday yangilash");
                    ManualHowButton.IsVisible = OperatingSystem.IsLinux();
                    ManualUpdatePanel.IsVisible = true;
                }
            }
            finally
            {
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.IsVisible = false;
                if (sender is Button b) b.IsEnabled = true;
            }
        }

        private async void UpdateNow_Click(object? sender, RoutedEventArgs e) =>
            await DownloadAndApplyPendingUpdateAsync().ConfigureAwait(true);

        /// <summary>Общий для "Обновить" и "Откат на прошлую версию" код скачивания/установки —
        /// оба случая уже подготовили ожидающий пакет через IAppUpdateService (обычное новое
        /// обновление или PrepareRollback на выбранную прошлую версию).</summary>
        private async Task DownloadAndApplyPendingUpdateAsync()
        {
            var updateService = App.GetRequiredService<IAppUpdateService>();
            CheckUpdateButton.IsEnabled = false;
            UpdateNowButton.IsEnabled = false;
            ShowVersionsButton.IsEnabled = false;
            UpdateProgressBar.IsVisible = true;
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Value = 0;
            UpdateStatusText.IsVisible = true;
            UpdateStatusText.Text = Tr.T("Скачивание обновления… 0%", "Жаңыртуу жүктөлүүдө… 0%", "Downloading update… 0%", "Güncelleme indiriliyor… %0", "Yangilanish yuklab olinmoqda… 0%");

            try
            {
                await updateService.DownloadAsync(percent =>
                {
                    // DownloadUpdatesAsync репортит прогресс с фонового потока Velopack.
                    Dispatcher.UIThread.Post(() =>
                    {
                        UpdateProgressBar.Value = percent;
                        UpdateStatusText.Text = Tr.T($"Скачивание обновления… {percent}%", $"Жаңыртуу жүктөлүүдө… {percent}%", $"Downloading update… {percent}%", $"Güncelleme indiriliyor… %{percent}", $"Yangilanish yuklab olinmoqda… {percent}%");
                    });
                }).ConfigureAwait(true);

                UpdateStatusText.Text = OperatingSystem.IsAndroid()
                    // 2026-10-05: на Android обновление ставит сам Android — окно установки (AndroidApkUpdateService).
                    ? Tr.T("Обновление скачано. Сейчас откроется установка — нажмите «Установить».", "Жаңыртуу жүктөлдү. Азыр орнотуу ачылат — «Орнотуу» басыңыз.",
                        "Update downloaded. The installer will open now — tap “Install”.", "Güncelleme indirildi. Şimdi yükleyici açılacak — «Yükle»ye dokunun.",
                        "Yangilanish yuklab olindi. Hozir o'rnatish ochiladi — «O'rnatish»ni bosing.")
                    : Tr.T("Обновление скачано. Касса сейчас перезапустится…", "Жаңыртуу жүктөлдү. Касса азыр кайра ачылат…", "Update downloaded. The till will now restart…", "Güncelleme indirildi. Kasa şimdi yeniden başlatılacak…", "Yangilanish yuklab olindi. Kassa hozir qayta ishga tushadi…");
                await Task.Delay(1200).ConfigureAwait(true);

                // Не возвращает управление — Velopack завершает процесс изнутри. На Android — возвращает: окно
                // установки открыл Android, кнопки снова доступны.
                updateService.ApplyUpdateAndRestart();
                if (OperatingSystem.IsAndroid())
                {
                    UpdateProgressBar.IsVisible = false;
                    CheckUpdateButton.IsEnabled = true;
                    UpdateNowButton.IsEnabled = true;
                    ShowVersionsButton.IsEnabled = true;
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Update download/apply failed: {ex}", "WARNING");
                UpdateStatusText.Text = Tr.T($"Не удалось обновить: {ServerOutageMonitor.UserText(ex)}", $"Жаңыртуу мүмкүн болгон жок: {ServerOutageMonitor.UserText(ex)}", $"Could not update: {ServerOutageMonitor.UserText(ex)}", $"Güncellenemedi: {ServerOutageMonitor.UserText(ex)}", $"Yangilab bo'lmadi: {ServerOutageMonitor.UserText(ex)}");
                UpdateProgressBar.IsVisible = false;
                CheckUpdateButton.IsEnabled = true;
                UpdateNowButton.IsEnabled = true;
                ShowVersionsButton.IsEnabled = true;
            }
        }

        private async void ShowVersions_Click(object? sender, RoutedEventArgs e)
        {
            // Уже показан — второй клик по той же кнопке сворачивает список обратно,
            // без повторного похода на GitHub.
            if (VersionsListPanel.IsVisible)
            {
                VersionsListPanel.IsVisible = false;
                ShowVersionsButton.Content = Tr.T("Показать версии", "Версияларды көрсөтүү", "Show versions", "Sürümleri göster", "Versiyalarni ko'rsatish");
                return;
            }

            ShowVersionsButton.IsEnabled = false;
            UpdateStatusText.IsVisible = true;
            UpdateStatusText.Text = Tr.T("Загрузка списка версий…", "Версиялардын тизмеси жүктөлүүдө…", "Loading the list of versions…", "Sürüm listesi yükleniyor…", "Versiyalar ro'yxati yuklanmoqda…");

            try
            {
                var updateService = App.GetRequiredService<IAppUpdateService>();
                var versions = await updateService.ListVersionsAsync().ConfigureAwait(true);

                VersionsListPanel.Children.Clear();
                if (versions.Count == 0)
                {
                    UpdateStatusText.Text = Tr.T(
                        "Не удалось получить список версий (нет связи с GitHub или релизы недоступны).",
                        "Версиялардын тизмесин алуу мүмкүн болгон жок (GitHub менен байланыш жок же релиздер жеткиликсиз).",
                        "Couldn't get the list of versions (no connection to GitHub or releases are unavailable).",
                        "Sürüm listesi alınamadı (GitHub'a bağlantı yok veya sürümlere erişilemiyor).",
                        "Versiyalar ro'yxatini olib bo'lmadi (GitHub bilan aloqa yo'q yoki relizlar mavjud emas).");
                    return;
                }

                foreach (var version in versions)
                    VersionsListPanel.Children.Add(BuildVersionRow(version, updateService));

                VersionsListPanel.IsVisible = true;
                ShowVersionsButton.Content = Tr.T("Скрыть версии", "Версияларды жашыруу", "Hide versions", "Sürümleri gizle", "Versiyalarni yashirish");
                UpdateStatusText.Text = "";
                UpdateStatusText.IsVisible = false;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Version list load failed: {ex}", "WARNING");
                UpdateStatusText.Text = Tr.T(
                    $"Не удалось получить список версий: {ServerOutageMonitor.UserText(ex)}",
                    $"Версиялардын тизмесин алуу мүмкүн болгон жок: {ServerOutageMonitor.UserText(ex)}",
                    $"Couldn't get the list of versions: {ServerOutageMonitor.UserText(ex)}",
                    $"Sürüm listesi alınamadı: {ServerOutageMonitor.UserText(ex)}",
                    $"Versiyalar ro'yxatini olib bo'lmadi: {ServerOutageMonitor.UserText(ex)}");
            }
            finally
            {
                ShowVersionsButton.IsEnabled = true;
            }
        }

        private Control BuildVersionRow(AppReleaseVersion version, IAppUpdateService updateService)
        {
            var label = version.IsCurrent ? Tr.T($"{version.Version} (текущая)", $"{version.Version} (учурдагы)", $"{version.Version} (current)", $"{version.Version} (mevcut)", $"{version.Version} (joriy)") : version.Version;
            var versionText = new TextBlock
            {
                Text = label,
                FontWeight = version.IsCurrent ? FontWeight.Bold : FontWeight.Normal,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };

            var rollbackButton = new Button
            {
                Classes = { "SettingsFlatButton" },
                Content = Tr.T("Откатить", "Кайтаруу", "Roll back", "Geri al", "Qaytarish"),
                IsEnabled = !version.IsCurrent,
            };
            rollbackButton.Click += async (_, _) => await RollbackToVersion_Click(version, updateService).ConfigureAwait(true);

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(versionText, 0);
            Grid.SetColumn(rollbackButton, 1);
            row.Children.Add(versionText);
            row.Children.Add(rollbackButton);
            return row;
        }

        private async Task RollbackToVersion_Click(AppReleaseVersion version, IAppUpdateService updateService)
        {
            ShowVersionsButton.IsEnabled = false;
            string? notes = null;
            try
            {
                notes = await updateService.GetReleaseNotesAsync(version.Version).ConfigureAwait(true);
                // Разметка описания на пяти языках → обычный текст на языке программы (2026-09-28).
                notes = NurMarketKassa.Services.ReleaseNotesText.Plain(notes);
            }
            finally
            {
                ShowVersionsButton.IsEnabled = true;
            }

            // Вопрос — первым: описание версии бывает длинным, и раньше вопрос с кнопками
            // оказывался где-то под ним (2026-09-24, «не видна кнопка»).
            var message = string.IsNullOrWhiteSpace(notes)
                ? Tr.T(
                    $"Установить версию {version.Version} вместо текущей? Касса скачает пакет и перезапустится.",
                    $"Учурдагы версиянын ордуна {version.Version} версиясын орнотосузбу? Касса пакетти жүктөп алып, кайра ачылат.",
                    $"Install version {version.Version} instead of the current one? The till will download the package and restart.",
                    $"Mevcut sürüm yerine {version.Version} sürümü kurulsun mu? Kasa paketi indirip yeniden başlayacak.",
                    $"Joriy versiya o'rniga {version.Version} versiyasini o'rnatasizmi? Kassa paketni yuklab oladi va qayta ishga tushadi.")
                : Tr.T(
                    $"Установить версию {version.Version} вместо текущей? Касса скачает пакет и перезапустится.",
                    $"Учурдагы версиянын ордуна {version.Version} версиясын орнотосузбу? Касса пакетти жүктөп алып, кайра ачылат.",
                    $"Install version {version.Version} instead of the current one? The till will download the package and restart.",
                    $"Mevcut sürüm yerine {version.Version} sürümü kurulsun mu? Kasa paketi indirip yeniden başlayacak.",
                    $"Joriy versiya o'rniga {version.Version} versiyasini o'rnatasizmi? Kassa paketni yuklab oladi va qayta ishga tushadi.")
                  + Tr.T(
                      $"\n\nЧто было в версии {version.Version}:\n\n{notes}",
                      $"\n\n{version.Version} версиясындагы өзгөрүүлөр:\n\n{notes}",
                      $"\n\nWhat's new in version {version.Version}:\n\n{notes}",
                      $"\n\n{version.Version} sürümünde neler vardı:\n\n{notes}",
                      $"\n\n{version.Version} versiyasida nimalar bor edi:\n\n{notes}");

            var confirmed = PosMessageBox.Show(
                this,
                message,
                Tr.T("Откат версии", "Версияны кайтаруу", "Version rollback", "Sürümü geri alma", "Versiyani qaytarish"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                // 2026-10-22 (модалки, пакет 4): глагол «Установить N» вместо «Продолжить».
                MessageBoxResult.OK,
                Tr.T($"Установить {version.Version}", $"{version.Version} орнотуу", $"Install {version.Version}", $"{version.Version} kur", $"{version.Version} o'rnatish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")) == MessageBoxResult.Yes;
            if (!confirmed)
                return;

            if (!updateService.PrepareRollback(version.Version))
            {
                UpdateStatusText.IsVisible = true;
                UpdateStatusText.Text = Tr.T(
                    $"Версия {version.Version} больше не найдена в списке релизов.",
                    $"{version.Version} версиясы релиздердин тизмесинен табылган жок.",
                    $"Version {version.Version} is no longer in the list of releases.",
                    $"{version.Version} sürümü artık sürüm listesinde yok.",
                    $"{version.Version} versiyasi relizlar ro'yxatida endi yo'q.");
                return;
            }

            await DownloadAndApplyPendingUpdateAsync().ConfigureAwait(true);
        }
    }
}
