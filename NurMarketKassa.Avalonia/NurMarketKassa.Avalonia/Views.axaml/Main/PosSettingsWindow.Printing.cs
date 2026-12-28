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
        private void ReceiptLptBox_TextChanged(object? sender, TextChangedEventArgs e)
        {
            if (NetworkPrinterAddress.IsNetworkPort(ReceiptLptBox.Text))
                _printView.ReceiptNetPanel.SetAddress(ReceiptLptBox.Text);
            RefreshPrinterPortStatus();
            UpdateLabelPrinterInfo();
        }

        // 2026-11-01 (LAN): принтер этикеток по сети — добавить в список и выбрать (адрес запоминается при «Сохранить»).
        private void UseLabelNetwork(string address)
        {
            var canon = NetworkPrinterAddress.Canonical(address);
            var list = (LabelPrinterCombo.ItemsSource as IEnumerable<DiscoveredPrinter>)?.ToList() ?? new List<DiscoveredPrinter>();
            var item = list.FirstOrDefault(p => LabelPrinterSelector.SamePrinter(p.DevicePath, canon));
            if (item is null)
            {
                item = NetworkPrinterAddress.ToDiscovered(canon);
                list.Add(item);
            }
            if (!list.Any(x => x.DevicePath.Length == 0))
                list.Insert(0, NoLabelPrinter);
            _labelPrinterInit = true;
            LabelPrinterCombo.ItemsSource = list;
            LabelPrinterCombo.SelectedItem = item;
            _labelPrinterInit = false;
            _labelPrinterChoice = canon;
            _labelLiveText = "";
            UpdateLabelPrinterInfo();
            RefreshLabelLiveStatus();
        }

        // 2026-11-01 (просьба владельца: два принтера разной модели одновременно): принтер этикеток и штрихкодов — отдельный выбор,
        // не связанный с принтером чеков. Список — без PDF/XPS/OneNote/факса, камеры и Bluetooth; записывается при «Сохранить».
        private bool _labelPrinterInit;
        private string? _labelPrinterChoice;
        // 2026-11-01 (П-7): живой статус принтера этикеток — при открытии и раз в 10 с, пока окно открыто (в фоне, не во время печати)
        private string _labelLiveText = "";
        private Avalonia.Threading.DispatcherTimer? _labelLiveTimer;
        private bool _labelNoAnswer;

        /// <summary>2026-11-01 (Р-3): пункт «— не выбран —» (пустой путь) — выбранный принтер этикеток можно сбросить; «Забыть принтер» выбирает его же.</summary>
        private static DiscoveredPrinter NoLabelPrinter => new(
            Tr.T("— не выбран —", "— тандалган эмес —", "— not selected —", "— seçilmedi —", "— tanlanmagan —"), "");

        private void ForgetLabelPrinter_Click(object? sender, RoutedEventArgs e)
        {
            if (LabelPrinterCombo.ItemsSource is IEnumerable<DiscoveredPrinter> items && items.FirstOrDefault(p => p.DevicePath.Length == 0) is { } none)
                LabelPrinterCombo.SelectedItem = none;
        }

        private async void RefreshLabelLiveStatus()
        {
            if (LabelPrinterCombo.SelectedItem is not DiscoveredPrinter printer || printer.DevicePath.Length == 0)
            {
                _labelLiveText = "";
                _labelNoAnswer = false;
                return;
            }
            var path = printer.DevicePath;
            var status = await Task.Run(() => LabelPrinterSelector.CheckLive(path));
            if (LabelPrinterCombo.SelectedItem is not DiscoveredPrinter now || now.DevicePath != path)
                return;
            _labelLiveText = LabelPrinterSelector.LiveText(status);
            _labelNoAnswer = status == LabelPrinterSelector.LiveStatus.NoAnswer; // Р-3: выбор не сбрасывается молча — только предупреждение
            UpdateLabelPrinterInfo();
        }

        private void StartLabelLiveTimer()
        {
            if (_labelLiveTimer != null)
                return;
            _labelLiveTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _labelLiveTimer.Tick += (_, _) => RefreshLabelLiveStatus();
            _labelLiveTimer.Start();
            Closed += (_, _) => _labelLiveTimer?.Stop();
        }

        private async void RefreshLabelPrinters()
        {
            IReadOnlyList<DiscoveredPrinter> list;
            try
            {
                list = await Task.Run(LabelPrinterSelector.GetChoices);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Label printer list failed: {ex.GetType().Name}", "WARNING");
                list = Array.Empty<DiscoveredPrinter>();
            }
            // 2026-11-22 (фото владельца 58/59: «Есть несохранённые изменения» при закрытии вкладки «Обновления» без единой правки): список принтеров этикеток доезжает
            // в фоне уже ПОСЛЕ первого нажатия (тогда запомнено «до»), выбор в списке менялся с «ничего» на «— не выбран —» и окно считало это правкой. Было чисто —
            // после загрузки снова запоминаем «до»; настоящую правку, внесённую раньше, не трогаем.
            var cleanBefore = _dirtyBaseline is null || SnapshotEditable() == _dirtyBaseline;
            var keep = _labelPrinterChoice ?? UserPreferences.Instance.LabelPrinterDevicePath;
            var withNone = new List<DiscoveredPrinter> { NoLabelPrinter };
            withNone.AddRange(list);
            _labelPrinterInit = true;
            LabelPrinterCombo.ItemsSource = withNone;
            // пусто — «— не выбран —»; сохранённый, но не найденный принтер остаётся невыбранным в списке с предупреждением (не сбрасывается молча)
            LabelPrinterCombo.SelectedItem = string.IsNullOrWhiteSpace(keep)
                ? withNone[0]
                : withNone.FirstOrDefault(p => p.DevicePath.Length > 0 && LabelPrinterSelector.SamePrinter(p.DevicePath, keep));
            _labelPrinterInit = false;
            if (LabelPrinterCombo.SelectedItem is DiscoveredPrinter netSel && NetworkPrinterAddress.IsNetworkPort(netSel.DevicePath))
                _printView.LabelNetPanel.SetAddress(netSel.DevicePath);
            if (cleanBefore && _dirtyBaseline is not null)
                _dirtyBaseline = SnapshotEditable();
            _labelLiveText = "";
            UpdateLabelPrinterInfo();
            RefreshLabelLiveStatus();
            StartLabelLiveTimer();
        }

        private void LabelPrinterCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_labelPrinterInit)
                return;
            if (LabelPrinterCombo.SelectedItem is DiscoveredPrinter p)
            {
                _labelPrinterChoice = p.DevicePath; // "" — «не выбран»
                _labelNoAnswer = false;
                if (NetworkPrinterAddress.IsNetworkPort(p.DevicePath))
                    _printView.LabelNetPanel.SetAddress(p.DevicePath);
            }
            _labelLiveText = "";
            UpdateLabelPrinterInfo();
            RefreshLabelLiveStatus();
        }

        /// <summary>Подписи под выбором: что за принтер этикеток, чем печатает, и предупреждение, если это тот же принтер, что для чеков.</summary>
        private void UpdateLabelPrinterInfo()
        {
            if (_printView.LabelPrinterKindText is null)
                return;
            var receiptPath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
            var receiptName = (DiscoveredPrintersCombo.ItemsSource as IEnumerable<DiscoveredPrinter>)
                ?.FirstOrDefault(p => LabelPrinterSelector.SamePrinter(p.DevicePath, receiptPath))?.Label ?? receiptPath;
            var receiptKind = LabelPrinterSelector.DescribeKind(receiptPath);
            // 2026-11-11 (Д-13, живой показ 1.17.85): блока «Оборудование» на странице нет — он называется «Оборудование и подключение»
            // (posSettings.print.equipmentTitle) и виден только при включённом «Печатать чек после оплаты». Текст — по настоящим названиям.
            _printView.ReceiptPrinterSummaryText.Text = Tr.T(
                $"Принтер чеков: {receiptName} — {receiptKind}. Меняется ниже, в блоке «Оборудование и подключение» (он виден, когда включено «Печатать чек после оплаты»).",
                $"Чек принтери: {receiptName} — {receiptKind}. Төмөндө, «Жабдуулар жана туташуу» блогунда өзгөртүлөт (ал «Төлөмдөн кийин чекти басып чыгаруу» күйгүзүлгөндө көрүнөт).",
                $"Receipt printer: {receiptName} — {receiptKind}. Change it below, in the “Equipment and connection” block (it is shown when “Print receipt after payment” is on).",
                $"Fiş yazıcısı: {receiptName} — {receiptKind}. Aşağıdaki «Donanım ve bağlantı» bölümünden değiştirilir («Ödemeden sonra fişi yazdır» açıkken görünür).",
                $"Chek printeri: {receiptName} — {receiptKind}. Pastda, «Uskuna va ulanish» blokida o'zgartiriladi («To'lovdan keyin chekni chop etish» yoqilganda ko'rinadi).");
            // 2026-12-04 (проверка сфер, п. 5): рядом с «Принтер чеков ещё не настроен» не пишем «Принтер чеков: LPT1», будто он есть.
            // 2026-12-26 (живая проверка «Настройки → Печать»): в карточке ЭТИКЕТОК строка «Принтер чеков не настроен: записан порт LPT1…»
            // путала (про чеки, да ещё и про скрытый блок). Верхняя карточка уже пишет «Принтер чеков ещё не настроен» — здесь прячем.
            var receiptUnconfigured = NurMarketKassa.Services.PrinterSetup.PrinterSetupApply.ReceiptLooksUnconfigured(ReceiptLptBox.Text,
                p => !OperatingSystem.IsWindows() || PrinterPortService.LptDeviceExists(p));
            _printView.ReceiptPrinterSummaryText.IsVisible = !receiptUnconfigured;
            if (receiptUnconfigured)
                _printView.ReceiptPrinterSummaryText.Text = Tr.T(
                    $"Принтер чеков не настроен: записан порт {receiptPath}, на этом компьютере принтера на нём нет. Порт меняется ниже, в блоке «Оборудование и подключение» (он виден, когда включено «Печатать чек после оплаты»).",
                    $"Чек принтери жөндөлгөн эмес: {receiptPath} порту жазылган, бул компьютерде анда принтер жок. Порт төмөндө, «Жабдуулар жана туташуу» блогунда өзгөртүлөт (ал «Төлөмдөн кийин чекти басып чыгаруу» күйгүзүлгөндө көрүнөт).",
                    $"The receipt printer is not set up: port {receiptPath} is saved, but this computer has no printer on it. Change the port below, in the “Equipment and connection” block (it is shown when “Print receipt after payment” is on).",
                    $"Fiş yazıcısı ayarlanmadı: {receiptPath} bağlantı noktası kayıtlı, ama bu bilgisayarda orada yazıcı yok. Bağlantı noktası aşağıdaki «Donanım ve bağlantı» bölümünden değiştirilir («Ödemeden sonra fişi yazdır» açıkken görünür).",
                    $"Chek printeri sozlanmagan: {receiptPath} porti yozilgan, bu kompyuterda unda printer yo'q. Port pastda, «Uskuna va ulanish» blokida o'zgartiriladi («To'lovdan keyin chekni chop etish» yoqilganda ko'rinadi).");

            var selected = LabelPrinterCombo.SelectedItem as DiscoveredPrinter;
            if (selected is { DevicePath.Length: 0 })
                selected = null; // «— не выбран —»
            var saved = _labelPrinterChoice ?? UserPreferences.Instance.LabelPrinterDevicePath;
            if (selected is null)
            {
                _printView.LabelPrinterKindText.Text = "";
                var notFound = !string.IsNullOrWhiteSpace(saved);
                _printView.LabelPrinterWarnText.Text = LabelPrinterSelector.HintText(notFound ? LabelPrinterState.NotFound : LabelPrinterState.NotSelected);
                // 2026-11-19 (живой обход «Настройки → Печать»): «Принтер этикеток не выбран» стояло в карточке дважды — жёлтая подсказка
                // над кнопками мастера (PrinterSetupBar.RefreshLabelHint) и эта строка внизу. Не выбран — оставляем подсказку мастера;
                // эта строка — только «выбранный не найден» (или если строки мастера нет, как на Android).
                _printView.LabelPrinterWarnText.IsVisible = notFound || !_printView.LabelSetupBar.IsVisible;
                return;
            }
            var kind = LabelPrinterSelector.DescribeKind(selected.DevicePath);
            var how = LabelPrinterSelector.DescribeLanguage(selected.DevicePath);
            _printView.LabelPrinterKindText.Text = Tr.T(
                $"Подключение: {kind}. Как печатает: {how}." + (_labelLiveText.Length > 0 ? $" Состояние: {_labelLiveText}." : ""),
                $"Туташуу: {kind}. Кандай басат: {how}." + (_labelLiveText.Length > 0 ? $" Абалы: {_labelLiveText}." : ""),
                $"Connection: {kind}. Printing method: {how}." + (_labelLiveText.Length > 0 ? $" State: {_labelLiveText}." : ""),
                $"Bağlantı: {kind}. Yazdırma yöntemi: {how}." + (_labelLiveText.Length > 0 ? $" Durum: {_labelLiveText}." : ""),
                $"Ulanish: {kind}. Qanday chop etadi: {how}." + (_labelLiveText.Length > 0 ? $" Holati: {_labelLiveText}." : ""));
            var same = LabelPrinterSelector.IsSameAsReceiptPrinter(selected.DevicePath, receiptPath);
            var notAnswering = _labelNoAnswer;
            // 2026-11-01 (С-8): очередь «Generic / Text Only» печатает картинку пустой или мусором — предупреждаем.
            var textOnly = LabelPrinterSelector.LooksLikeTextOnlyQueue(selected.Label);
            _printView.LabelPrinterWarnText.IsVisible = same || textOnly || notAnswering;
            if (textOnly && !same)
                _printView.LabelPrinterWarnText.Text = LabelPrinterSelector.TextOnlyWarning;
            if (notAnswering && !same && !textOnly)
                _printView.LabelPrinterWarnText.Text = Tr.T(
                    "Принтер не отвечает — проверьте питание, кабель или сеть. Выбор не сброшен; чтобы убрать принтер, нажмите «Забыть принтер».",
                    "Принтер жооп бербейт — кубатты, кабелди же тармакты текшериңиз. Тандоо өзгөргөн жок; принтерди алып салуу үчүн «Принтерди унутуу» басыңыз.",
                    "The printer is not responding — check power, cable or network. The choice was not reset; to remove the printer press “Forget printer”.",
                    "Yazıcı yanıt vermiyor — güç, kablo veya ağı kontrol edin. Seçim sıfırlanmadı; yazıcıyı kaldırmak için «Yazıcıyı unut»a basın.",
                    "Printer javob bermayapti — quvvat, kabel yoki tarmoqni tekshiring. Tanlov o'chirilmadi; printerni olib tashlash uchun «Printerni unutish» ni bosing.");
            if (same)
                _printView.LabelPrinterWarnText.Text = Tr.T(
                    "Для этикеток выбран тот же принтер, что и для чеков: задания пойдут в один порт по очереди, одновременной работы двух принтеров не будет. Если у вас два принтера — выберите для этикеток второй.",
                    "Этикеткага чек принтери эле тандалды: тапшырмалар бир портко кезек менен барат, эки принтер бир убакта иштебейт. Эки принтериңиз болсо — этикеткага экинчисин тандаңыз.",
                    "The same printer is chosen for labels and receipts: jobs go to one port one after another, so two printers will not work at the same time. If you have two printers, pick the second one for labels.",
                    "Etiket için fiş yazıcısı ile aynı yazıcı seçildi: işler tek porta sırayla gider, iki yazıcı aynı anda çalışmaz. İki yazıcınız varsa etiket için ikincisini seçin.",
                    "Yorliq uchun chek printeri bilan bir xil printer tanlandi: vazifalar bitta portga navbat bilan boradi, ikki printer bir vaqtda ishlamaydi. Ikkita printeringiz bo'lsa — yorliq uchun ikkinchisini tanlang.");
        }

        /// <summary>Сканирует установленные принтеры Windows + LPT/COM-порты и заполняет список выбора.</summary>
        private void RefreshDiscoveredPrinters()
        {
            var found = PrinterDiscoveryService.Discover();
            DiscoveredPrintersCombo.ItemsSource = found;
            DiscoveredPrintersCombo.SelectedItem = found.FirstOrDefault(p =>
                string.Equals(p.DevicePath, ReceiptLptBox.Text, StringComparison.OrdinalIgnoreCase)
                || (NetworkPrinterAddress.IsNetworkPort(ReceiptLptBox.Text) && LabelPrinterSelector.SamePrinter(p.DevicePath, ReceiptLptBox.Text)));
        }

        private void FindPrinters_Click(object? sender, RoutedEventArgs e) => RefreshDiscoveredPrinters();

        private void DiscoveredPrintersCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (DiscoveredPrintersCombo.SelectedItem is DiscoveredPrinter printer)
                ReceiptLptBox.Text = printer.DevicePath;
        }

        private void ReceiptPaperWidthCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ReceiptPaperWidthCombo?.SelectedItem is not ComboBoxItem item)
                return;
            var tag = item.Tag?.ToString();
            var narrow = tag == Narrow80Tag;
            if (narrow || int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm))
            {
                mm = narrow ? ReceiptPaperProfile.Paper80mm : int.Parse(tag!, CultureInfo.InvariantCulture);
                // Переход на «80 мм — 42» или обратно на обычные 80 мм: ширину ставит сам вариант (поля можно поправить).
                if (narrow != _shownNarrow80 && _shownPaperMm != 0)
                {
                    StashPrintWidthFromUi();
                    if (narrow)
                    {
                        _charWidth80 = Narrow80Chars;
                        _dots80 = Narrow80Dots;
                    }
                    else if (mm >= ReceiptPaperProfile.Paper80mm)
                    {
                        _charWidth80 = 0;
                        _dots80 = 0;
                    }
                    _shownPaperMm = 0;
                }
                _shownNarrow80 = narrow;
                ApplyPaperWidthToUi(mm);
            }
        }

        private void ApplyPaperWidthToUi(int paperWidthMm)
        {
            var normalized = ReceiptPaperProfile.NormalizePaperWidthMm(paperWidthMm);
            StashPrintWidthFromUi();
            _shownPaperMm = normalized;
            var is80 = normalized >= ReceiptPaperProfile.Paper80mm;
            var chars = is80 ? _charWidth80 : _charWidth58;
            var dots = is80 ? _dots80 : _dots58;
            if (GraphicWidthBox != null)
                GraphicWidthBox.Text = (dots > 0 ? dots : ReceiptPaperProfile.GetDefaultRasterWidthPixels(normalized)).ToString(CultureInfo.InvariantCulture);
            if (ReceiptCharWidthBox != null)
                ReceiptCharWidthBox.Text = (chars > 0 ? chars : ReceiptPaperProfile.GetDefaultCharWidth(normalized)).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>2026-10-01: запомнить поля «Символов в строке» и «Графика (точки)» для ширины ленты,
        /// которая сейчас показана. Стандартное или недопустимое значение — 0 (стандарт).</summary>
        private void StashPrintWidthFromUi()
        {
            if (_shownPaperMm == 0 || GraphicWidthBox == null || ReceiptCharWidthBox == null)
                return;
            var is80 = _shownPaperMm >= ReceiptPaperProfile.Paper80mm;
            int chars = 0, dots = 0;
            if (int.TryParse(ReceiptCharWidthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c)
                && c is >= ReceiptPaperProfile.MinCharWidth and <= ReceiptPaperProfile.MaxCharWidth
                && c != ReceiptPaperProfile.GetDefaultCharWidth(_shownPaperMm))
                chars = c;
            if (int.TryParse(GraphicWidthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)
                && d is >= ReceiptPaperProfile.MinDots and <= ReceiptPaperProfile.MaxDots
                && d != ReceiptPaperProfile.GetDefaultRasterWidthPixels(_shownPaperMm))
                dots = d;
            if (is80) { _charWidth80 = chars; _dots80 = dots; }
            else { _charWidth58 = chars; _dots58 = dots; }
        }

        /// <summary>2026-10-01: перенести свою ширину печати в настройки (сразу действует на печать).</summary>
        private void ApplyPrintWidthToPrefs(UserPreferences prefs)
        {
            StashPrintWidthFromUi();
            prefs.ReceiptCharWidth58 = _charWidth58;
            prefs.ReceiptCharWidth80 = _charWidth80;
            prefs.ReceiptDots58 = _dots58;
            prefs.ReceiptDots80 = _dots80;
        }

        private static int ReadPaperWidthMmFromUi(ComboBox combo)
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: Narrow80Tag })
                return ReceiptPaperProfile.Paper80mm;
            if (combo.SelectedItem is ComboBoxItem item
                && int.TryParse(item.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm))
            {
                return ReceiptPaperProfile.NormalizePaperWidthMm(mm);
            }

            return ReceiptPaperProfile.Paper58mm;
        }

        private int _netStatusVersion;

        /// <summary>2026-11-01 (LAN): проверка подключения к сетевому принтеру чеков — с задержкой после ввода и в фоне (таймаут 2 с), интерфейс не ждёт.</summary>
        private async Task RefreshNetworkPortStatusAsync(string port)
        {
            var version = ++_netStatusVersion;
            StatusPortText.Text = Tr.T("… проверяю сеть", "… тармакты текшерип жатам", "… checking the network", "… ağ kontrol ediliyor", "… tarmoq tekshirilmoqda");
            StatusPortText.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            await Task.Delay(600);
            if (version != _netStatusVersion)
                return;
            var probe = await Task.Run(() => PrinterPortService.ProbePort(port));
            if (version != _netStatusVersion)
                return;
            StatusPortText.Text = probe.Message;
            StatusPortText.Foreground = probe.IsAvailable
                ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A))
                : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        }

        private void RefreshPrinterPortStatus()
        {
            if (StatusPortText == null)
                return;

            if (NetworkPrinterAddress.IsNetworkPort(ReceiptLptBox.Text))
            {
                _ = RefreshNetworkPortStatusAsync(ReceiptLptBox.Text!);
                return;
            }
            var probe = PrinterPortService.ProbePort(ReceiptLptBox.Text);
            StatusPortText.Text = probe.Message;
            StatusPortText.Foreground = probe.IsAvailable
                ? new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A))
                : new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        }

        private void ClearPrintError()
        {
            if (TxtPrintErrorDetails != null)
                TxtPrintErrorDetails.Text = "";
            if (PrintErrorPanel != null)
                PrintErrorPanel.IsVisible = false;
        }

        private void ShowPrintError(Exception ex, string devicePath)
        {
            if (TxtPrintErrorDetails == null || PrintErrorPanel == null)
                return;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine(Tr.T($"Порт: {devicePath}", $"Порт: {devicePath}", $"Port: {devicePath}", $"Port: {devicePath}", $"Port: {devicePath}"));

            var current = ex;
            int level = 0;
            while (current != null)
            {
                var prefix = level == 0 ? Tr.T("Ошибка: ", "Ката: ", "Error: ", "Hata: ", "Xato: ") : new string(' ', level * 2) + "↳ ";
                sb.AppendLine($"{prefix}{current.GetType().Name}: {current.Message}");

                if (current is System.ComponentModel.Win32Exception w32)
                    sb.AppendLine(Tr.T($"  Win32-код: {w32.NativeErrorCode}", $"  Win32 коду: {w32.NativeErrorCode}", $"  Win32 code: {w32.NativeErrorCode}", $"  Win32 kodu: {w32.NativeErrorCode}", $"  Win32 kodi: {w32.NativeErrorCode}"));

                current = current.InnerException;
                level++;
            }

            TxtPrintErrorDetails.Text = sb.ToString().TrimEnd();
            PrintErrorPanel.IsVisible = true;
        }

        /// <summary>Проверка ящика прямо из настроек — с портом и контактом, выбранными сейчас, без
        /// предварительного сохранения: ящик, подключённый не к тому контакту, на команду просто не
        /// реагирует (ошибки при этом нет), поэтому перебрать оба варианта нужно быстро. По этой же
        /// причине успех формулируется как "команда отправлена", а не "ящик открыт" — подтвердить
        /// открытие принтер не может.</summary>
        private void BtnTestCashDrawer_Click(object? sender, RoutedEventArgs e)
        {
            var devicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
            if (string.IsNullOrWhiteSpace(devicePath))
            {
                StatusText.Text = Tr.T(
                    "❌ Сначала укажите порт принтера — ящик открывается через него.",
                    "❌ Адегенде принтердин портун көрсөтүңүз — акча кутусу ал аркылуу ачылат.",
                    "❌ Specify the printer port first — the cash drawer opens through it.",
                    "❌ Önce yazıcı portunu belirtin — para çekmecesi onun üzerinden açılır.",
                    "❌ Avval printer portini ko'rsating — pul qutisi u orqali ochiladi.");
                return;
            }

            var pin = CashDrawerPinCombo.SelectedItem is ComboBoxItem pinItem &&
                      int.TryParse(pinItem.Tag?.ToString(), out int selectedPin)
                ? selectedPin
                : 0;

            try
            {
                ReceiptPrintService.OpenCashDrawer(pin, devicePath);
                StatusText.Text = pin == 0
                    ? Tr.T(
                        "✅ Команда отправлена. Если ящик не открылся — выберите «Контакт 5» и нажмите ещё раз.",
                        "✅ Буйрук жөнөтүлдү. Эгер акча кутусу ачылбаса — «5-контакт» вариантын тандап, дагы бир жолу басыңыз.",
                        "✅ Command sent. If the drawer didn't open, select “Pin 5” and press again.",
                        "✅ Komut gönderildi. Çekmece açılmadıysa «Pin 5» seçeneğine geçip tekrar basın.",
                        "✅ Buyruq yuborildi. Agar pul qutisi ochilmasa — «5-kontakt» variantini tanlang va yana bir marta bosing.")
                    : Tr.T(
                        "✅ Команда отправлена. Если ящик не открылся — выберите «Контакт 2 (обычно)» и нажмите ещё раз.",
                        "✅ Буйрук жөнөтүлдү. Эгер акча кутусу ачылбаса — «2-контакт (көбүнчө)» вариантын тандап, дагы бир жолу басыңыз.",
                        "✅ Command sent. If the drawer didn't open, select “Pin 2 (standard)” and press again.",
                        "✅ Komut gönderildi. Çekmece açılmadıysa «Pin 2 (genelde)» seçeneğine geçip tekrar basın.",
                        "✅ Buyruq yuborildi. Agar pul qutisi ochilmasa — «2-kontakt (odatda)» variantini tanlang va yana bir marta bosing.");
            }
            catch (Exception ex)
            {
                StatusText.Text = Tr.T(
                    $"❌ Не удалось открыть ящик: {ServerOutageMonitor.DeviceFailureText(ex)}",
                    $"❌ Акча кутусун ачуу мүмкүн болгон жок: {ServerOutageMonitor.DeviceFailureText(ex)}",
                    $"❌ Couldn't open the cash drawer: {ServerOutageMonitor.DeviceFailureText(ex)}",
                    $"❌ Para çekmecesi açılamadı: {ServerOutageMonitor.DeviceFailureText(ex)}",
                    $"❌ Pul qutisini ochib bo'lmadi: {ServerOutageMonitor.DeviceFailureText(ex)}");
            }
        }

        /// <summary>2026-12-01: «Пробная печать QR» — подпись и QR с текущими значениями полей (ещё до «Сохранить»), тестовая ссылка без секретов. Настройки на время печати подставляются и возвращаются.</summary>
        private void TestQrPrint_Click(object? sender, RoutedEventArgs e)
        {
            var devicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
            if (string.IsNullOrWhiteSpace(devicePath))
            {
                StatusText.Text = Tr.T(
                    "❌ Укажите порт принтера (LPT1, COM3 или имя очереди Windows).",
                    "❌ Принтердин портун көрсөтүңүз (LPT1, COM3 же Windows кезегинин аты).",
                    "❌ Specify the printer port (LPT1, COM3 or a Windows print queue name).",
                    "❌ Yazıcı portunu belirtin (LPT1, COM3 veya Windows yazdırma kuyruğu adı).",
                    "❌ Printer portini ko'rsating (LPT1, COM3 yoki Windows navbati nomi).");
                return;
            }
            ClearPrintError();
            var prefs = UserPreferences.Instance;
            var (size, align, caption, top, bottom) = (prefs.ReceiptQrSize, prefs.ReceiptQrAlign, prefs.ReceiptQrCaption, prefs.ReceiptTopMarginMm, prefs.ReceiptBottomMarginMm);
            var compact = prefs.ReceiptCompact; // 2026-12-04: вид чека карточка тоже подставляет — возвращаем
            try
            {
                _printView.TapeCard.Apply(prefs);
                var payload = EscPosTextReceiptPrinter.BuildQrTestPayload(BuildReceiptSettingsFromUi());
                ReceiptPrintService.SendRawBytes(devicePath, payload, BuildReceiptSettingsFromUi().RetryCount);
                StatusText.Text = Tr.T(
                    $"✅ Пробный QR ({payload.Length} байт) отправлен на {devicePath}",
                    $"✅ Сынак QR ({payload.Length} байт) жөнөтүлдү: {devicePath}",
                    $"✅ Test QR ({payload.Length} bytes) sent to {devicePath}",
                    $"✅ Deneme QR ({payload.Length} bayt) gönderildi: {devicePath}",
                    $"✅ Sinov QR ({payload.Length} bayt) yuborildi: {devicePath}");
            }
            catch (Exception ex)
            {
                StatusText.Text = Tr.T(
                    $"❌ Ошибка печати в порт: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Портко басып чыгаруу катасы: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Error printing to the port: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Porta yazdırma hatası: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Portga chop etishda xato: {ServerOutageMonitor.PrintFailureText(ex)}");
                ShowPrintError(ex, devicePath);
                PosLogger.Log($"Пробная печать QR: {ex}", "PRINTER");
            }
            finally
            {
                (prefs.ReceiptQrSize, prefs.ReceiptQrAlign, prefs.ReceiptQrCaption, prefs.ReceiptTopMarginMm, prefs.ReceiptBottomMarginMm) = (size, align, caption, top, bottom);
                prefs.ReceiptCompact = compact;
            }
        }

        private void BtnPhysicalPrint_Click(object? sender, RoutedEventArgs e)
        {
            var devicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
            if (string.IsNullOrWhiteSpace(devicePath))
            {
                StatusText.Text = Tr.T(
                    "❌ Укажите порт принтера (LPT1, COM3 или имя очереди Windows).",
                    "❌ Принтердин портун көрсөтүңүз (LPT1, COM3 же Windows кезегинин аты).",
                    "❌ Specify the printer port (LPT1, COM3 or a Windows print queue name).",
                    "❌ Yazıcı portunu belirtin (LPT1, COM3 veya Windows yazdırma kuyruğu adı).",
                    "❌ Printer portini ko'rsating (LPT1, COM3 yoki Windows navbati nomi).");
                return;
            }

            // 2026-11-01 (LAN): у сетевого принтера отдельной пробы на потоке интерфейса нет — недоступность покажет сама печать (таймаут 3 с, в фоне)
            var probe = NetworkPrinterAddress.IsNetworkPort(devicePath) ? new PrinterPortService.PortProbeResult(true, "", "tcp") : PrinterPortService.ProbePort(devicePath);
            // 2026-12-05: LPT, выбранный вручную, всё равно пробуем напечатать — ошибку с советами покажет сама печать
            if (!probe.IsAvailable && !HardwarePortHelper.LooksLikeLptPort(devicePath))
            {
                StatusText.Text = Tr.T($"❌ Порт недоступен: {probe.Message}", $"❌ Порт жеткиликсиз: {probe.Message}", $"❌ Port unavailable: {probe.Message}", $"❌ Port kullanılamıyor: {probe.Message}", $"❌ Port mavjud emas: {probe.Message}");
                RefreshPrinterPortStatus();
                return;
            }

            ClearPrintError();

            try
            {
                var cfg = BuildReceiptSettingsFromUi();
                var contentSettings = BuildGraphicSettingsFromUi(devicePath);
                var storeName = StoreNameBox.Text ?? string.Empty;
                int retry = cfg.RetryCount;

                if (GraphicModeRadio.IsChecked == true)
                {
                    if (GraphicReceiptEnabledCheck.IsChecked != true)
                    {
                        StatusText.Text = Tr.T(
                            "❌ Графический чек выключен. Включите «Включить графический чек».",
                            "❌ Графикалык чек өчүк. «Макетти күйгүзүү» которгучун күйгүзүңүз.",
                            "❌ Graphic receipt is off. Turn on “Enable layout”.",
                            "❌ Grafik fiş kapalı. «Yerleşimi etkinleştir» anahtarını açın.",
                            "❌ Grafik chek o'chirilgan. «Maketni yoqish» almashtirgichini yoqing.");
                        return;
                    }

                    var settings = BuildGraphicSettingsFromUi(devicePath);
                    var bytes = ReceiptPrintService.GenerateGraphicTestBytes(settings, storeName);
                    ReceiptPrintService.SendRawBytes(devicePath, bytes, retry);
                    StatusText.Text = Tr.T(
                        $"✅ Графический чек ({bytes.Length} байт) отправлен на {devicePath}",
                        $"✅ Графикалык чек ({bytes.Length} байт) жөнөтүлдү: {devicePath}",
                        $"✅ Graphic receipt ({bytes.Length} bytes) sent to {devicePath}",
                        $"✅ Grafik fiş ({bytes.Length} bayt) gönderildi: {devicePath}",
                        $"✅ Grafik chek ({bytes.Length} bayt) yuborildi: {devicePath}");
                }
                else
                {
                    var (testText, charWidth) = BuildTextTestFromUi(); // 2026-12-28: тот же чек, что после продажи
                    var payload = EscPosTextReceiptPrinter.BuildEscPosPayload(cfg, testText, charWidth);
                    ReceiptPrintService.SendRawBytes(devicePath, payload, retry);
                    StatusText.Text = Tr.T(
                        $"✅ Текстовый ESC/POS чек ({payload.Length} байт) отправлен на {devicePath}",
                        $"✅ Тексттик ESC/POS чек ({payload.Length} байт) жөнөтүлдү: {devicePath}",
                        $"✅ Text ESC/POS receipt ({payload.Length} bytes) sent to {devicePath}",
                        $"✅ Metin ESC/POS fişi ({payload.Length} bayt) gönderildi: {devicePath}",
                        $"✅ Matnli ESC/POS chek ({payload.Length} bayt) yuborildi: {devicePath}");
                }

                RefreshPrinterPortStatus();
            }
            catch (Exception ex)
            {
                StatusText.Text = Tr.T(
                    $"❌ Ошибка печати в порт: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Портко басып чыгаруу катасы: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Error printing to the port: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Porta yazdırma hatası: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Portga chop etishda xato: {ServerOutageMonitor.PrintFailureText(ex)}");
                ShowPrintError(ex, devicePath);
                PosLogger.Log($"Физическая печать: {ex}", "PRINTER");
                RefreshPrinterPortStatus();
            }
        }

        private static void SelectComboByTag(ComboBox box, string value)
        {
            foreach (var item in box.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag?.ToString(), value, StringComparison.OrdinalIgnoreCase))
                {
                    box.SelectedItem = item;
                    return;
                }
            }
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }

        private void SelectGraphicFontSizeCombo(float fontSize) => SelectFontSizeCombo(GraphicFontSizeCombo, fontSize);

        private static void SelectFontSizeCombo(ComboBox combo, float fontSize)
        {
            foreach (var item in combo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag != null
                    && float.TryParse(item.Tag.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out float val)
                    && Math.Abs(val - fontSize) < 0.01f)
                {
                    combo.SelectedItem = item;
                    return;
                }
            }

            combo.SelectedIndex = 2;
        }

        private float ReadGraphicFontSizeFromUi()
        {
            if (GraphicFontSizeCombo.SelectedItem is ComboBoxItem sizeItem
                && sizeItem.Tag != null
                && float.TryParse(sizeItem.Tag.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out float size)
                && size > 0)
            {
                return size;
            }

            return TestReceiptLineBuilder.DefaultFontSizePt;
        }

        private async void LoadGraphicQrCode_Click(object? sender, RoutedEventArgs e)
        {
            var path = await PickImagePathAsync(Tr.T("Выберите QR-код (сохранится для будущего)", "QR-кодду тандаңыз (кийинкиге сакталат)", "Select a QR code (it will be saved for later)", "QR kodu seçin (sonraki kullanımlar için kaydedilir)", "QR-kodni tanlang (keyingi safar uchun saqlanadi)"));
            if (!string.IsNullOrEmpty(path))
            {
                var prefs = UserPreferences.Instance;
                prefs.QrCodePath = path;
                prefs.SaveToDisk();
                GraphicQrStatusText.Text = Tr.T(
                    $"✅ QR-код сохранён: {Path.GetFileName(path)}",
                    $"✅ QR-код сакталды: {Path.GetFileName(path)}",
                    $"✅ QR code saved: {Path.GetFileName(path)}",
                    $"✅ QR kodu kaydedildi: {Path.GetFileName(path)}",
                    $"✅ QR-kod saqlandi: {Path.GetFileName(path)}");
            }
        }

        private void DeleteGraphicQrCode_Click(object? sender, RoutedEventArgs e)
        {
            var prefs = UserPreferences.Instance;
            prefs.QrCodePath = "";
            prefs.SaveToDisk();
            GraphicQrStatusText.Text = Tr.T("QR-код не загружен", "QR-код жүктөлгөн эмес", "QR code not uploaded", "QR kodu yüklenmedi", "QR-kod yuklanmagan");
        }

        private async void TestGraphicPrint_Click(object? sender, RoutedEventArgs e)
        {
            if (!GraphicReceiptEnabledCheck.IsChecked == true)
            {
                StatusText.Text = Tr.T(
                    "❌ Графический чек выключен. Включите его в настройках (чекбокс «Включить графический чек»).",
                    "❌ Графикалык чек өчүк. Аны жөндөөлөрдөн күйгүзүңүз («Макетти күйгүзүү» которгучу).",
                    "❌ Graphic receipt is off. Turn it on in the settings (the “Enable layout” switch).",
                    "❌ Grafik fiş kapalı. Ayarlardan açın («Yerleşimi etkinleştir» anahtarı).",
                    "❌ Grafik chek o'chirilgan. Uni sozlamalarda yoqing («Maketni yoqish» almashtirgichi).");
                return;
            }

            if (GraphicModeRadio.IsChecked != true)
            {
                StatusText.Text = Tr.T(
                    "❌ Сейчас выбран текстовый режим. Переключите на графический в настройках.",
                    "❌ Азыр тексттик режим тандалган. Жөндөөлөрдөн графикалык режимге которуңуз.",
                    "❌ Text mode is currently selected. Switch to graphics mode in the settings.",
                    "❌ Şu anda metin modu seçili. Ayarlardan grafik moduna geçin.",
                    "❌ Hozir matn rejimi tanlangan. Sozlamalarda grafik rejimga o'tkazing.");
                return;
            }

            try
            {
                var devicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
                var settings = BuildGraphicSettingsFromUi(devicePath);
                var storeName = StoreNameBox.Text ?? string.Empty;
                var tempPdfPath = Path.Combine(Path.GetTempPath(), $"test_graphic_{Guid.NewGuid():N}.pdf");

                ReceiptPdfPreviewService.GenerateGraphicReceiptPdf(tempPdfPath, settings, storeName);

                PlatformLauncher.OpenFile(tempPdfPath); // 2026-11-06: В4 А5-05 — общий запуск файла
                StatusText.Text = Tr.T(
                    "Предпросмотр графического чека открыт в программе для просмотра PDF. Для физической печати нажмите «Печать в сам порт».",
                    "Графикалык чектин алдын ала көрүнүшү PDF көрүүчү программада ачылды. Кагазга басып чыгаруу үчүн порттун жанындагы «Текшерүү» баскычын басыңыз.",
                    "The graphic receipt preview is open in your PDF viewer. To print on paper, press “Test” next to the printer port.",
                    "Grafik fiş önizlemesi PDF görüntüleyicide açıldı. Kâğıda yazdırmak için yazıcı portunun yanındaki «Test» düğmesine basın.",
                    "Grafik chekning oldindan ko'rinishi PDF ko'ruvchi dasturda ochildi. Qog'ozga chop etish uchun printer porti yonidagi «Test» tugmasini bosing.");
            }
            catch (Exception ex)
            {
                StatusText.Text = Tr.T($"❌ Ошибка: {ServerOutageMonitor.UserText(ex)}", $"❌ Ката: {ServerOutageMonitor.UserText(ex)}", $"❌ Error: {ServerOutageMonitor.UserText(ex)}", $"❌ Hata: {ServerOutageMonitor.UserText(ex)}", $"❌ Xato: {ServerOutageMonitor.UserText(ex)}");
            }
        }

        private async void TestTextPrint_Click(object? sender, RoutedEventArgs e)
        {
            try
            {
                var cfg = BuildReceiptSettingsFromUi();
                var encoding = (ReceiptEncCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "wpc1251";
                int? escTable = null;
                if (ReceiptTableCombo.SelectedItem is ComboBoxItem tableItem
                    && int.TryParse(tableItem.Tag?.ToString(), out int tableByte))
                {
                    escTable = tableByte;
                }

                var (rawText, charWidth) = BuildTextTestFromUi();
                var testText = ReceiptSample.PreviewText(rawText, charWidth); // 2026-12-28: предпросмотр = то, что уйдёт на принтер
                var tempPdfPath = Path.Combine(Path.GetTempPath(), $"test_pos_{Guid.NewGuid():N}.pdf");

                ReceiptPdfPreviewService.GenerateTextReceiptPdf(tempPdfPath, testText, encoding, escTable);

                var dialog = new ReceiptPreviewDialog(Tr.T("Предпросмотр: Текстовый чек (ESC/POS)", "Алдын ала көрүү: тексттик чек (ESC/POS)", "Preview: text receipt (ESC/POS)", "Önizleme: metin fişi (ESC/POS)", "Oldindan ko'rish: matnli chek (ESC/POS)"), testText);
                await dialog.ShowDialog<bool>(this);
                StatusText.Text = Tr.T(
                    "Предпросмотр текстового чека готов. Для физической печати нажмите «Печать в сам порт».",
                    "Тексттик чектин алдын ала көрүнүшү даяр. Кагазга басып чыгаруу үчүн порттун жанындагы «Текшерүү» баскычын басыңыз.",
                    "The text receipt preview is ready. To print on paper, press “Test” next to the printer port.",
                    "Metin fişi önizlemesi hazır. Kâğıda yazdırmak için yazıcı portunun yanındaki «Test» düğmesine basın.",
                    "Matnli chekning oldindan ko'rinishi tayyor. Qog'ozga chop etish uchun printer porti yonidagi «Test» tugmasini bosing.");
            }
            catch (Exception ex)
            {
                StatusText.Text = Tr.T(
                    $"❌ Ошибка текстовой печати: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Тексттик басып чыгаруу катасы: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Text printing error: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Metin yazdırma hatası: {ServerOutageMonitor.PrintFailureText(ex)}",
                    $"❌ Matnli chop etishda xato: {ServerOutageMonitor.PrintFailureText(ex)}");
            }
        }

        /// <summary>2026-12-28: пробный чек текстового режима — настоящий чек продажи с ещё не сохранёнными полями страницы.</summary>
        private (string Text, int CharWidth) BuildTextTestFromUi()
        {
            var paperMm = ReadPaperWidthMmFromUi(ReceiptPaperWidthCombo);
            // 2026-10-01: пробная печать — с шириной из полей, ещё до сохранения.
            var charWidth = ReceiptPaperProfile.GetCharWidth(paperMm);
            if (int.TryParse(ReceiptCharWidthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uiChars)
                && uiChars is >= ReceiptPaperProfile.MinCharWidth and <= ReceiptPaperProfile.MaxCharWidth)
                charWidth = uiChars;
            var name = StoreNameBox.Text?.Trim();
            var header = new ReceiptHeader(
                ShowStoreNameCheck.IsChecked == true, string.IsNullOrEmpty(name) ? null : name,
                ShowInnCheck.IsChecked == true, UserPreferences.Instance.StoreInn,
                ShowAddressCheck.IsChecked == true, StoreAddressBox.Text?.Trim(),
                ShowReceiptNumberCheck.IsChecked == true, ShowDateCheck.IsChecked == true);
            return (ReceiptSample.BuildTestPrint(header, paperMm, charWidth, _printView.TapeCard.Compact), charWidth);
        }

        private ReceiptPrinterSettings BuildReceiptSettingsFromUi()
        {
            int? tableByte = null;
            if (ReceiptTableCombo.SelectedItem is ComboBoxItem tableItem
                && int.TryParse(tableItem.Tag?.ToString(), out int parsedTable))
            {
                tableByte = parsedTable;
            }

            int? escR = int.TryParse(ReceiptEscRBox.Text?.Trim(), out int parsedEscR) ? parsedEscR : null;
            int.TryParse(ReceiptRetryBox.Text?.Trim(), out int retry);

            return new ReceiptPrinterSettings
            {
                Enabled = ReceiptEnabledCheck.IsChecked == true,
                DevicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text),
                TextEncoding = (ReceiptEncCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "wpc1251",
                EscPosTableByte = tableByte,
                EscRByte = escR,
                RetryCount = retry >= 1 ? retry : 3,
            };
        }

        private GraphicReceiptSettings BuildGraphicSettingsFromUi(string devicePath)
        {
            var prefs = UserPreferences.Instance;
            var paperMm = ReadPaperWidthMmFromUi(ReceiptPaperWidthCombo);
            var paperWidth = ReceiptPaperProfile.GetRasterWidthPixels(paperMm);
            // 2026-10-01: пробная печать — с шириной из поля «Графика (точки)», ещё до сохранения.
            if (int.TryParse(GraphicWidthBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uiDots)
                && uiDots is >= ReceiptPaperProfile.MinDots and <= ReceiptPaperProfile.MaxDots)
                paperWidth = uiDots / 8 * 8;

            return new GraphicReceiptSettings
            {
                PaperWidthPixels = paperWidth,
                FontFamily = (GraphicFontCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                             ?? TestReceiptLineBuilder.FontFamily,
                FontSize = TestReceiptLineBuilder.ResolveFontSize(ReadGraphicFontSizeFromUi()),
                DevicePath = devicePath,
                ShowStoreName = ShowStoreNameCheck.IsChecked == true,
                ShowAddress = ShowAddressCheck.IsChecked == true,
                ShowInn = ShowInnCheck.IsChecked == true,
                ShowReceiptNumber = ShowReceiptNumberCheck.IsChecked == true,
                ShowDate = ShowDateCheck.IsChecked == true,
                ShowItems = ShowItemsCheck.IsChecked == true,
                ShowTotal = ShowTotalCheck.IsChecked == true,
                ShowQrCode = ShowQrCodeCheck.IsChecked == true,
                QrCodePath = prefs.QrCodePath,
                QrSizePx = ReceiptQrSizes.GraphicPx(_printView.TapeCard.SizeIndex), // 2026-12-01
                QrAlign = _printView.TapeCard.AlignIndex,
                StoreAddress = StoreAddressBox.Text?.Trim() ?? string.Empty,
                StoreInn = UserPreferences.Instance.StoreInn ?? string.Empty,
                GraphicPrintMode = GraphicModeRadio.IsChecked == true,
            };
        }
    }
}
