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
        private void ClickToCartMode_Changed(object? sender, RoutedEventArgs e)
        {
            var prefs = UserPreferences.Instance;
            prefs.SingleClickToCart = SingleClickToCartRadio.IsChecked == true;
            prefs.ResetManualAddQtyAfterAdd = ResetManualAddQtyCheck.IsChecked == true;
            prefs.SaveToDisk();
        }

        private string _loyaltyShown = ""; // 2026-12-04: что стояло в поле процента после загрузки или последнего сохранения

        /// <summary>2026-12-04: отправка процента на сервер (в тестах подменяется).</summary>
        internal Func<double, Task> SendLoyaltyPercent { get; set; } = percent => ServerLoyalty.SavePercentAsync(percent);

        /// <summary>2026-12-04: сохранить процент бонусов, если его изменили в поле. Не меняли — ничего не пишем (значение на сервере могли сменить с другой кассы).
        /// Не число или вне 0…100 — поле возвращается к сохранённому значению с объяснением.</summary>
        internal void CommitLoyaltyPercent()
        {
            var box = _operationsView.LoyaltyEarnPercentBox;
            var text = (box.Text ?? "").Trim();
            if (text == _loyaltyShown)
                return;
            var prefs = UserPreferences.Instance;
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value > 100)
            {
                var kept = MoneyText.Weight(prefs.LoyaltyEarnPercent, "0.##");
                box.Text = _loyaltyShown = kept;
                ShowLoyaltyStatus(Tr.T($"Процент бонусов не сохранён: введите число от 0 до 100. Оставлено {kept} %.",
                    $"Бонус пайызы сакталган жок: 0дөн 100гө чейинки сан киргизиңиз. {kept} % калтырылды.",
                    $"The bonus percentage was not saved: enter a number from 0 to 100. Kept {kept}%.",
                    $"Bonus yüzdesi kaydedilmedi: 0 ile 100 arasında bir sayı girin. %{kept} bırakıldı.",
                    $"Bonus foizi saqlanmadi: 0 dan 100 gacha son kiriting. {kept} % qoldirildi."));
                return;
            }
            box.Text = _loyaltyShown = MoneyText.Weight(value, "0.##"); // не больше двух знаков
            value = double.Parse(_loyaltyShown.Replace(',', '.'), CultureInfo.InvariantCulture);
            // 2026-10-05, запрос NurCRM: «процент начисления в настройку магазина» — общий для всех касс и приложения NurCRM.
            var toServer = Math.Abs(value - ServerLoyalty.EarnPercent) > 0.001;
            if (Math.Abs(value - prefs.LoyaltyEarnPercent) > 0.001)
            {
                prefs.LoyaltyEarnPercent = value;
                prefs.SaveToDisk();
            }
            ShowLoyaltyStatus(Tr.T($"Процент бонусов сохранён: {_loyaltyShown} %.", $"Бонус пайызы сакталды: {_loyaltyShown} %.", $"Bonus percentage saved: {_loyaltyShown}%.",
                $"Bonus yüzdesi kaydedildi: %{_loyaltyShown}.", $"Bonus foizi saqlandi: {_loyaltyShown} %."));
            if (toServer)
                _ = SaveLoyaltyPercentToServerAsync(value);
        }

        private void ShowLoyaltyStatus(string text)
        {
            _operationsView.LoyaltyEarnPercentStatus.Text = text;
            _operationsView.LoyaltyEarnPercentStatus.IsVisible = true;
        }

        /// <summary>2026-10-05: процент начисления бонусов — в настройку магазина на сервере (менять может владелец или администратор).</summary>
        private async Task SaveLoyaltyPercentToServerAsync(double percent)
        {
            await Task.Yield(); // 2026-12-04: мгновенный отказ не должен открывать окно прямо внутри «уход с поля» / «окно закрыто»
            try
            {
                await SendLoyaltyPercent(percent).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Бонусы: процент не сохранён на сервере ({ex.Message}).", "WARNING");
                var text = Tr.T("Процент бонусов сохранён на этой кассе, но не в настройке магазина на сервере: ",
                        "Бонус пайызы ушул кассада сакталды, бирок сервердеги дүкөн жөндөөсүндө эмес: ",
                        "The bonus percentage was saved on this till but not in the shop settings on the server: ",
                        "Bonus yüzdesi bu kasada kaydedildi ama sunucudaki mağaza ayarlarında değil: ",
                        "Bonus foizi shu kassada saqlandi, lekin serverdagi do'kon sozlamasida emas: ") + ServerOutageMonitor.UserText(ex);
                ShowLoyaltyStatus(text);
                // 2026-12-04: сохранение теперь и при уходе с поля/закрытии окна — окно сообщения только пока настройки на экране.
                if (IsVisible)
                    PosMessageBox.Show(this, text, Title ?? "", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void ScaleSaveRequested(object? sender, EventArgs e) => SaveScaleSettings();

        private void PrintSaveRequested(object? sender, EventArgs e) => SavePrintSettings();

        private void ScreenSaveRequested(object? sender, EventArgs e) => SaveScreenSettings();

        private bool SaveScaleSettings()
        {
            var prefs = UserPreferences.Instance;

            // 2026-11-21: в программе владельца «Весы» — только «Весы с этикетками» и «Штрих-код» (COM-весов и табло здесь нет, поля скрыты): правила префиксов и
            // единица суммы применяются и пишутся сразу. «Сохранить» подтверждает это (и снимает «несохранённое»), но не трогает COM-порты и службы весов.
            if (_scaleView.OwnerSectionMode)
            {
                prefs.SaveToDisk();
                _scaleView.SaveStatusText.Text = Tr.T("Сохранено. Правила штрих-кода и единица суммы применяются сразу.",
                    "Сакталды. Штрих-код эрежелери жана сумма бирдиги дароо колдонулат.",
                    "Saved. Barcode rules and the amount unit apply immediately.",
                    "Kaydedildi. Barkod kuralları ve tutar birimi hemen uygulanır.",
                    "Saqlandi. Shtrix-kod qoidalari va summa birligi darhol qo‘llaniladi.");
                _dirtyBaseline = null;
                return true;
            }

            // 2026-10-27, аудит С-22: мусор в «скорости» весов/табло молча превращался в 9600/2400 — теперь поле подсвечивается
            // красным, настройки не сохраняются (проверка до любых присваиваний).
            if (!TryReadBaud(ScaleBaudBox, 9600, out var baud)
                || !TryReadBaud(PoleDisplayBaudBox, 2400, out var poleDisplayBaud)
                || !TryReadBaud(_scaleView.Scale2BaudBox, 9600, out _)
                || !TryReadBaud(_scaleView.Scale3BaudBox, 9600, out _))
                return false;

            prefs.ScaleEnabled = ScaleEnabledCheck.IsChecked == true;
            prefs.ScaleComPort = GetSelectedScaleComPort();
            prefs.ScaleBaudRate = baud;
            prefs.ScaleRequestHex = string.IsNullOrWhiteSpace(ScaleHexBox.Text) ? null : ScaleHexBox.Text.Trim();
            int.TryParse(ScalePollBox.Text?.Trim(), out int poll);
            prefs.ScalePollMs = poll >= 0 ? poll : 0;

            try
            {
                if (prefs.ScaleEnabled)
                    ScaleReaderService.ValidateSettings(prefs.ToScaleSettings());
            }
            catch (Exception ex)
            {
                _scaleView.SaveStatusText.Text = Tr.T("Настройки не сохранены.", "Жөндөөлөр сакталган жок.", "Settings not saved.", "Ayarlar kaydedilmedi.", "Sozlamalar saqlanmadi.");
                PosMessageBox.Show(ServerOutageMonitor.UserText(ex), Tr.T("Настройки весов", "Тараза жөндөөлөрү", "Scale settings", "Tartı ayarları", "Tarozi sozlamalari"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return false;
            }

            var scale2 = ReadExtraScale(Scale2ComCombo, _scaleView.Scale2EnabledCheck, _scaleView.Scale2BaudBox);
            var scale3 = ReadExtraScale(Scale3ComCombo, _scaleView.Scale3EnabledCheck, _scaleView.Scale3BaudBox);
            var usedPorts = new List<string>();
            if (prefs.ScaleEnabled)
                usedPorts.Add(prefs.ScaleComPort);
            var extras = new[]
            {
                (Name: Tr.T("Весы 2", "Тараза 2", "Scale 2", "Tartı 2", "Tarozi 2"), Scale: scale2),
                (Name: Tr.T("Весы 3", "Тараза 3", "Scale 3", "Tartı 3", "Tarozi 3"), Scale: scale3),
            };
            foreach (var (name, extra) in extras)
            {
                if (!extra.Enabled)
                    continue;
                if (extra.Port.Length == 0 || usedPorts.Contains(extra.Port, StringComparer.OrdinalIgnoreCase))
                {
                    _scaleView.SaveStatusText.Text = Tr.T("Настройки не сохранены.", "Жөндөөлөр сакталган жок.", "Settings not saved.", "Ayarlar kaydedilmedi.", "Sozlamalar saqlanmadi.");
                    PosMessageBox.Show(extra.Port.Length == 0
                            ? Tr.T($"{name}: выберите COM-порт.", $"{name}: COM-портту тандаңыз.", $"{name}: select a COM port.", $"{name}: bir COM portu seçin.", $"{name}: COM portni tanlang.")
                            : Tr.T(
                                $"{name}: порт {extra.Port} уже занят другими весами — у каждых весов свой порт.",
                                $"{name}: {extra.Port} портун башка тараза колдонуп жатат — ар бир таразанын өз порту болушу керек.",
                                $"{name}: port {extra.Port} is already used by another scale — each scale needs its own port.",
                                $"{name}: {extra.Port} portu zaten başka bir tartı tarafından kullanılıyor — her tartının kendi portu olmalı.",
                                $"{name}: {extra.Port} portini boshqa tarozi band qilgan — har bir tarozining o'z porti bo'lishi kerak."),
                        Tr.T("Настройки весов", "Тараза жөндөөлөрү", "Scale settings", "Tartı ayarları", "Tarozi sozlamalari"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                    return false;
                }
                usedPorts.Add(extra.Port);
            }

            (prefs.Scale2Enabled, prefs.Scale2ComPort, prefs.Scale2BaudRate) = scale2;
            (prefs.Scale3Enabled, prefs.Scale3ComPort, prefs.Scale3BaudRate) = scale3;

            prefs.PoleDisplayEnabled = PoleDisplayEnabledCheck.IsChecked == true;
            prefs.PoleDisplayComPort = GetSelectedPoleDisplayComPort();
            prefs.PoleDisplayBaudRate = poleDisplayBaud;
            prefs.PoleDisplayProtocol = PoleDisplayService.NormalizeProtocol(
                (PoleDisplayProtocolCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());

            prefs.SaveToDisk();

            // Recreate the singleton reader so the new COM settings are used immediately.
            App.GetRequiredService<NurMarketKassa.Services.Hardware.IWeightScaleService>().Start();
            NurMarketKassa.Services.Hardware.PoleDisplayService.Instance.Start();
            _scaleView.SaveStatusText.Text = Tr.T("Настройки весов сохранены.", "Тараза жөндөөлөрү сакталды.", "Scale settings saved.", "Tartı ayarları kaydedildi.", "Tarozi sozlamalari saqlandi.");
            RefreshScalePortStatus();
            _dirtyBaseline = null; // 2026-10-27 (С-22): сохранено — следующая правка снова считается несохранённой
            return true;
        }

        private bool SavePrintSettings()
        {
            var prefs = UserPreferences.Instance;

            var receiptWasEnabled = prefs.ReceiptEnabled;
            prefs.ReceiptEnabled = ReceiptEnabledCheck.IsChecked == true;
            // 2026-09-29: печать чека включили здесь заново — окно оплаты снова предлагает печатать,
            // даже если раньше кассир выключил там «Напечатать чек» (UserPreferences.CheckoutPrintReceipt).
            if (!receiptWasEnabled && prefs.ReceiptEnabled)
                prefs.CheckoutPrintReceipt = null;
            prefs.ReceiptDevicePath = HardwarePortHelper.NormalizeLptPort(ReceiptLptBox.Text);
            // 2026-11-01 (LAN): сетевой адрес — в едином виде TCP:ХОСТ:ПОРТ; неверный адрес не сохраняется (прежний остаётся)
            if (NetworkPrinterAddress.IsNetworkPort(prefs.ReceiptDevicePath))
            {
                if (NetworkPrinterAddress.TryParse(prefs.ReceiptDevicePath, out _, out _, out var netError))
                {
                    prefs.ReceiptDevicePath = NetworkPrinterAddress.Canonical(prefs.ReceiptDevicePath);
                    NetworkPrinterAddress.Remember(prefs.ReceiptDevicePath);
                }
                else
                {
                    _printView.SaveStatusText.Text = Tr.T("Настройки не сохранены.", "Жөндөөлөр сакталган жок.", "Settings not saved.", "Ayarlar kaydedilmedi.", "Sozlamalar saqlanmadi.");
                    PosMessageBox.Show(netError ?? "", Tr.T("Настройки печати", "Басып чыгаруу жөндөөлөрү", "Print settings", "Yazdırma ayarları", "Chop etish sozlamalari"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                    return false;
                }
            }
            // 2026-11-01: принтер этикеток и штрихкодов — отдельная настройка (виртуальные PDF/XPS/OneNote/факс не запоминаются).
            if (LabelPrinterCombo.SelectedItem is DiscoveredPrinter labelPrinter && labelPrinter.DevicePath.Length == 0)
                prefs.LabelPrinterDevicePath = null; // «— не выбран —» / «Забыть принтер»: печать этикеток без принтера покажет подсказку «Настройки → Печать»
            else if (LabelPrinterCombo.SelectedItem is DiscoveredPrinter labelPrinter2 && !labelPrinter2.IsVirtual)
            {
                prefs.LabelPrinterDevicePath = labelPrinter2.DevicePath;
                if (NetworkPrinterAddress.IsNetworkPort(labelPrinter2.DevicePath))
                    NetworkPrinterAddress.Remember(labelPrinter2.DevicePath);
            }
            CommitLoyaltyPercent(); // 2026-12-04: процент бонусов сохраняется на «Операциях»; здесь — только если правка ещё не записана

            prefs.CashDrawerEnabled = CashDrawerEnabledCheck.IsChecked == true;
            prefs.CashDrawerPin =
                CashDrawerPinCombo.SelectedItem is ComboBoxItem pinItem &&
                int.TryParse(pinItem.Tag?.ToString(), out int drawerPin)
                    ? drawerPin
                    : 0;
            prefs.ReceiptPaperWidthMm = ReadPaperWidthMmFromUi(ReceiptPaperWidthCombo);
            ApplyPrintWidthToPrefs(prefs);
            prefs.GraphicPaperWidthPixels = ReceiptPaperProfile.GetRasterWidthPixels(prefs.ReceiptPaperWidthMm);
            prefs.ReceiptEncoding = (ReceiptEncCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "wpc1251";

            prefs.ReceiptEscPosTable = null;
            if (ReceiptTableCombo.SelectedItem is ComboBoxItem tableItem && int.TryParse(tableItem.Tag?.ToString(), out int tableByte))
                prefs.ReceiptEscPosTable = tableByte;
            if (int.TryParse(ReceiptEscRBox.Text?.Trim(), out int escR))
                prefs.ReceiptEscR = escR;
            else
                prefs.ReceiptEscR = null;
            int.TryParse(ReceiptRetryBox.Text?.Trim(), out int retry);
            prefs.ReceiptRetryCount = retry >= 1 ? retry : 3;

            try
            {
                if (prefs.ReceiptEnabled)
                    EscPosTextReceiptPrinter.ValidateSettings(prefs.ToReceiptPrinterSettings());
            }
            catch (Exception ex)
            {
                _printView.SaveStatusText.Text = Tr.T("Настройки не сохранены.", "Жөндөөлөр сакталган жок.", "Settings not saved.", "Ayarlar kaydedilmedi.", "Sozlamalar saqlanmadi.");
                PosMessageBox.Show(ServerOutageMonitor.UserText(ex), Tr.T("Настройки печати", "Басып чыгаруу жөндөөлөрү", "Print settings", "Yazdırma ayarları", "Chop etish sozlamalari"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return false;
            }

            prefs.ShowStoreName = ShowStoreNameCheck.IsChecked == true;
            prefs.ShowAddress = ShowAddressCheck.IsChecked == true;
            prefs.ShowReceiptNumber = ShowReceiptNumberCheck.IsChecked == true;
            prefs.ShowDate = ShowDateCheck.IsChecked == true;
            prefs.ShowItems = ShowItemsCheck.IsChecked == true;
            prefs.ShowTotal = ShowTotalCheck.IsChecked == true;
            prefs.ShowQrCode = ShowQrCodeCheck.IsChecked == true;
            prefs.PrintReceiptLinkQr = PrintReceiptLinkQrCheck.IsChecked == true;
            _printView.TapeCard.Apply(prefs); // 2026-12-01: отступы и QR чека
            prefs.PrintShopQr = PrintShopQrCheck.IsChecked == true;
            prefs.ReceiptItemBarcode = ReceiptItemBarcodeCheck.IsChecked == true; // 2026-11-27
            prefs.ReceiptItemBarcodeOwnLine = ReceiptItemBarcodeOwnLineCheck.IsChecked == true;

            // 2026-11-21 (владелец: данные чека — только во вкладке «Чек»): были на странице «Экран».
            prefs.StoreName = StoreNameBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(prefs.StoreName))
                prefs.StoreName = "MARKET PLUS";
            prefs.StoreAddress = StoreAddressBox.Text?.Trim() ?? string.Empty;
            prefs.StoreInn = _printView.StoreInnBox.Text?.Trim() ?? string.Empty; // 2026-11-19: ИНН вводится вручную и сохраняется
            prefs.ShowInn = ShowInnCheck.IsChecked == true;

            prefs.GraphicReceiptEnabled = GraphicReceiptEnabledCheck.IsChecked == true;
            prefs.GraphicFontSize = ReadGraphicFontSizeFromUi();

            if (TextModeRadio.IsChecked == true)
                prefs.SelectedPrintMode = PrintMode.Text;
            else if (GraphicModeRadio.IsChecked == true)
                prefs.SelectedPrintMode = PrintMode.Graphic;

            prefs.GraphicPaperWidthPixels = ReceiptPaperProfile.GetRasterWidthPixels(prefs.ReceiptPaperWidthMm);

            var fontItem = GraphicFontCombo.SelectedItem as ComboBoxItem;
            prefs.GraphicFontFamily = fontItem?.Tag?.ToString() ?? "Consolas";

            prefs.SaveToDisk();
            _printView.SaveStatusText.Text = Tr.T("Настройки печати сохранены.", "Басып чыгаруу жөндөөлөрү сакталды.", "Print settings saved.", "Yazdırma ayarları kaydedildi.", "Chop etish sozlamalari saqlandi.");
            RefreshPrinterPortStatus();
            _dirtyBaseline = null; // 2026-10-27 (С-22)
            return true;
        }

        private bool SaveScreenSettings()
        {
            var prefs = UserPreferences.Instance;

            var lowPerfChanged = prefs.LowPerformanceMode != (LowPerformanceModeCheck.IsChecked == true);
            prefs.LowPerformanceMode = LowPerformanceModeCheck.IsChecked == true;

            // 2026-10-27, аудит С-21: режим окна применяется при запуске кассы — запоминаем, менялся ли он, и говорим об этом.
            var fullscreenChanged = prefs.Fullscreen != (FullscreenCheck.IsChecked == true)
                || prefs.TrueFullscreen != (TrueFullscreenCheck.IsChecked == true);
            prefs.Fullscreen = FullscreenCheck.IsChecked == true;
            prefs.TrueFullscreen = TrueFullscreenCheck.IsChecked == true;
            prefs.Autostart = AutostartCheck.IsChecked == true;
            prefs.AutoShowTouchKeyboard = AutoTouchKeyboardCheck.IsChecked == true;
            prefs.OwnScreenKeyboard = OwnKeyboardCheck.IsChecked == true; // 2026-12-03: выключили — открытая своя клавиатура прячется
            if (!prefs.OwnScreenKeyboard)
                NurMarketKassa.AvaloniaHost.Services.OwnKeyboard.Hide();
            prefs.ShowCatalogPhotos = ShowCatalogPhotosCheck.IsChecked == true;
            foreach (var product in CatalogCacheService.Products)
                product.RefreshPhotoVisibility();

            prefs.UiScalePercent = UiScaleSlider.Value;
            App.GetRequiredService<MainWindowHostBridge>().Window?.RefreshUiScale();
            UiScaleHelper.NotifyPreferenceChanged(); // 2026-11-01: и программа владельца
            RefreshUiScale();

            var newLanguage = LanguageRadios().FirstOrDefault(r => r.Radio.IsChecked == true).Language;
            if (prefs.Language != newLanguage)
            {
                prefs.Language = newLanguage;
                LocalizationManager.Apply(newLanguage);
            }

            var selectedCashbox = _screenView.SelectedCashbox;
            var cashboxChanged = prefs.PreferredCashboxId != selectedCashbox.Id;
            prefs.PreferredCashboxId = selectedCashbox.Id;
            prefs.PreferredCashboxName = selectedCashbox.Id is null ? null : selectedCashbox.Name;
            if (cashboxChanged && string.IsNullOrWhiteSpace(App.PosCashboxId))
            {
                // Смена ещё не открыта — можно применить выбор сразу, без перезапуска кассы.
                if (selectedCashbox.Id is { } id)
                {
                    App.PosCashboxId = id;
                    NurMarketKassa.App.PosCashboxId = id;
                }
            }
            else if (cashboxChanged)
            {
                // 2026-11-02 (приёмка 1.17.73, п. 1): нужно перезапустить смену/кассу — окном, не гаснущей плашкой.
                App.GetRequiredService<IUserPrompts>()
                    .ShowWarning(Tr.T(
                        "Касса изменена. Применится после перезапуска смены/кассы.",
                        "Касса өзгөртүлдү. Смена же касса кайра ачылгандан кийин күчүнө кирет.",
                        "Till changed. It takes effect after the shift or the till is restarted.",
                        "Kasa değiştirildi. Vardiya veya kasa yeniden başlatıldıktan sonra geçerli olur.",
                        "Kassa o'zgartirildi. Smena yoki kassa qayta ishga tushirilgandan keyin kuchga kiradi."));
            }
            prefs.SingleClickToCart = SingleClickToCartRadio.IsChecked == true;
            prefs.ResetManualAddQtyAfterAdd = ResetManualAddQtyCheck.IsChecked == true;

            // 2026-11-21: название, адрес, ИНН и «ИНН в чеке» теперь на странице «Печать → Чек» и сохраняются в SavePrintSettings.

            prefs.SaveToDisk();
            AutostartHelper.SyncFromPreference(prefs.Autostart);
            _screenView.SaveStatusText.Text = lowPerfChanged
                ? Tr.T(
                    "Настройки экрана сохранены. «Лёгкий интерфейс» применён сразу, перезапуск не нужен.",
                    "Экран жөндөөлөрү сакталды. «Жеңил интерфейс» дароо колдонулду, кайра иштетүү керек эмес.",
                    "Screen settings saved. “Light interface” applied right away, no restart needed.",
                    "Ekran ayarları kaydedildi. «Hafif arayüz» hemen uygulandı, yeniden başlatma gerekmez.",
                    "Ekran sozlamalari saqlandi. «Yengil interfeys» darhol qo'llandi, qayta ishga tushirish shart emas.")
                : Tr.T("Настройки экрана сохранены.", "Экран жөндөөлөрү сакталды.", "Screen settings saved.", "Ekran ayarları kaydedildi.", "Ekran sozlamalari saqlandi.");
            _dirtyBaseline = null; // 2026-10-27 (С-22)
            if (fullscreenChanged)
                _screenView.SaveStatusText.Text += " " + Tr.T(
                    "Полноэкранный режим применится после перезапуска кассы.",
                    "Толук экран режими кассаны кайра иштеткенден кийин колдонулат.",
                    "Full-screen mode will apply after the till is restarted.",
                    "Tam ekran modu kasa yeniden başlatıldıktan sonra uygulanır.",
                    "To'liq ekran rejimi kassa qayta ishga tushirilgandan keyin qo'llanadi.");
            return true;
        }

        private void RefreshCatalogDiagnostics()
        {
            if (CatalogDiagnosticsText == null)
                return;

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? Tr.T("неизвестно", "белгисиз", "unknown", "bilinmiyor", "noma'lum");
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var dbPath = DatabaseService.Instance.DatabasePath;
            var dbSizeText = File.Exists(dbPath)
                ? $"{new FileInfo(dbPath).Length / 1024.0 / 1024.0:F2} {Tr.T("МБ", "МБ", "MB", "MB", "MB")}"
                : Tr.T("файл не найден", "файл табылган жок", "file not found", "dosya bulunamadı", "fayl topilmadi");
            var lastSync = CatalogCacheService.LastSyncTime is { } syncedAt
                ? syncedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")
                : Tr.T("ещё не выполнялась", "азырынча аткарыла элек", "never", "henüz yapılmadı", "hali bajarilmagan");
            var crashReportsCount = CrashReportService.PendingReportCount();

            CatalogDiagnosticsText.Text =
                Tr.T($"Версия приложения: {version}\n", $"Колдонмонун версиясы: {version}\n", $"App version: {version}\n", $"Uygulama sürümü: {version}\n", $"Dastur versiyasi: {version}\n") +
                Tr.T($"Рабочая директория: {baseDir}\n", $"Иштөө директориясы: {baseDir}\n", $"Working directory: {baseDir}\n", $"Çalışma dizini: {baseDir}\n", $"Ish katalogi: {baseDir}\n") +
                Tr.T($"Локальная база: {dbPath} ({dbSizeText})\n", $"Жергиликтүү база: {dbPath} ({dbSizeText})\n", $"Local database: {dbPath} ({dbSizeText})\n", $"Yerel veritabanı: {dbPath} ({dbSizeText})\n", $"Mahalliy baza: {dbPath} ({dbSizeText})\n") +
                Tr.T($"Товаров в кэше каталога: {CatalogCacheService.Products.Count}\n", $"Каталог кэшиндеги товарлар: {CatalogCacheService.Products.Count}\n", $"Products in catalog cache: {CatalogCacheService.Products.Count}\n", $"Katalog önbelleğindeki ürünler: {CatalogCacheService.Products.Count}\n", $"Katalog keshidagi mahsulotlar: {CatalogCacheService.Products.Count}\n") +
                Tr.T($"Последняя синхронизация каталога: {lastSync}\n", $"Каталогдун акыркы синхрондоштуруусу: {lastSync}\n", $"Last catalog sync: {lastSync}\n", $"Son katalog senkronizasyonu: {lastSync}\n", $"Katalogning oxirgi sinxronlanishi: {lastSync}\n") +
                Tr.T($"Необработанных отчётов об ошибках: {crashReportsCount}", $"Иштетиле элек ката отчёттору: {crashReportsCount}", $"Unprocessed error reports: {crashReportsCount}", $"İşlenmemiş hata raporları: {crashReportsCount}", $"Ko'rib chiqilmagan xato hisobotlari: {crashReportsCount}");
        }

        private IBrush ThemeBrush(string key, IBrush fallback) =>
            Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true
            && value is IBrush brush
                ? brush
                : fallback;

        private async Task<string?> PickImagePathAsync(string title)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(Tr.T("Изображения", "Сүрөттөр", "Images", "Görseller", "Rasmlar")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp" } }
                }
            });
            return files.Count > 0 ? await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.PermanentPathAsync(files[0]).ConfigureAwait(true) : null; // 2026-11-05 (А4-06): QR банка на Android — копия в папку данных
        }
    }
}
