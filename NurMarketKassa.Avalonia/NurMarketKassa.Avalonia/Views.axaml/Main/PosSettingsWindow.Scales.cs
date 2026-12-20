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
        private void ScaleComCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
            RefreshScalePortStatus();

        private void SelectScaleComPort(string? savedPort)
        {
            var port = HardwarePortHelper.NormalizeComPort(savedPort, "");
            if (string.IsNullOrWhiteSpace(port))
                return;

            foreach (var item in ScaleComCombo.Items)
            {
                if (item is string existing
                    && string.Equals(existing, port, StringComparison.OrdinalIgnoreCase))
                {
                    ScaleComCombo.SelectedItem = existing;
                    return;
                }
            }

            ScaleComCombo.Items.Add(port);
            ScaleComCombo.SelectedItem = port;
        }

        private string GetSelectedPoleDisplayComPort() =>
            PoleDisplayComCombo.SelectedItem is DiscoveredPrinter selected ? selected.DevicePath : "";

        private static void FillExtraScale(ComboBox combo, CheckBox enabled, TextBox baudBox, bool isEnabled, string? savedPort, int baud)
        {
            var ports = ScaleReaderService.GetAvailablePorts().ToList();
            var port = HardwarePortHelper.NormalizeComPort(savedPort, "");
            if (port.Length > 0 && !ports.Contains(port, StringComparer.OrdinalIgnoreCase))
                ports.Insert(0, port);
            combo.ItemsSource = ports;
            combo.SelectedItem = ports.FirstOrDefault(p => string.Equals(p, port, StringComparison.OrdinalIgnoreCase));
            enabled.IsChecked = isEnabled;
            baudBox.Text = (baud > 0 ? baud : 9600).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>2026-10-27 (С-22): скорость порта — положительное целое. Пусто — значение по умолчанию (подставляется в поле);
        /// мусор — красная рамка, подсказка в строке состояния, false.</summary>
        private bool TryReadBaud(TextBox box, int defaultBaud, out int baud)
        {
            box.ClearValue(TextBox.BorderBrushProperty);
            var text = box.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                baud = defaultBaud;
                box.Text = defaultBaud.ToString(CultureInfo.InvariantCulture);
                return true;
            }
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out baud) && baud is > 0 and <= 4_000_000)
                return true;

            box.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#DC2626"));
            void Reset(object? s, TextChangedEventArgs e) { box.ClearValue(TextBox.BorderBrushProperty); box.TextChanged -= Reset; }
            box.TextChanged += Reset;
            _scaleView.SaveStatusText.Text = Tr.T("Настройки не сохранены: скорость порта — целое число, например 9600.",
                "Жөндөөлөр сакталган жок: порттун ылдамдыгы — бүтүн сан, мисалы 9600.",
                "Settings not saved: the port speed must be a whole number, for example 9600.",
                "Ayarlar kaydedilmedi: port hızı tam sayı olmalı, örneğin 9600.",
                "Sozlamalar saqlanmadi: port tezligi butun son bo'lishi kerak, masalan 9600.");
            box.Focus();
            return false;
        }

        private static (bool Enabled, string Port, int Baud) ReadExtraScale(ComboBox combo, CheckBox enabled, TextBox baudBox)
        {
            var port = combo.SelectedItem is string selected ? HardwarePortHelper.NormalizeComPort(selected, "") : "";
            int.TryParse(baudBox.Text?.Trim(), out var baud);
            return (enabled.IsChecked == true, port, baud > 0 ? baud : 9600);
        }

        private string GetSelectedScaleComPort()
        {
            if (ScaleComCombo.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
                return HardwarePortHelper.NormalizeComPort(selected);

            return HardwarePortHelper.NormalizeComPort("");
        }

        private void RefreshScalePortStatus()
        {
            if (StatusScalePortText == null)
                return;

            var port = GetSelectedScaleComPort();
            var activeScale = App.GetRequiredService<NurMarketKassa.Services.Hardware.IWeightScaleService>();
            if (activeScale.IsAvailable
                && string.Equals(
                    HardwarePortHelper.NormalizeComPort(UserPreferences.Instance.ScaleComPort),
                    HardwarePortHelper.NormalizeComPort(port),
                    StringComparison.OrdinalIgnoreCase))
            {
                StatusScalePortText.Text = Tr.T(
                    $"Порт используется весами. {activeScale.Status}",
                    $"Портту тараза колдонуп жатат. {activeScale.Status}",
                    $"The port is in use by the scale. {activeScale.Status}",
                    $"Port tartı tarafından kullanılıyor. {activeScale.Status}",
                    $"Portdan tarozi foydalanmoqda. {activeScale.Status}");
                StatusScalePortText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
                return;
            }

            var probe = ScaleReaderService.ProbePort(port);
            StatusScalePortText.Text = probe.Message;
            StatusScalePortText.Foreground = probe.State switch
            {
                ScaleReaderService.ScalePortState.Available => new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)),
                ScaleReaderService.ScalePortState.Busy => new SolidColorBrush(Color.FromRgb(0xEA, 0x58, 0x0C)),
                ScaleReaderService.ScalePortState.NotSpecified => new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                _ => new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)),
            };
        }

        private async void CheckScale_Click(object? sender, RoutedEventArgs e)
        {
            var prefs = UserPreferences.Instance;
            if (!prefs.ScaleEnabled)
            {
                ShowScaleAlert(Tr.T(
                    "Весы выключены. Включите на вкладке «Весы».",
                    "Тараза өчүк. Аны «Тараза» өтмөгүндө күйгүзүңүз.",
                    "The scale is turned off. Turn it on in the “Scales” tab.",
                    "Tartı kapalı. «Tartılar» sekmesinden açın.",
                    "Tarozi o'chirilgan. Uni «Tarozilar» bo'limida yoqing."), true);
                return;
            }
            try
            {
                ScaleReaderService.ValidateSettings(prefs.ToScaleSettings());
                var scale = App.GetRequiredService<NurMarketKassa.Services.Hardware.IWeightScaleService>();
                scale.Start();
                await Task.Delay(2000);
                double? weight = scale.LastWeight;
                string status = scale.Status;
                string msg = weight.HasValue
                    ? Tr.T(
                        $"Текущий вес: {weight.Value:F3} кг. Статус: {status}.",
                        $"Учурдагы салмак: {weight.Value:F3} кг. Абалы: {status}.",
                        $"Current weight: {weight.Value:F3} kg. Status: {status}.",
                        $"Mevcut ağırlık: {weight.Value:F3} kg. Durum: {status}.",
                        $"Joriy og'irlik: {weight.Value:F3} kg. Holat: {status}.")
                    : Tr.T(
                        $"Статус: {status}. Данные не получены.",
                        $"Абалы: {status}. Маалымат алынган жок.",
                        $"Status: {status}. No data received.",
                        $"Durum: {status}. Veri alınamadı.",
                        $"Holat: {status}. Ma'lumot olinmadi.");
                ShowScaleAlert(msg, false);
            }
            catch (Exception ex)
            {
                ShowScaleAlert(Tr.T("Ошибка весов: ", "Тараза катасы: ", "Scale error: ", "Tartı hatası: ", "Tarozi xatosi: ") + ServerOutageMonitor.DeviceFailureText(ex), true);
            }
            finally
            {
                RefreshScalePortStatus();
            }
        }

        /// <summary>Требует сначала сохранить настройки (как и "Проверить весы" выше) — так
        /// тест всегда идёт по реально сохранённому порту/скорости, а не по тому, что просто
        /// набрано в поле и ещё не применилось.</summary>
        private void TestPoleDisplay_Click(object? sender, RoutedEventArgs e)
        {
            var prefs = UserPreferences.Instance;
            if (!prefs.PoleDisplayEnabled)
            {
                ShowPoleDisplayAlert(Tr.T(
                    "Дисплей выключен. Включите и нажмите «Сохранить», затем «Тест».",
                    "Дисплей өчүк. Аны күйгүзүп, «Сактоо», андан кийин «Дисплейди текшерүү» баскычын басыңыз.",
                    "The display is turned off. Turn it on and press “Save”, then “Test display”.",
                    "Ekran kapalı. Açın ve «Kaydet»e, ardından «Ekranı test et»e basın.",
                    "Displey o'chirilgan. Uni yoqing va «Saqlash», so'ng «Displeyni sinash» tugmasini bosing."), true);
                return;
            }

            var display = NurMarketKassa.Services.Hardware.PoleDisplayService.Instance;
            if (!display.IsAvailable)
            {
                ShowPoleDisplayAlert(Tr.T(
                    $"Порт не открыт: {display.Status}. Сохраните настройки и попробуйте снова.",
                    $"Порт ачылган жок: {display.Status}. Жөндөөлөрдү сактап, кайра аракет кылыңыз.",
                    $"The port isn't open: {display.Status}. Save the settings and try again.",
                    $"Port açık değil: {display.Status}. Ayarları kaydedip tekrar deneyin.",
                    $"Port ochilmagan: {display.Status}. Sozlamalarni saqlang va qayta urinib ko'ring."), true);
                return;
            }

            var (sent, message) = display.ShowTest();
            ShowPoleDisplayAlert(sent ? message : Tr.T($"Не удалось отправить: {message}", $"Жөнөтүү мүмкүн болгон жок: {message}", $"Couldn't send: {message}", $"Gönderilemedi: {message}", $"Yuborib bo'lmadi: {message}"), !sent);
        }

        private CancellationTokenSource? _poleProbeCts;

        /// <summary>«Найти табло» (2026-09-26): на каждый COM-порт уходит число-метка порт.скорость
        /// (3.2400 = COM3, 2400 бод). Табло принимает только свой вариант — его номер и остаётся на
        /// экране; кассир нажимает кнопку с этим номером, и порт со скоростью подставляются сами.</summary>
        private async void FindPoleDisplay_Click(object? sender, RoutedEventArgs e)
        {
            if (_poleProbeCts != null)
            {
                _poleProbeCts.Cancel();
                return;
            }

            var prefs = UserPreferences.Instance;
            var skip = new List<string>();
            if (prefs.ScaleEnabled)
                skip.Add(HardwarePortHelper.NormalizeComPort(prefs.ScaleComPort, ""));
            if (prefs.ReceiptEnabled)
                skip.Add(prefs.ReceiptDevicePath);

            // На время перебора отпускаем порт табло, чтобы запись из корзины не мешала.
            PoleDisplayService.Instance.Stop();
            _poleProbeCts = new CancellationTokenSource();
            FindPoleDisplayButton.Content = Tr.T("Остановить", "Токтотуу", "Stop", "Durdur", "To'xtatish");
            PoleDisplayProbePanel.Children.Clear();
            PoleDisplayProbePanel.IsVisible = false;
            try
            {
                var probes = await PoleDisplayService.ProbeLedAsync(skip,
                    status => Dispatcher.UIThread.Post(() => ShowPoleDisplayAlert(Tr.T("Идёт поиск: ", "Издөө жүрүп жатат: ", "Searching: ", "Aranıyor: ", "Qidirilmoqda: ") + status, false)),
                    _poleProbeCts.Token).ConfigureAwait(true);

                var reachable = probes.Where(p => p.Error == null).ToList();
                if (reachable.Count == 0)
                {
                    ShowPoleDisplayAlert(probes.Count == 0
                        ? Tr.T(
                            "COM-портов не найдено (кроме портов принтера и весов). Табло подключено по USB? Выберите его в списке «Устройство».",
                            "COM-порттор табылган жок (принтер менен таразанын порттору эсепке алынган жок). Табло USB аркылуу туташканбы? Аны «Түзмөк» тизмесинен тандаңыз.",
                            "No COM ports found (other than the printer and scale ports). Is the display connected via USB? Select it in the “Device” list.",
                            "COM portu bulunamadı (yazıcı ve tartı portları hariç). Ekran USB ile mi bağlı? «Cihaz» listesinden seçin.",
                            "COM portlar topilmadi (printer va tarozi portlaridan tashqari). Tablo USB orqali ulanganmi? Uni «Qurilma» ro'yxatidan tanlang.")
                        : Tr.T("Ни один COM-порт не открылся: ", "Бир да COM-порт ачылган жок: ", "None of the COM ports opened: ", "Hiçbir COM portu açılmadı: ", "Birorta ham COM port ochilmadi: ") + string.Join("; ", probes.Select(p => $"{p.Port}: {p.Error}").Distinct()), true);
                    return;
                }

                ShowPoleDisplayAlert(
                    Tr.T(
                        "Посмотрите на табло: на нём осталось число подошедшего варианта (например, 3.2400 — это COM3, 2400 бод). " +
                        "Нажмите кнопку с этим числом, затем «Сохранить». Если табло так и показывает 0.00 — выберите «Текстовый дисплей» и попробуйте «Тест».",
                        "Таблону караңыз: анда ылайык келген вариант сан менен көрүнүп турат (мисалы, 3.2400 — бул COM3, 2400 бод). " +
                        "Ошол сан жазылган баскычты, андан кийин «Сактоо» баскычын басыңыз. Эгер табло мурдагыдай эле 0.00 көрсөтсө — «Тексттик дисплей» вариантын тандап, «Дисплейди текшерүү» баскычын басып көрүңүз.",
                        "Look at the display: it now shows the number of the matching option (for example, 3.2400 means COM3, 2400 baud). " +
                        "Press the button with that number, then “Save”. If the display still shows 0.00, select “Text display” and try “Test display”.",
                        "Ekrana bakın: üzerinde çalışan seçeneğin numarası kalmıştır (örneğin 3.2400 — COM3, 2400 baud demektir). " +
                        "Bu numaranın yazılı olduğu düğmeye, ardından «Kaydet»e basın. Ekran hâlâ 0.00 gösteriyorsa «Metin ekranı» seçeneğine geçin ve «Ekranı test et» düğmesini deneyin.",
                        "Tabloga qarang: unda mos kelgan variant raqami qoldi (masalan, 3.2400 — bu COM3, 2400 bod). " +
                        "Shu raqamli tugmani, so'ng «Saqlash»ni bosing. Agar tablo hamon 0.00 ko'rsatsa — «Matnli displey» variantini tanlang va «Displeyni sinash» tugmasini bosib ko'ring."),
                    false);
                foreach (var probe in reachable)
                {
                    var button = new Button
                    {
                        Content = $"{probe.Label}  ({probe.Port}, {probe.BaudRate})",
                        Margin = new Thickness(0, 0, 8, 8),
                    };
                    var chosen = probe;
                    button.Click += (_, _) => ApplyPoleDisplayProbe(chosen);
                    PoleDisplayProbePanel.Children.Add(button);
                }

                PoleDisplayProbePanel.IsVisible = true;
            }
            catch (OperationCanceledException)
            {
                ShowPoleDisplayAlert(Tr.T("Поиск остановлен.", "Издөө токтотулду.", "Search stopped.", "Arama durduruldu.", "Qidiruv to'xtatildi."), false);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Дисплей цены: поиск не удался: {ex}", "POLE_DISPLAY");
                ShowPoleDisplayAlert(Tr.T("Поиск не удался: ", "Издөө ишке ашкан жок: ", "Search failed: ", "Arama başarısız: ", "Qidiruv amalga oshmadi: ") + ServerOutageMonitor.DeviceFailureText(ex), true);
            }
            finally
            {
                _poleProbeCts.Dispose();
                _poleProbeCts = null;
                FindPoleDisplayButton.Content = Tr.T("Найти табло", "Таблону табуу", "Find display", "Ekranı bul", "Tabloni topish");
                PoleDisplayService.Instance.Start();
            }
        }

        private void ApplyPoleDisplayProbe(PoleDisplayProbe probe)
        {
            PoleDisplayEnabledCheck.IsChecked = true;
            SelectComboByTag(PoleDisplayProtocolCombo, PoleDisplayService.ProtocolLed);
            PoleDisplayBaudBox.Text = probe.BaudRate.ToString(CultureInfo.InvariantCulture);

            if (PoleDisplayComCombo.ItemsSource is IEnumerable<DiscoveredPrinter> items)
            {
                var list = items.ToList();
                var match = list.FirstOrDefault(p => string.Equals(p.DevicePath, probe.Port, StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    match = new DiscoveredPrinter($"🔌 {probe.Port}", probe.Port);
                    list.Insert(0, match);
                    PoleDisplayComCombo.ItemsSource = list;
                }

                PoleDisplayComCombo.SelectedItem = match;
            }

            ShowPoleDisplayAlert(Tr.T(
                $"Выбрано: {probe.Port}, {probe.BaudRate} бод, цифровое табло. Нажмите «Сохранить».",
                $"Тандалды: {probe.Port}, {probe.BaudRate} бод, сандык табло. «Сактоо» баскычын басыңыз.",
                $"Selected: {probe.Port}, {probe.BaudRate} baud, numeric display. Press “Save”.",
                $"Seçildi: {probe.Port}, {probe.BaudRate} baud, sayısal ekran. «Kaydet»e basın.",
                $"Tanlandi: {probe.Port}, {probe.BaudRate} bod, raqamli tablo. «Saqlash» tugmasini bosing."), false);
        }

        private void ShowPoleDisplayAlert(string message, bool isError)
        {
            PoleDisplayAlert.IsVisible = true;
            PoleDisplayAlertText.Text = message;
            PoleDisplayAlert.Background = ThemeBrush(
                isError ? "BrushWarningSoft" : "BrushSuccessSoft",
                isError ? Brushes.DarkGoldenrod : Brushes.DarkGreen);
            PoleDisplayAlert.BorderBrush = ThemeBrush(
                isError ? "BrushWarning" : "BrushUiStatusOk",
                isError ? Brushes.Orange : Brushes.Green);
        }

        private void ShowScaleAlert(string message, bool isError)
        {
            ScaleAlert.IsVisible = true;
            ScaleAlertText.Text = message;
            ScaleAlert.Background = ThemeBrush(
                isError ? "BrushWarningSoft" : "BrushSuccessSoft",
                isError ? Brushes.DarkGoldenrod : Brushes.DarkGreen);
            ScaleAlert.BorderBrush = ThemeBrush(
                isError ? "BrushWarning" : "BrushUiStatusOk",
                isError ? Brushes.Orange : Brushes.Green);
        }
    }
}
