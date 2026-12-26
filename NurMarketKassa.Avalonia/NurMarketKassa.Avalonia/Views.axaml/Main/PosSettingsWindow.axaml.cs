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
    public partial class PosSettingsWindow : Window, IOwnerSection
    {
        public SettingsViewModel SettingsVm { get; }

        // 2026-11-01 (Р-6): первым полем — до создания страниц; запоминание переводов Tr.T только пока окно строится (выключается сразу
        // после конструктора и на время NavigateTo), чтобы не нагружать всю программу.
        private readonly IDisposable _trCapture = Tr.BeginCapture();
        private readonly ScaleSettingsView _scaleView = new();
        private readonly PrintSettingsView _printView = new();
        private readonly ScreenSettingsView _screenView = new();
        private readonly MonitorSettingsView _monitorView;
        private readonly UpdatesSettingsView _updatesView = new();
        private readonly OperationsSettingsView _operationsView = new();
        private AiSettingsView? _aiView; // 2026-11-19 (п. 1 владельца): вкладка «ИИ» — карточки ИИ из «Операций», создаётся при первом показе
        private readonly SettingsView _customizationView = new();
        private readonly AccountView _accountView = new();
        // 2026-11-21 (владелец: «Убрать ИИ и Сотрудники из настроек КАССЫ!»): страница «Сотрудники» создаётся только там, где вкладка есть (OwnerOnlySettings.EmployeesAllowed) — в кассе не строится и сеть не дёргает.
        private readonly EmployeesSettingsView? _employeesView = NurMarketKassa.Services.OwnerOnlySettings.EmployeesAllowed ? new() : null;
        private readonly KeyBindingsSettingsView _keysView = new();

        private Button[] _navButtons = Array.Empty<Button>();

        // --- Scale ---
        private CheckBox ScaleEnabledCheck => _scaleView.ScaleEnabledCheck;
        private ComboBox ScaleComCombo => _scaleView.ScaleComCombo;
        private ComboBox Scale2ComCombo => _scaleView.Scale2ComCombo;
        private ComboBox Scale3ComCombo => _scaleView.Scale3ComCombo;
        private TextBlock StatusScalePortText => _scaleView.StatusScalePortText;
        private TextBox ScaleBaudBox => _scaleView.ScaleBaudBox;
        private TextBox ScaleHexBox => _scaleView.ScaleHexBox;
        private TextBox ScalePollBox => _scaleView.ScalePollBox;
        private Border ScaleAlert => _scaleView.ScaleAlert;
        private TextBlock ScaleAlertText => _scaleView.ScaleAlertText;

        // --- Pole display (дисплей цены покупателя) ---
        private CheckBox PoleDisplayEnabledCheck => _scaleView.PoleDisplayEnabledCheck;
        private ComboBox PoleDisplayComCombo => _scaleView.PoleDisplayComCombo;
        private TextBox PoleDisplayBaudBox => _scaleView.PoleDisplayBaudBox;
        private Button TestPoleDisplayButton => _scaleView.TestPoleDisplayButton;
        private Border PoleDisplayAlert => _scaleView.PoleDisplayAlert;
        private TextBlock PoleDisplayAlertText => _scaleView.PoleDisplayAlertText;
        private ComboBox PoleDisplayProtocolCombo => _scaleView.PoleDisplayProtocolCombo;
        private Button FindPoleDisplayButton => _scaleView.FindPoleDisplayButton;
        private WrapPanel PoleDisplayProbePanel => _scaleView.PoleDisplayProbePanel;

        // --- Print ---
        private CheckBox ReceiptEnabledCheck => _printView.ReceiptEnabledCheck;
        private TextBox ReceiptLptBox => _printView.ReceiptLptBox;
        private ComboBox DiscoveredPrintersCombo => _printView.DiscoveredPrintersCombo;
        private Button BtnFindPrinters => _printView.BtnFindPrinters;
        private ComboBox LabelPrinterCombo => _printView.LabelPrinterCombo;
        private Button BtnFindLabelPrinters => _printView.BtnFindLabelPrinters;
        private TextBlock StatusPortText => _printView.StatusPortText;
        private Button BtnPhysicalPrint => _printView.BtnPhysicalPrint;
        private TextBox ReceiptRetryBox => _printView.ReceiptRetryBox;
        private CheckBox CashDrawerEnabledCheck => _printView.CashDrawerEnabledCheck;
        private ComboBox CashDrawerPinCombo => _printView.CashDrawerPinCombo;
        private Button BtnTestCashDrawer => _printView.BtnTestCashDrawer;
        private ComboBox ReceiptPaperWidthCombo => _printView.ReceiptPaperWidthCombo;
        private TextBox GraphicWidthBox => _printView.GraphicWidthBox;
        private TextBox ReceiptCharWidthBox => _printView.ReceiptCharWidthBox;
        // 2026-10-01: своя ширина печати для 58 и 80 мм (0 — стандарт); правки в полях держим
        // здесь, пока кассир переключает ширину ленты, и сохраняем вместе с остальными настройками.
        private int _charWidth58, _charWidth80, _dots58, _dots80;
        private int _shownPaperMm;
        // 2026-10-05, владелец: «XP-80 — невозможно настроить ширину». Вариант списка «80 мм — 42 симв.» (XP-80 и похожие).
        private const string Narrow80Tag = "80n";
        private const int Narrow80Chars = 42, Narrow80Dots = 512;
        private bool _shownNarrow80;
        private RadioButton TextModeRadio => _printView.TextModeRadio;
        private RadioButton GraphicModeRadio => _printView.GraphicModeRadio;
        private ComboBox ReceiptEncCombo => _printView.ReceiptEncCombo;
        private ComboBox ReceiptTableCombo => _printView.ReceiptTableCombo;
        private TextBox ReceiptEscRBox => _printView.ReceiptEscRBox;
        private CheckBox GraphicReceiptEnabledCheck => _printView.GraphicReceiptEnabledCheck;
        private ComboBox GraphicFontCombo => _printView.GraphicFontCombo;
        private ComboBox GraphicFontSizeCombo => _printView.GraphicFontSizeCombo;
        private CheckBox ShowStoreNameCheck => _printView.ShowStoreNameCheck;
        private CheckBox ShowAddressCheck => _printView.ShowAddressCheck;
        private CheckBox ShowReceiptNumberCheck => _printView.ShowReceiptNumberCheck;
        private CheckBox ShowDateCheck => _printView.ShowDateCheck;
        private CheckBox ShowItemsCheck => _printView.ShowItemsCheck;
        private CheckBox ShowTotalCheck => _printView.ShowTotalCheck;
        private CheckBox ShowQrCodeCheck => _printView.ShowQrCodeCheck;
        private CheckBox PrintReceiptLinkQrCheck => _printView.PrintReceiptLinkQrCheck;
        private CheckBox PrintShopQrCheck => _printView.PrintShopQrCheck; // 2026-11-26: QR витрины на чеке
        private CheckBox ReceiptItemBarcodeCheck => _printView.ReceiptItemBarcodeCheck; // 2026-11-27: штрихкод товара в чеке
        private CheckBox ReceiptItemBarcodeOwnLineCheck => _printView.ReceiptItemBarcodeOwnLineCheck;
        private TextBlock GraphicQrStatusText => _printView.GraphicQrStatusText;
        private TextBox StatusText => _printView.StatusText;
        private Border PrintErrorPanel => _printView.PrintErrorPanel;
        private TextBox TxtPrintErrorDetails => _printView.TxtPrintErrorDetails;

        // --- Screen ---
        private CheckBox FullscreenCheck => _screenView.FullscreenCheck;
        private CheckBox TrueFullscreenCheck => _screenView.TrueFullscreenCheck;
        private CheckBox LowPerformanceModeCheck => _screenView.LowPerformanceModeCheck;
        private CheckBox AutostartCheck => _screenView.AutostartCheck;
        private CheckBox AutoTouchKeyboardCheck => _screenView.AutoTouchKeyboardCheck;
        private CheckBox OwnKeyboardCheck => _screenView.OwnKeyboardCheck;
        private CheckBox ShowCatalogPhotosCheck => _screenView.ShowCatalogPhotosCheck;
        private RadioButton LanguageRussianRadio => _screenView.LanguageRussianRadio;
        private RadioButton LanguageKyrgyzRadio => _screenView.LanguageKyrgyzRadio;
        private RadioButton LanguageTurkishRadio => _screenView.LanguageTurkishRadio;
        private RadioButton LanguageUzbekRadio => _screenView.LanguageUzbekRadio;
        private RadioButton LanguageEnglishRadio => _screenView.LanguageEnglishRadio;

        /// <summary>2026-11-06: набор платных функций изменился (ключ или покупка на сайте, ServerAddons) — платные языки показываются/прячутся сразу. Приходит из любого потока.</summary>
        private void OnLanguagePackMaybeChanged() => Dispatcher.UIThread.Post(() =>
        {
            foreach (var (radio, language) in LanguageRadios())
                radio.IsVisible = LanguagePackGate.IsAvailable(language);
            _screenView.LanguagePackHint.IsVisible = !LanguagePackGate.IsUnlocked;
            RefreshOwnerScalesTab();
            _scaleView.RefreshKassaScalesTab(); // 2026-12-04 (этап 4): купили или отключили «Весы» при открытых Настройках кассы — вкладка появляется / прячется сразу
        });

        /// <summary>2026-11-20, владелец: «весы в настройки засунь» — в программе владельца «Весы» — страница Настроек (пункт меню ☰ убран); видна, как был виден пункт:
        /// тариф (TariffGate.CanUseScales) и «Разделы меню» (ключ scales); право «Настройки» нужно для самого окна. В кассе вкладка всегда.</summary>
        private void RefreshOwnerScalesTab()
        {
            if (!NurMarketKassa.Services.AppMode.IsOwner)
            {
                // 2026-12-11: в кассе — купили весы при открытых Настройках → вкладка появляется; отключили → прячется.
                var kassaShow = !HideUnboughtScalesTab();
                if (NavScales.IsVisible != kassaShow)
                {
                    NavScales.IsVisible = kassaShow;
                    if (!kassaShow && NavScales.Classes.Contains("nav-active"))
                        NavigateTo(1);
                    Dispatcher.UIThread.Post(UpdateNavColumns, DispatcherPriority.Loaded);
                }
                return;
            }
            // 2026-11-30 (задача I): страница видна и на «Старте», «Мини» и «Своё» без дополнения — на ней бесплатная вкладка «Штрих-код: вес / сумма», а в «Весах с этикетками» — плашка «Подключить».
            var show = !SectionVisibility.IsHidden("scales");
            if (NavScales.IsVisible == show)
                return;
            NavScales.IsVisible = show;
            if (!show && NavScales.Classes.Contains("nav-active"))
                NavigateTo(2);
            Dispatcher.UIThread.Post(UpdateNavColumns, DispatcherPriority.Loaded);
        }

        /// <summary>2026-12-11: вкладка «Весы» в кассе скрыта, если тариф платный («Старт», «Мини», «Своё»), схема «Старта» включена, весы не куплены и на этом ПК весы не настроены.</summary>
        internal static bool HideUnboughtScalesTab()
        {
            if (NurMarketKassa.Services.AppMode.IsOwner || !NurMarketKassa.Services.PaidTools.StartSchemeEnabled || !TariffGate.PaidOnlyIfBought || TariffGate.CanUseScales)
                return false;
            // 2026-12-16 (решение владельца: «весы на кассу в маркетплейс»): владелец и администратор видят «Весы» и без покупки — «Весы с этикетками» ведут на плитку модуля в Маркетплейсе (ScaleSettingsView).
            if (TariffGate.ScalesPlanForKassa && NurMarketKassa.Services.EmployeeAccessGate.CurrentUserIsOwnerOrAdmin())
                return false;
            try
            {
                if (UserPreferences.Instance.ScaleEnabled || LabelScaleStore.InUse())
                    return false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
            return true;
        }

        /// <summary>Радиокнопка ↔ язык, в обе стороны — единственное место, которое надо
        /// расширить, если появится ещё один язык интерфейса.</summary>
        private IEnumerable<(RadioButton Radio, AppLanguage Language)> LanguageRadios()
        {
            yield return (LanguageRussianRadio, AppLanguage.Russian);
            yield return (LanguageKyrgyzRadio, AppLanguage.Kyrgyz);
            yield return (LanguageTurkishRadio, AppLanguage.Turkish);
            yield return (LanguageUzbekRadio, AppLanguage.Uzbek);
            yield return (LanguageEnglishRadio, AppLanguage.English);
        }
        private ComboBox CashboxCombo => _screenView.CashboxCombo;
        private TextBox StoreNameBox => _printView.StoreNameBox;
        private TextBox StoreAddressBox => _printView.StoreAddressBox;
        private CheckBox ShowInnCheck => _printView.ShowInnCheck;
        private RadioButton DoubleClickToCartRadio => _screenView.DoubleClickToCartRadio;
        private RadioButton SingleClickToCartRadio => _screenView.SingleClickToCartRadio;
        private CheckBox ResetManualAddQtyCheck => _screenView.ResetManualAddQtyCheck;
        private CheckBox DebtPrepayChoiceCheck => _operationsView.DebtPrepayChoiceCheck;
        private CheckBox SellWithoutStockCheck => _operationsView.SellWithoutStockCheck; // 2026-11-21
        private bool _syncingSellIntoMinus;

        /// <summary>2026-12-26 (аудит кассы, п.6): переключатель «в минус» доступен владельцу/админу и только когда общие настройки магазина получены и их можно менять.</summary>
        private void UpdateSellIntoMinusAccess()
        {
            var writable = SettingsCloudSync.CompanySettingsLoaded && SettingsCloudSync.CompanySettingsWritable
                           && (AppMode.IsOwner || NurMarketKassa.AvaloniaHost.Services.QuickReceiptAccess.IsOwnerOrAdmin);
            SellWithoutStockCheck.IsEnabled = writable;
            ToolTip.SetTip(SellWithoutStockCheck, writable ? null : Tr.T(
                "Меняет владелец или администратор, когда настройки магазина получены с сервера.",
                "Дүкөндүн жөндөөлөрү серверден алынганда ээси же администратор өзгөртөт.",
                "The owner or an administrator can change this once the shop settings are received from the server.",
                "Mağaza ayarları sunucudan alınınca sahip veya yönetici değiştirebilir.",
                "Do'kon sozlamalari serverdan olinganda egasi yoki administrator o'zgartiradi."));
        }

        private void OnCloudAppliedSellIntoMinus() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _syncingSellIntoMinus = true;
            try
            {
                SellWithoutStockCheck.IsChecked = UserPreferences.Instance.SellWithoutStock;
            }
            finally
            {
                _syncingSellIntoMinus = false;
            }
            UpdateSellIntoMinusAccess();
        });
        private TextBox DebtPenaltyBox => _printView.DebtPenaltyBox;
        private TextBox RentalPenaltyBox => _printView.RentalPenaltyBox;
        private TextBox OfflineDebtMaxBox => _operationsView.OfflineDebtMaxBox;
        private Slider UiScaleSlider => _screenView.UiScaleSlider;

        // --- Updates ---
        private TextBlock AppVersionText => _updatesView.AppVersionText;
        private Button CheckUpdateButton => _updatesView.CheckUpdateButton;
        private ProgressBar UpdateProgressBar => _updatesView.UpdateProgressBar;
        private TextBlock UpdateStatusText => _updatesView.UpdateStatusText;
        private Button UpdateNowButton => _updatesView.UpdateNowButton;
        private Control ManualUpdatePanel => _updatesView.ManualUpdatePanel;
        private Button ManualDownloadButton => _updatesView.ManualDownloadButton;
        private Button ManualHowButton => _updatesView.ManualHowButton;
        private TextBlock CatalogDiagnosticsText => _updatesView.CatalogDiagnosticsText;
        private TextBlock WhatsNewTitleText => _updatesView.WhatsNewTitleText;
        private TextBlock WhatsNewText => _updatesView.WhatsNewText;
        private Button ShowVersionsButton => _updatesView.ShowVersionsButton;
        private StackPanel VersionsListPanel => _updatesView.VersionsListPanel;

        public PosSettingsWindow() : this(ResolveSettingsViewModel())
        {
        }

        private static SettingsViewModel ResolveSettingsViewModel() =>
            NurMarketKassa.AvaloniaHost.App.GetRequiredService<SettingsViewModel>();

        /// <summary>Масштаб интерфейса (Настройки → Экран → "Масштаб") применяется и к самому
        /// окну настроек, не только к MainWindow — чтобы изменение было видно сразу, не закрывая
        /// это окно (см. ScreenSettingsView.UiScaleChanged, подписка в WireChildEvents).</summary>
        // 2026-10-27, аудит В-10: страницы настроек прокручиваются, поэтому подгонка — по ширине (высота 560 вместо 820): на 1024×600
        // окно настроек сжималось дважды (0,65) и текст становился нечитаемым.
        internal void RefreshUiScale() => UiScaleHelper.Apply(UiScaleTransform, 1000, 560);

        public PosSettingsWindow(SettingsViewModel settingsVm)
        {
            SettingsVm = settingsVm;
            // 2026-11-01 (Р-6): конструктор синхронный — Post выполнится после него; запоминание переводов выключается.
            Dispatcher.UIThread.Post(() => _trCapture.Dispose(), DispatcherPriority.Send);
            DataContext = this;
            InitializeComponent();
            // 2026-10-29: окно известно опросу общих настроек (SettingsCloudSync.EditingProbe) — см. HasUnsavedEdits.
            lock (Instances)
                Instances.Add(new WeakReference<PosSettingsWindow>(this));
            // 2026-10-23 (аудит Б-9): заголовок системной рамки — цветом темы кассы.
            NurMarketKassa.AvaloniaHost.Services.WindowChrome.Apply(this);
            this.FitToScreen();
            // 2026-10-05, снимок владельца с телефона: отдельная колонка «Закрыть» справа отнимала у вкладок
            // треть ширины, а крестик закрытия на Android и так есть в заголовке окна.
            if (OperatingSystem.IsAndroid())
                SidebarCloseButton.IsVisible = false;

            _customizationView.DataContext = SettingsVm;
            _monitorView = new MonitorSettingsView(new MonitorSettingsViewModel(
                this, App.GetRequiredService<AvaloniaCustomerDisplayService>()));
            WireChildEvents();
            _operationsView.LoadBankQrSettings();
            // 2026-11-20: вкладка «ИИ» создаётся сразу — карточки ИИ снимаются с «Операций» до первого показа (раньше висели там, пока не откроешь «ИИ»).
            // 2026-11-21: в кассе вкладки «ИИ» нет — страница не строится, карточки ИИ снимаются с «Операций» в OperationsSettingsView.
            if (NurMarketKassa.Services.OwnerOnlySettings.Allowed)
            {
                _aiView = new AiSettingsView(_operationsView);
                _operationsView.OpenAiTab = () => NavigateTo(10);
            }

            _navButtons = new[] { NavScales, NavPrint, NavScreen, NavMonitor, NavUpdates, NavOperations, NavCustomization, NavAccount, NavEmployees, NavKeys, NavAi };
            // 2026-11-01 («дизайн верхних кнопок»): стрелки прокрутки ряда вкладок — подсказка и имя для диктора на 5 языках.
            var navPrev = Tr.T("Назад", "Артка", "Previous", "Geri", "Orqaga");
            var navNext = Tr.T("Вперёд", "Алдыга", "Next", "İleri", "Oldinga");
            ToolTip.SetTip(NavScrollLeft, navPrev);
            Avalonia.Automation.AutomationProperties.SetName(NavScrollLeft, navPrev);
            ToolTip.SetTip(NavScrollRight, navNext);
            Avalonia.Automation.AutomationProperties.SetName(NavScrollRight, navNext);
            // Клавиши кассира в программе владельца не нужны: там нет ни чека, ни каталога.
            NavKeys.IsVisible = !NurMarketKassa.Services.AppMode.IsOwner;
            // 2026-11-21: «Сотрудники» и «ИИ» — только в программе владельца: в кассе кнопок нет в дереве совсем (ряд вкладок не «дырявый»).
            if (!NurMarketKassa.Services.OwnerOnlySettings.EmployeesAllowed)
            {
                NavEmployees.IsVisible = false;
                NavTabsGrid.Children.Remove(NavEmployees);
            }
            if (!NurMarketKassa.Services.OwnerOnlySettings.Allowed)
            {
                NavAi.IsVisible = false;
                NavTabsGrid.Children.Remove(NavAi);
            }
            // 2026-10-05, владелец: «убери кастомизацию из настроек» — вкладка (обои, «стекло», размытие) скрыта;
            // код вкладки оставлен, вернуть — убрать эту строку.
            NavCustomization.IsVisible = false;
            // 2026-12-11 (решение владельца: на «Старте» не купленное в Настройках не показывается): «Монитор» (экран покупателя) — модуль «Касса Плюс», тот же, что у «Проверки цены».
            if (NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.PriceCheck))
                NavMonitor.IsVisible = false;
            // 2026-12-11 (владелец по снимку: «если весы не куплены — что тут делает „Весы / штрих-код“?»): на «Старте», «Мини» и «Своё» без весов вкладки «Весы» в кассе нет.
            // Уже настроенные весы (COM-весы на кассе или этикеточные) не прячем — правило «настроенное продолжает работать».
            if (HideUnboughtScalesTab())
                NavScales.IsVisible = false;
            // 2026-10-20, аудит программы владельца (п. 11): у программы владельца своя папка настроек (%APPDATA%\NurMarketOwner),
            // касса берёт свои — весы, принтер чеков и экран покупателя здесь кассу не меняют. Вкладки железа скрыты,
            // сверху подпись, окно — «Настройки»; первая вкладка — «Экран» (язык, масштаб, вид меню, «Оплата долга»).
            // В кассе всё как было.
            if (NurMarketKassa.Services.AppMode.IsOwner)
            {
                // 2026-11-20, владелец: «весы в настройки засунь» — «Весы» здесь страница Настроек (вкладки «Весы с этикетками» и «Штрих-код»), пункт меню ☰ убран.
                // OwnerSectionMode — до первого показа (RefreshPluCardVisibility по Loaded); «Весы на кассе» (COM) и «Табло цены» остаются на ПК кассы.
                _scaleView.OwnerSectionMode = true;
                NavScales.IsVisible = !SectionVisibility.IsHidden("scales"); // 2026-11-30 (задача I): см. RefreshOwnerScalesTab
                // 2026-11-11, запрос владельца «настройки печати тоже в владельца добавь»: вкладка «Печать» видна и в программе владельца
                // (принтер этикеток/ценников/накладных ЭТОЙ программы; настройки принтера чеков кассы задаются на ПК кассы — подпись сверху).
                NavMonitor.IsVisible = false;
                Classes.Add("owner-mode");
                OwnerHardwareHint.IsVisible = true;
                ApplyOwnerModeTexts();
                NavigateTo(2);
            }
            else
                NavigateTo(NavScales.IsVisible ? 0 : 1); // 2026-12-11: «Весы» скрыты (не куплены на «Старте») — открываем «Печать»
            // 2026-09-29, владелец: «настройки таб меню сделай» — вкладки сверху; ряд пересчитывается
            // при смене ширины окна (масштаб, 800×600, раздел владельца) и языка (подписи другой длины).
            NavBar.SizeChanged += (_, e) =>
            {
                if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                    Dispatcher.UIThread.Post(UpdateNavColumns, DispatcherPriority.Loaded);
            };
            Tr.LanguageChanged += OnNavLanguageChanged;
            TariffGate.PacksChanged += OnLanguagePackMaybeChanged; // 2026-11-06: «Языковой пакет» купили на сайте при открытых Настройках — языки открываются без перезапуска
            Closed += (_, _) => { Tr.LanguageChanged -= OnNavLanguageChanged; TariffGate.PacksChanged -= OnLanguagePackMaybeChanged; _trCapture.Dispose(); Tr.ClearCaptured(); };
            // 2026-11-01 (Р-6, П-1 приёмки): скрытое окно (раздел владельца) не держит запомненные переводы.
            DetachedFromVisualTree += (_, _) => Tr.ClearCaptured();
            // 2026-10-27, аудит С-22: правки на вкладках «Весы / Печать / Экран» при закрытии окна без «Сохранить» терялись молча.
            // Состояние полей запоминается перед первым действием пользователя; при закрытии, если оно изменилось, — вопрос.
            AddHandler(PointerPressedEvent, (_, _) => _dirtyBaseline ??= SnapshotEditable(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            AddHandler(KeyDownEvent, (_, _) => _dirtyBaseline ??= SnapshotEditable(), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            Closing += OnSettingsClosing;
            // 2026-10-27 (Д/У Настроек): низкое окно — класс short (см. PosSettingsWindow.axaml, стиль SettingsHeaderCard)
            SizeChanged += (_, e) => { var low = e.NewSize.Height < 640; if (Classes.Contains("short") != low) Classes.Set("short", low); };
            // 2026-10-20 (живой аудит кассы, К17): подсказка обещала «Применяется сразу, без перезапуска кассы», а язык
            // менялся только после «Сохранить». Теперь — сразу по нажатию (и запоминается); «Сохранить» ничего не ломает.
            foreach (var (radio, language) in LanguageRadios())
            {
                radio.IsCheckedChanged += (_, _) =>
                {
                    var prefs = UserPreferences.Instance;
                    if (radio.IsChecked != true || prefs.Language == language)
                        return;
                    prefs.Language = language;
                    LocalizationManager.Apply(language);
                    prefs.SaveToDisk();
                    PosLogger.Log($"Язык кассы изменён в настройках сразу: {language}.", "SETTINGS");
                };
            }
            // 2026-09-30, владелец: «оптимизация экрана настроек к каждому экрану» — на узкой странице
            // строки в несколько колонок встают столбиком (Views/Settings/SettingsReflow.cs).
            ContentHost.SizeChanged += (_, e) =>
            {
                if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                    ReflowPage();
            };

            FullscreenHelper.Apply(this);

            RefreshUiScale();

            var prefs = UserPreferences.Instance;

            // Карточка процента бонусов видна только после покупки программы лояльности —
            // без неё настройка бессмысленна (баллы не начисляются вообще).
            _operationsView.LoyaltyCard.IsVisible = prefs.LoyaltyEnabled;
            _loyaltyShown = MoneyText.Weight(prefs.LoyaltyEarnPercent, "0.##"); // 2026-12-05: запятая, как все числа на экране
            _operationsView.LoyaltyEarnPercentBox.Text = _loyaltyShown;
            // 2026-12-04: раньше процент, введённый на «Операциях», сохраняла только «Сохранить» вкладки «Печать» и он молча терялся — теперь пишется там, где вводится.
            _operationsView.LoyaltyEarnPercentBox.LostFocus += (_, _) => CommitLoyaltyPercent();
            _operationsView.LoyaltyEarnPercentBox.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter)
                    CommitLoyaltyPercent();
            };
            _operationsView.DetachedFromVisualTree += (_, _) => CommitLoyaltyPercent();
            Closed += (_, _) => CommitLoyaltyPercent();

            ScaleEnabledCheck.IsChecked = prefs.ScaleEnabled;
            ScaleBaudBox.Text = prefs.ScaleBaudRate.ToString();
            ScaleHexBox.Text = prefs.ScaleRequestHex ?? "";
            ScalePollBox.Text = prefs.ScalePollMs.ToString();
            _scaleView.LoadLanScaleSettings();
            _scaleView.LoadScaleBrand();

            PoleDisplayEnabledCheck.IsChecked = prefs.PoleDisplayEnabled;
            PoleDisplayBaudBox.Text = prefs.PoleDisplayBaudRate.ToString();
            _scaleView.PoleDisplayProtocolLabel.Text = Tr.T("Тип табло", "Табло түрү", "Display type", "Ekran türü", "Tablo turi");
            _scaleView.PoleDisplayDescText.Text = Tr.T(
                "Табло цены для покупателя на COM-порту (не второй монитор). Цифровое табло «0.00» (как на моноблоках CY25) обычно работает на 2400 бод; если не знаете порт — нажмите «Найти табло».",
                "COM-порттогу сатып алуучу үчүн баа таблосу (экинчи монитор эмес). «0.00» сандык таблосу (CY25 моноблокторундагыдай) адатта 2400 бод менен иштейт; портту билбесеңиз — «Таблону табуу» баскычын басыңыз.",
                "Customer price display on a COM port (not a second monitor). A numeric “0.00” display (as on CY25 terminals) usually runs at 2400 baud; if you don't know the port, press “Find display”.",
                "COM portundaki müşteri fiyat ekranı (ikinci monitör değil). «0.00» sayısal ekran (CY25 hepsi bir arada cihazlardaki gibi) genellikle 2400 baud ile çalışır; portu bilmiyorsanız «Ekranı bul» düğmesine basın.",
                "COM portga ulangan xaridor narx tablosi (ikkinchi monitor emas). «0.00» raqamli tablo (CY25 monobloklaridagi kabi) odatda 2400 bod tezlikda ishlaydi; portni bilmasangiz — «Tabloni topish» tugmasini bosing.");
            FindPoleDisplayButton.Content = Tr.T("Найти табло", "Таблону табуу", "Find display", "Ekranı bul", "Tabloni topish");
            PoleDisplayProtocolCombo.ItemsSource = new[]
            {
                new ComboBoxItem
                {
                    Tag = PoleDisplayService.ProtocolLed,
                    Content = Tr.T("Цифровое табло «0.00» (8 цифр, LED)", "Сандык табло «0.00» (8 сан, LED)",
                        "Numeric display “0.00” (8 digits, LED)", "Sayısal ekran «0.00» (8 hane, LED)", "Raqamli tablo «0.00» (8 raqam, LED)"),
                },
                new ComboBoxItem
                {
                    Tag = PoleDisplayService.ProtocolText,
                    Content = Tr.T("Текстовый дисплей, 2 строки (CD5220)", "Тексттик дисплей, 2 сап (CD5220)",
                        "Text display, 2 lines (CD5220)", "Metin ekranı, 2 satır (CD5220)", "Matnli displey, 2 qator (CD5220)"),
                },
            };
            SelectComboByTag(PoleDisplayProtocolCombo, PoleDisplayService.NormalizeProtocol(prefs.PoleDisplayProtocol));

            ReceiptEnabledCheck.IsChecked = prefs.ReceiptEnabled;
            ReceiptLptBox.Text = prefs.ReceiptDevicePath;
            _printView.ReceiptNetPanel.SetAddress(prefs.ReceiptDevicePath); // 2026-11-01: «Сеть (LAN)» принтера чеков
            ReceiptEscRBox.Text = prefs.ReceiptEscR?.ToString() ?? "";
            ReceiptRetryBox.Text = prefs.ReceiptRetryCount.ToString();
            CashDrawerEnabledCheck.IsChecked = prefs.CashDrawerEnabled;
            SelectComboByTag(CashDrawerPinCombo, prefs.CashDrawerPin.ToString(CultureInfo.InvariantCulture));

            _charWidth58 = prefs.ReceiptCharWidth58;
            _charWidth80 = prefs.ReceiptCharWidth80;
            _dots58 = prefs.ReceiptDots58;
            _dots80 = prefs.ReceiptDots80;
            _shownPaperMm = 0;
            _shownNarrow80 = ReceiptPaperProfile.NormalizePaperWidthMm(prefs.ReceiptPaperWidthMm) >= ReceiptPaperProfile.Paper80mm
                             && _charWidth80 == Narrow80Chars && _dots80 is 0 or Narrow80Dots;
            SelectComboByTag(ReceiptPaperWidthCombo, _shownNarrow80 ? Narrow80Tag : prefs.ReceiptPaperWidthMm.ToString(CultureInfo.InvariantCulture));
            ApplyPaperWidthToUi(prefs.ReceiptPaperWidthMm);

            FullscreenCheck.IsChecked = prefs.Fullscreen;
            TrueFullscreenCheck.IsChecked = prefs.TrueFullscreen;
            LowPerformanceModeCheck.IsChecked = prefs.LowPerformanceMode;
#if NURANDROID
            AddAndroidOrientationRow(); // 2026-11-06: В4 А4-20 — ориентация экрана Android-кассы
#endif
            AutostartCheck.IsChecked = prefs.Autostart || AutostartHelper.IsEnabled();
            AutoTouchKeyboardCheck.IsChecked = prefs.AutoShowTouchKeyboard;
            OwnKeyboardCheck.IsChecked = prefs.OwnScreenKeyboard; // 2026-12-03
            ShowCatalogPhotosCheck.IsChecked = prefs.ShowCatalogPhotos;
            foreach (var (radio, language) in LanguageRadios())
            {
                // Платный «Языковой пакет» (2026-09-07): без активации видны только русский и кыргызский.
                radio.IsVisible = LanguagePackGate.IsAvailable(language);
                radio.IsChecked = prefs.Language == language;
            }
            _screenView.LanguagePackHint.IsVisible = !LanguagePackGate.IsUnlocked;
            UiScaleSlider.Value = prefs.UiScalePercent;
            _screenView.PreselectCashbox(prefs.PreferredCashboxId, prefs.PreferredCashboxName);
            StoreNameBox.Text = prefs.StoreName;
            StoreAddressBox.Text = prefs.StoreAddress;
            _printView.StoreInnBox.Text = prefs.StoreInn;
            ShowInnCheck.IsChecked = prefs.ShowInn;
            ShowStoreNameCheck.IsChecked = prefs.ShowStoreName;
            ShowAddressCheck.IsChecked = prefs.ShowAddress;
            ShowReceiptNumberCheck.IsChecked = prefs.ShowReceiptNumber;
            ShowDateCheck.IsChecked = prefs.ShowDate;
            ShowItemsCheck.IsChecked = prefs.ShowItems;
            ShowTotalCheck.IsChecked = prefs.ShowTotal;
            ShowQrCodeCheck.IsChecked = prefs.ShowQrCode;
            PrintReceiptLinkQrCheck.IsChecked = prefs.PrintReceiptLinkQr;
            _printView.TapeCard.Load(prefs); // 2026-12-01: отступы и QR чека
            PrintShopQrCheck.IsChecked = prefs.PrintShopQr;
            ReceiptItemBarcodeCheck.IsChecked = prefs.ReceiptItemBarcode;
            ReceiptItemBarcodeOwnLineCheck.IsChecked = prefs.ReceiptItemBarcodeOwnLine;

            DoubleClickToCartRadio.IsChecked = !prefs.SingleClickToCart;
            SingleClickToCartRadio.IsChecked = prefs.SingleClickToCart;
            ResetManualAddQtyCheck.IsChecked = prefs.ResetManualAddQtyAfterAdd;
            DebtPrepayChoiceCheck.IsChecked = prefs.DebtPrepaymentChooseMethod;
            SellWithoutStockCheck.IsChecked = prefs.SellWithoutStock; // 2026-11-21
            DebtPenaltyBox.Text = prefs.DebtLatePenaltyText;
            RentalPenaltyBox.Text = prefs.RentalLatePenaltyPerDay > 0 ? prefs.RentalLatePenaltyPerDay.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "";
            OfflineDebtMaxBox.Text = prefs.OfflineDebtMaxPerClient > 0 ? prefs.OfflineDebtMaxPerClient.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "";

            // Вид кассы (раскладка) выбирается карточками прямо в ScreenSettingsView
            // (2026-09-28, шесть раскладок вместо двух радиокнопок) и применяется сразу.

            var ports = ScaleReaderService.GetAvailablePorts().ToList();
            if (!ports.Contains(prefs.ScaleComPort, StringComparer.OrdinalIgnoreCase))
                ports.Insert(0, prefs.ScaleComPort);
            ScaleComCombo.ItemsSource = ports;
            SelectScaleComPort(prefs.ScaleComPort);
            RefreshScalePortStatus();

            // Дополнительные весы (2026-09-26): тот же список COM-портов, свой выбор у каждых.
            _scaleView.ExtraScalesTitle.Text = Tr.T("Дополнительные весы", "Кошумча таразалар", "Additional scales", "Ek tartılar", "Qo'shimcha tarozilar");
            _scaleView.ExtraScalesDesc.Text = Tr.T(
                "До трёх весов одновременно. Касса берёт вес с тех весов, на которых лежит товар. Запрос веса и интервал — как у основных весов.",
                "Бир убакта үч таразага чейин. Касса товар турган таразадан салмакты алат. Салмак суроосу жана аралык — негизги таразадагыдай.",
                "Up to three scales at once. The till reads the weight from whichever scale the item is on. Weight request and polling interval are the same as for the main scale.",
                "Aynı anda üç tartıya kadar. Kasa, ağırlığı ürünün üzerinde durduğu tartıdan alır. Ağırlık sorgusu ve sorgulama aralığı ana tartıdakiyle aynıdır.",
                "Bir vaqtning o'zida uchtagacha tarozi. Kassa og'irlikni mahsulot turgan tarozidan oladi. Og'irlik so'rovi va interval — asosiy tarozidagi kabi.");
            _scaleView.Scale2Label.Text = Tr.T("Весы 2", "Тараза 2", "Scale 2", "Tartı 2", "Tarozi 2");
            _scaleView.Scale3Label.Text = Tr.T("Весы 3", "Тараза 3", "Scale 3", "Tartı 3", "Tarozi 3");
            FillExtraScale(Scale2ComCombo, _scaleView.Scale2EnabledCheck, _scaleView.Scale2BaudBox, prefs.Scale2Enabled, prefs.Scale2ComPort, prefs.Scale2BaudRate);
            FillExtraScale(Scale3ComCombo, _scaleView.Scale3EnabledCheck, _scaleView.Scale3BaudBox, prefs.Scale3Enabled, prefs.Scale3ComPort, prefs.Scale3BaudRate);
            // 2026-09-29, владелец: блок «Дополнительные весы» убран из настроек — виден, только
            // если доп. весы уже включены (чтобы у такого магазина осталась возможность их выключить).
            _scaleView.ExtraScalesCard.IsVisible = prefs.Scale2Enabled || prefs.Scale3Enabled;

            // Полный список подключения (спулер здесь не участвует, но WinUSB/LPT/COM/raw-USB —
            // да), а не только COM-порты: у пользователя дисплей цены оказался USB-устройством,
            // которое не появлялось в списке ScaleReaderService.GetAvailablePorts() (тот видит
            // только настоящие COM-порты) — см. PoleDisplayService, 2026-09-04.
            var poleDisplayPorts = PrinterDiscoveryService.Discover().ToList();
            if (!string.IsNullOrWhiteSpace(prefs.PoleDisplayComPort) &&
                !poleDisplayPorts.Any(p => string.Equals(p.DevicePath, prefs.PoleDisplayComPort, StringComparison.OrdinalIgnoreCase)))
            {
                poleDisplayPorts.Insert(0, new DiscoveredPrinter($"🔌 {prefs.PoleDisplayComPort}", prefs.PoleDisplayComPort));
            }
            PoleDisplayComCombo.ItemsSource = poleDisplayPorts;
            PoleDisplayComCombo.SelectedItem = poleDisplayPorts.FirstOrDefault(p =>
                string.Equals(p.DevicePath, prefs.PoleDisplayComPort, StringComparison.OrdinalIgnoreCase))
                ?? poleDisplayPorts.FirstOrDefault(p => !p.NotDetected); // 2026-12-05: «вручную (не обнаружен)» сам не подставляется

            SelectComboByTag(ReceiptEncCombo, prefs.ReceiptEncoding.ToLowerInvariant());
            string tableTag = prefs.ReceiptEscPosTable?.ToString() ?? "";
            foreach (var item in ReceiptTableCombo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag?.ToString() == tableTag)
                {
                    ReceiptTableCombo.SelectedItem = item;
                    break;
                }
            }
            if (ReceiptTableCombo.SelectedItem == null && ReceiptTableCombo.Items.Count > 0)
                ReceiptTableCombo.SelectedIndex = 0;

            GraphicReceiptEnabledCheck.IsChecked = prefs.GraphicReceiptEnabled;
            TextModeRadio.IsChecked = prefs.SelectedPrintMode == PrintMode.Text;
            GraphicModeRadio.IsChecked = prefs.SelectedPrintMode == PrintMode.Graphic;
            // 2026-11-06: В4 АЛ-3 — графический чек рисовал System.Drawing (только Windows), поэтому на Linux и Android режим «Графика» был закрыт.
            // 2026-11-06 (В18): теперь графический чек рисует Skia (GraphicReceiptSkia) — режим доступен везде; на настоящем принтере Linux/Android не проверялся.

            SelectComboByTag(GraphicFontCombo, TestReceiptLineBuilder.FontFamily);

            string savedFont = prefs.GraphicFontFamily;
            foreach (var item in GraphicFontCombo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag?.ToString() == savedFont)
                {
                    GraphicFontCombo.SelectedItem = item;
                    break;
                }
            }
            if (GraphicFontCombo.SelectedItem == null)
                GraphicFontCombo.SelectedIndex = 0;

            var fontSize = prefs.GraphicFontSize > 0 ? prefs.GraphicFontSize : TestReceiptLineBuilder.DefaultFontSizePt;
            if (prefs.GraphicFontSize <= 0)
                prefs.GraphicFontSize = TestReceiptLineBuilder.DefaultFontSizePt;

            SelectGraphicFontSizeCombo(fontSize);

            if (!string.IsNullOrEmpty(prefs.QrCodePath))
                GraphicQrStatusText.Text = Tr.T(
                    $"✅ QR-код сохранён: {Path.GetFileName(prefs.QrCodePath)}",
                    $"✅ QR-код сакталды: {Path.GetFileName(prefs.QrCodePath)}",
                    $"✅ QR code saved: {Path.GetFileName(prefs.QrCodePath)}",
                    $"✅ QR kodu kaydedildi: {Path.GetFileName(prefs.QrCodePath)}",
                    $"✅ QR-kod saqlandi: {Path.GetFileName(prefs.QrCodePath)}");
            else
                GraphicQrStatusText.Text = Tr.T("QR-код не загружен", "QR-код жүктөлгөн эмес", "QR code not uploaded", "QR kodu yüklenmedi", "QR-kod yuklanmagan");

            // Метка "Текущая версия:" уже выводится отдельным TextBlock над этим ("currentVersionLabel") —
            // здесь только само значение, без повторения подписи и без языка, привязанного к коду.
            AppVersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "—";
            RefreshWhatsNew();
            RefreshCatalogDiagnostics();
            RefreshPrinterPortStatus();
            RefreshDiscoveredPrinters();
            RefreshLabelPrinters();
        }

        /// <summary>Список изменений установленной версии. Он и раньше существовал
        /// (AppChangelog, на пяти языках), но показывался ОДИН раз всплывающим окном сразу
        /// после обновления и больше нигде — открыть его повторно было негде.</summary>
        private void RefreshWhatsNew()
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
            WhatsNewTitleText.Text = Tr.T(
                $"Что нового в версии {version}",
                $"{version} версиясындагы жаңылыктар",
                $"What's new in version {version}",
                $"{version} sürümünde neler yeni",
                $"{version} versiyasida nima yangi");
            WhatsNewText.Text = NurMarketKassa.Services.AppChangelog.LatestAsBulletedText();
        }

        private void WireChildEvents()
        {
            ScaleComCombo.SelectionChanged += ScaleComCombo_SelectionChanged;
            _scaleView.CheckScaleButton.Click += CheckScale_Click;
            _scaleView.SaveRequested += ScaleSaveRequested;
            TestPoleDisplayButton.Click += TestPoleDisplay_Click;
            FindPoleDisplayButton.Click += FindPoleDisplay_Click;

            ReceiptLptBox.TextChanged += ReceiptLptBox_TextChanged;
            BtnFindPrinters.Click += FindPrinters_Click;
            BtnFindLabelPrinters.Click += (_, _) => RefreshLabelPrinters();
            // 2026-11-01 (LAN): адрес принтера чеков из блока «Сеть» сразу попадает в поле порта; принтер этикеток — по «Использовать этот принтер»
            _printView.ReceiptNetPanel.AddressApplied += (_, _) =>
            {
                if (_printView.ReceiptNetPanel.CurrentAddress is { } netAddress && !string.Equals(ReceiptLptBox.Text, netAddress, StringComparison.OrdinalIgnoreCase))
                    ReceiptLptBox.Text = netAddress;
            };
            _printView.LabelNetPanel.UseRequested += (_, address) => UseLabelNetwork(address);
            _printView.BtnForgetLabelPrinter.Click += ForgetLabelPrinter_Click;
            LabelPrinterCombo.SelectionChanged += LabelPrinterCombo_SelectionChanged;
            DiscoveredPrintersCombo.SelectionChanged += DiscoveredPrintersCombo_SelectionChanged;
            ReceiptPaperWidthCombo.SelectionChanged += ReceiptPaperWidthCombo_SelectionChanged;
            BtnPhysicalPrint.Click += BtnPhysicalPrint_Click;
            _printView.TapeCard.TestButton.Click += TestQrPrint_Click; // 2026-12-01
            BtnTestCashDrawer.Click += BtnTestCashDrawer_Click;
            _printView.TestTextPrintButton.Click += TestTextPrint_Click;
            _printView.TestGraphicPrintButton.Click += TestGraphicPrint_Click;
            _printView.LoadGraphicQrButton.Click += LoadGraphicQrCode_Click;
            _printView.DeleteGraphicQrButton.Click += DeleteGraphicQrCode_Click;
            _printView.SaveRequested += PrintSaveRequested;
            WirePrinterWizard(); // 2026-11-13: мастер «Подключить принтер» и диагностика (PosSettingsWindow.PrinterWizard.cs)

            DoubleClickToCartRadio.IsCheckedChanged += ClickToCartMode_Changed;
            SingleClickToCartRadio.IsCheckedChanged += ClickToCartMode_Changed;
            ResetManualAddQtyCheck.IsCheckedChanged += ClickToCartMode_Changed;
            // 2026-11-21, владелец: «если товара нет на складе, кассир может продавать в минус». 2026-12-25: с 1.18.15 по умолчанию выключено (ключ SellIntoMinus); сохраняется сразу (общее для магазина — уходит на другие кассы через SettingsCloudSync).
            _operationsView.SellWithoutStockLabel.Text = Tr.T("Продавать товар без остатка (в минус)", "Калдыксыз товарды сатуу (минуска)", "Sell products without stock (into negative)",
                "Stoksuz ürün sat (eksiye)", "Qoldiqsiz mahsulotni sotish (minusga)");
            _operationsView.SellWithoutStockHint.Text = Tr.T(
                "Включено — кассир может добавить в чек и продать товар, которого нет на складе или не хватает: касса не блокирует и ничего не спрашивает, лишь отмечает «остаток будет в минусе». Остаток на сервере уйдёт в минус; такие продажи видны в «Неотправленном» с пометкой. Выключено — касса не даст продать сверх остатка (предложит пополнить склад).",
                "Күйгүзүлгөн — кассир кампада жок же жетишпеген товарды чекке кошуп сата алат: касса тоскоол болбойт, суроо бербейт, «калдык минуста болот» деп гана белгилейт. Серверде калдык минуска кетет; мындай сатуулар «Жөнөтүлбөгөндө» белги менен көрүнөт. Өчүрүлгөн — касса калдыктан ашык сатууга жол бербейт (кампаны толуктоону сунуштайт).",
                "On — the cashier can add and sell a product that is out of stock or short: the till does not block or ask anything, it only notes “stock will go negative”. The stock on the server goes negative; such sales are marked in “Unsent”. Off — the till will not sell more than the stock (it offers to restock).",
                "Açık — kasiyer stokta olmayan veya yetersiz ürünü fişe ekleyip satabilir: kasa engellemez, soru sormaz, yalnızca «stok eksiye düşecek» diye işaretler. Sunucudaki stok eksiye düşer; bu satışlar «Gönderilmeyenler»de işaretle görünür. Kapalı — kasa stoktan fazla satışa izin vermez (stok eklemeyi önerir).",
                "Yoqilgan — kassir omborda yo'q yoki yetmaydigan mahsulotni chekka qo'shib sota oladi: kassa to'smaydi, so'ramaydi, faqat «qoldiq minusda bo'ladi» deb belgilaydi. Serverda qoldiq minusga ketadi; bunday sotuvlar «Yuborilmaganlar»da belgi bilan ko'rinadi. O'chirilgan — kassa qoldiqdan ortiq sotishga yo'l qo'ymaydi (omborni to'ldirishni taklif qiladi).");
            SellWithoutStockCheck.IsCheckedChanged += (_, _) =>
            {
                if (_syncingSellIntoMinus)
                    return;
                UserPreferences.Instance.SellWithoutStock = SellWithoutStockCheck.IsChecked == true;
                UserPreferences.Instance.SaveToDisk();
            };
            // 2026-12-26 (аудит кассы, п.6): «в минус» — общее правило магазина (CompanyKeys). Кассир мог включить его у себя: на сервер не уходило (403),
            // но на этой кассе действовало до следующего изменения в облаке. Менять — только владелец/администратор, когда общие настройки получены (как в «Купонах»).
            // Облако применило новое значение — галочка показывает его.
            UpdateSellIntoMinusAccess();
            SettingsCloudSync.Applied += OnCloudAppliedSellIntoMinus;
            Closed += (_, _) => SettingsCloudSync.Applied -= OnCloudAppliedSellIntoMinus;
            WireNegativeSalePin(); // 2026-12-25 (аудит владельца №16, п. 3): PIN владельца на продажу в минус (PosSettingsWindow.NegativeSalePin.cs)
            // 2026-10-03: выбор способа предоплаты долга — сохраняется сразу.
            DebtPrepayChoiceCheck.IsCheckedChanged += (_, _) =>
            {
                UserPreferences.Instance.DebtPrepaymentChooseMethod = DebtPrepayChoiceCheck.IsChecked == true;
                UserPreferences.Instance.SaveToDisk();
            };
            // 2026-10-06, владелец: «в чеке — инфо о штрафе за просрочку» (долг и прокат). Сохраняется через секунду после ввода.
            _printView.DebtPenaltyLabel.Text = Tr.T("Штраф за просрочку долга — печатается в чеке продажи в долг (например: «50 сом за каждый день»). Пусто — не печатать.",
                "Карызды кечиктиргени үчүн айып — карызга сатуунун чегинде басылат (мисалы: «ар бир күн үчүн 50 сом»). Бош — басылбайт.",
                "Late debt penalty — printed on credit-sale receipts (e.g. \"50 som per day\"). Empty — not printed.",
                "Borç gecikme cezası — veresiye satış fişine yazılır (örn.: \"günlük 50 som\"). Boş — yazılmaz.",
                "Qarzni kechiktirish jarimasi — qarzga sotuv chekida chiqadi (masalan: «har kun uchun 50 so'm»). Bo'sh — chiqmaydi.");
            _printView.RentalPenaltyLabel.Text = Tr.T("Штраф за сутки просрочки проката, сом — подставляется в «Новый прокат» и печатается в чеке",
                "Прокатты кечиктирген ар бир сутка үчүн айып, сом — «Жаңы прокатка» коюлат жана чекте басылат",
                "Rental late penalty per day, som — filled into \"New rental\" and printed on the receipt",
                "Kiralama gecikme cezası (günlük, som) — \"Yeni kiralama\"ya girilir ve fişe yazılır",
                "Prokatni kechiktirgan har sutka uchun jarima, so'm — «Yangi prokat»ga qo'yiladi va chekda chiqadi");
            // 2026-11-20: поле штрафа за прокат — только там, где прокат включён (строймаркет, модуль из Маркетплейса, уже есть данные).
            _printView.RentalPenaltyLabel.IsVisible = _printView.RentalPenaltyBox.IsVisible = MarketSpheres.HasRentals;
            // 2026-10-29: «Макс. долг без связи» — предел долга на клиента, сом. 0 — по лимиту клиента с сервера; лимита нет нигде — касса просит подтверждение кассира.
            _operationsView.OfflineDebtMaxLabel.Text = Tr.T("Макс. долг без связи на клиента, сом — до этой суммы касса без интернета оформляет «в долг». 0 — по лимиту клиента; лимита нет — касса спросит подтверждение кассира.",
                "Байланышсыз кардарга макс. карыз, сом — ушул сумманын чегинде касса интернетсиз «карызга» жазат. 0 — кардардын лимити боюнча; лимит жок болсо — касса кассирден ырастоо сурайт.",
                "Max debt without a connection per client, som — up to this amount the till makes credit sales without the internet. 0 — by the client's limit; no limit anywhere — the till asks the cashier to confirm.",
                "Bağlantısız müşteri başına maks. borç, som — kasa internetsiz bu tutara kadar veresiye satış yapar. 0 — müşterinin limitine göre; hiçbir yerde limit yoksa kasa kasiyerden onay ister.",
                "Aloqasiz mijoz uchun maks. qarz, so'm — kassa internetsiz shu summagacha «qarzga» rasmiylashtiradi. 0 — mijoz limiti bo'yicha; limit hech qayerda yo'q bo'lsa — kassa kassirdan tasdiq so'raydi.");
            var penaltySave = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            EventHandler penaltyFlush = (_, _) =>
            {
                penaltySave.Stop();
                var prefsNow = UserPreferences.Instance;
                prefsNow.DebtLatePenaltyText = (DebtPenaltyBox.Text ?? "").Trim();
                prefsNow.RentalLatePenaltyPerDay = double.TryParse((RentalPenaltyBox.Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite,
                    System.Globalization.CultureInfo.InvariantCulture, out var perDay) && perDay > 0 ? perDay : 0;
                prefsNow.OfflineDebtMaxPerClient = double.TryParse((OfflineDebtMaxBox.Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite,
                    System.Globalization.CultureInfo.InvariantCulture, out var offlineMax) && offlineMax > 0 ? offlineMax : 0;
                prefsNow.SaveToDisk();
            };
            penaltySave.Tick += penaltyFlush;
            OfflineDebtMaxBox.TextChanged += (_, _) => { penaltySave.Stop(); penaltySave.Start(); };
            DebtPenaltyBox.TextChanged += (_, _) => { penaltySave.Stop(); penaltySave.Start(); };
            RentalPenaltyBox.TextChanged += (_, _) => { penaltySave.Stop(); penaltySave.Start(); };
            // 2026-11-07 (память, Б-J1): закрыли окно, пока таймер отложенного сохранения ещё ждёт, — сохраняем сразу и таймер останавливаем (запущенный DispatcherTimer лежит в списке диспетчера и держал закрытые «Настройки»).
            Closed += (_, _) => { if (penaltySave.IsEnabled) penaltyFlush(penaltySave, EventArgs.Empty); };
            _screenView.SaveRequested += ScreenSaveRequested;
            _screenView.UiScaleChanged += (_, _) => RefreshUiScale();

            _updatesView.CheckUpdateButton.Click += CheckUpdate_Click;
            _updatesView.UpdateNowButton.Click += UpdateNow_Click;
            _updatesView.ManualDownloadButton.Click += ManualDownload_Click;
            _updatesView.ManualHowButton.Click += ManualHow_Click;
            _updatesView.ShowVersionsButton.Click += ShowVersions_Click;
        }

        private void SidebarNav_Click(object? sender, RoutedEventArgs e)
        {
            if (sender is not Button btn)
                return;

            int index = btn.Tag switch
            {
                int i => i,
                string s when int.TryParse(s, out var n) => n,
                _ => -1
            };

            if (index >= 0)
                NavigateTo(index);
        }

        private void SidebarClose_Click(object? sender, RoutedEventArgs e) => Close(false);

        private void OnNavLanguageChanged()
        {
            ApplyOwnerModeTexts();
            RetranslateCodeTexts();
            Dispatcher.UIThread.Post(UpdateNavColumns, DispatcherPriority.Loaded);
        }

        /// <summary>2026-11-01 (Р-6, живая регрессия 1.17.71): подписи, заданные кодом через Tr.T один раз (вкладки Печать, Экран, Операции,
        /// Весы, принтеры и LAN), после смены языка внутри открытого окна оставались прежними. Все страницы окна обходятся, а текст, который
        /// раньше выдал Tr.T (Tr.Retranslate), заменяется на текущий язык. Поля ввода, списки и подписи из ресурсов (DynamicResource) не трогаются.</summary>
        private void RetranslateCodeTexts()
        {
            try
            {
                var roots = new Control?[] { this, _scaleView, _printView, _screenView, _monitorView, _updatesView, _operationsView, _customizationView,
                    _accountView, _employeesView, _keysView, _aiView };
                var done = new HashSet<Control>();
                foreach (var root in roots)
                {
                    if (root is null)
                        continue;
                    Fix(root, done);
                    foreach (var c in root.GetLogicalDescendants().OfType<Control>())
                        Fix(c, done);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Настройки: подписи не переведены после смены языка ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }

            static void Fix(Control c, HashSet<Control> done)
            {
                if (!done.Add(c))
                    return;
                if (c is TextBlock tb && (tb.Inlines is null || tb.Inlines.Count == 0) && Tr.Retranslate(tb.Text) is { } t)
                    tb.Text = t;
                if (c is ContentControl cc && cc.Content is string s && Tr.Retranslate(s) is { } cs)
                    cc.Content = cs;
                if (c is Avalonia.Controls.Primitives.HeaderedContentControl hc && hc.Header is string h && Tr.Retranslate(h) is { } hs)
                    hc.Header = hs;
                if (c is TextBox box && box.Watermark is string w && Tr.Retranslate(w) is { } ws)
                    box.Watermark = ws;
                if (ToolTip.GetTip(c) is string tip && Tr.Retranslate(tip) is { } tipText)
                    ToolTip.SetTip(c, tipText);
                if (Avalonia.Automation.AutomationProperties.GetName(c) is { Length: > 0 } an && Tr.Retranslate(an) is { } ans)
                    Avalonia.Automation.AutomationProperties.SetName(c, ans);
            }
        }

        /// <summary>2026-10-20, аудит программы владельца (п. 11): название окна и подпись про железо кассы — только у владельца.</summary>
        private void ApplyOwnerModeTexts()
        {
            if (!NurMarketKassa.Services.AppMode.IsOwner)
                return;
            Title = Tr.T("Настройки", "Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar");
            // 2026-11-11: «Печать» теперь и здесь. 2026-11-20: и «Весы» (этикеточные весы и штрих-код) — вкладка Настроек, пунктов «Печать» и «Весы» в меню ☰ нет. Принтер чеков кассы и COM-весы — на ПК кассы.
            OwnerHardwareHint.Text = Tr.T(
                "Вкладки «Печать» и «Весы» меняют настройки этой программы (этикетки, ценники, накладные; отправка товаров на весы с этикетками). Принтер чеков кассы, весы по COM и экран покупателя задаются на ПК кассы.",
                "«Басып чыгаруу» жана «Тараза» өтмөктөрү ушул программанын жөндөөлөрүн өзгөртөт (этикеткалар, баа жазгычтар, накладныйлар; этикеткалуу таразага товар жөнөтүү). Кассанын чек принтери, COM тараза жана сатып алуучунун экраны кассанын компьютеринде коюлат.",
                "The “Print” and “Scales” tabs change this program's settings (labels, price tags, invoices; sending goods to label scales). The till's receipt printer, COM scales and customer display are set on the till PC.",
                "«Yazdır» ve «Tartılar» sekmeleri bu programın ayarlarını değiştirir (etiket, fiyat etiketi, fatura; ürünleri etiketli tartıya gönderme). Kasanın fiş yazıcısı, COM tartı ve müşteri ekranı kasa bilgisayarında ayarlanır.",
                "«Chop etish» va «Tarozilar» varaqlari ushbu dasturning sozlamalarini o'zgartiradi (yorliq, narx teglari, nakladnoylar; mahsulotlarni yorliqli tarozilarga yuborish). Kassaning chek printeri, COM tarozi va xaridor ekrani kassa kompyuterida sozlanadi.");
        }

        /// <summary>2026-11-01 («дизайн верхних кнопок»): вкладки настроек — ВСЕГДА один ровный ряд (раньше при нехватке ширины — два неровных
        /// ряда вроде 5 + 4). Помещаются — растягиваются на всю ширину; нет (кыргызский «Ыңгайлаштыруу», узбекский «Yangilanishlar», окно
        /// 800×600, масштаб 125 %) — каждой вкладке остаётся ширина самой длинной подписи, ряд прокручивается, по краям стрелки ‹ ›.
        /// Скрытые вкладки («Клавиши» у владельца) не считаются. Ширина «внутри карточки» берётся от самой карточки, а не от прокрутки, —
        /// иначе показ стрелок менял бы ширину прокрутки и расчёт «мигал».</summary>
        private void UpdateNavColumns()
        {
            var visible = _navButtons.Where(b => b.IsVisible).ToList();
            double full = (NavScroll.Parent as Grid)?.Bounds.Width ?? 0;
            if (visible.Count == 0 || full <= 0)
                return;

            double widest = 0;
            foreach (var button in visible)
            {
                button.Measure(Size.Infinity);
                widest = Math.Max(widest, button.DesiredSize.Width);
            }

            // Запас на полужирную подпись выбранной вкладки — она чуть шире обычной.
            widest += 4;
            // 2026-11-12 (оценка UX/UI, Д-6): на 1024 девять вкладок уходили под стрелки ‹ › — часть разделов не видна. Не помещаются в один ряд —
            // два ровных ряда (половина и половина, у нечётного числа последняя ячейка пуста); стрелки остаются запасом только для очень узкого окна.
            double need = widest * visible.Count;
            bool twoRows = visible.Count > 3 && need > full + 0.5;
            int columns = twoRows ? (visible.Count + 1) / 2 : visible.Count;
            need = widest * columns;
            bool scroll = need > full + 0.5;
            const double arrowsWidth = 64; // две стрелки по 32
            double viewport = scroll ? full - arrowsWidth : full;
            int rows = twoRows ? 2 : 1;
            if (NavTabsGrid.Rows != rows || NavTabsGrid.Columns != columns)
            {
                NavTabsGrid.Rows = rows;
                NavTabsGrid.Columns = columns;
            }
            if (Classes.Contains("nav2") != twoRows)
                Classes.Set("nav2", twoRows); // низкое окно: в два ряда подписи без значков (см. стиль Window.short.nav2)
            NavTabsGrid.MinWidth = Math.Max(viewport, need);
            NavScrollLeft.IsVisible = scroll;
            NavScrollRight.IsVisible = scroll;
        }

        private void NavScrollLeft_Click(object? sender, RoutedEventArgs e) =>
            NavScroll.Offset = new Vector(Math.Max(0, NavScroll.Offset.X - NavScroll.Viewport.Width * 0.6), 0);

        private void NavScrollRight_Click(object? sender, RoutedEventArgs e) =>
            NavScroll.Offset = new Vector(Math.Min(Math.Max(0, NavScroll.Extent.Width - NavScroll.Viewport.Width), NavScroll.Offset.X + NavScroll.Viewport.Width * 0.6), 0);

        /// <summary>2026-11-01: ←/→ на вкладке переключают вкладки (фокус и страница), как у сегментов; крайняя вкладка — остаётся на месте.</summary>
        private void NavTabsGrid_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key != Avalonia.Input.Key.Left && e.Key != Avalonia.Input.Key.Right)
                return;
            var visible = _navButtons.Where(b => b.IsVisible).ToList();
            var index = visible.FindIndex(b => b.IsFocused);
            if (index < 0)
                index = visible.FindIndex(b => b.Classes.Contains("nav-active"));
            if (index < 0)
                return;
            e.Handled = true;
            var next = Math.Clamp(index + (e.Key == Avalonia.Input.Key.Right ? 1 : -1), 0, visible.Count - 1);
            if (next == index)
                return;
            visible[next].Focus();
            SidebarNav_Click(visible[next], new RoutedEventArgs());
        }
    }
}
