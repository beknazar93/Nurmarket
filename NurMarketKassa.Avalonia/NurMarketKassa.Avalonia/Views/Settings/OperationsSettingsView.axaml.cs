using System.Collections.ObjectModel;
using Avalonia.Controls;
using NurMarketKassa.Services;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

public partial class OperationsSettingsView : UserControl
{
    private ObservableCollection<BankQrSetting> _bankSettings = new();

    // Ни у одного банка нет логотипа-по-умолчанию (2026-09-05: раньше "Элкарт" был
    // единственным исключением со своей встроенной картинкой Assets/Elkart-logo.png, но
    // пользователь попросил убрать все "мини-логотипы" из системы) — показывается общая
    // векторная иконка (см. XAML, Border/TextBlock с IsVisible="{Binding HasNoLogo}",
    // Segoe MDL2 Assets glyph), пока кассир сам не загрузит свой логотип через
    // ChangeLogo_Click — тогда путь сохраняется в UserPreferences.BankLogoPaths и переживает
    // перезапуск кассы.
    // Показываем только три основных банка. Полный список из двадцати шести — в диалоге
    // «Добавить банк»: владелец выбирает оттуда свои, и они появляются в этом списке.
    // Вываливать все 26 сразу нельзя — владелец жаловался, что список слишком длинный,
    // а магазин работает с одним-двумя банками.
    private string[] _banks => KyrgyzBanks.DefaultVisible;

    private readonly AdvisorSettingsCard _advisorCard;

    /// <summary>2026-11-19 (п. 1 владельца): карточки ИИ (ключи Gemini/Groq/OpenRouter и тумблеры Нур Советника) — отдельная вкладка «ИИ» окна настроек.
    /// Карточки снимаются отсюда и показываются на вкладке; поля и обработчики остаются в этом классе, логика не менялась.</summary>
    public System.Collections.Generic.IReadOnlyList<Control> DetachAiCards()
    {
        var cards = new Control[] { AiKeysCard, _advisorCard };
        foreach (var c in cards)
            OpsCardList.Children.Remove(c);
        return cards;
    }

    /// <summary>2026-11-20: переход на вкладку «ИИ» окна настроек (ставит PosSettingsWindow); пусто — кнопка скрыта.</summary>
    public Action? OpenAiTab { get; set; }

    /// <summary>2026-11-20: подсказка «Настройки ИИ — на вкладке «ИИ»» вместо снятых карточек ИИ.</summary>
    internal Border BuildAiHintCard()
    {
        var text = new TextBlock
        {
            Text = Tr.T("Настройки ИИ — на вкладке «ИИ»", "ИИ жөндөөлөрү — «ИИ» өтмөгүндө", "AI settings are on the “AI” tab",
                "Yapay zeka ayarları «Yapay zeka» sekmesinde", "SI sozlamalari — «SI» yorlig'ida"),
            FontSize = 13, TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("BrushText"));
        var button = new Button
        {
            Content = Tr.T("Открыть вкладку «ИИ»", "«ИИ» өтмөгүн ачуу", "Open the “AI” tab", "Yapay zeka sekmesini aç", "«SI» yorlig'ini ochish"),
            MinHeight = 40, Margin = new Avalonia.Thickness(12, 0, 0, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        button.Classes.Add("btn-secondary");
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, "OpenAiTabButton");
        button.Click += (_, _) => OpenAiTab?.Invoke();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        row.Children.Add(text);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        var card = new Border { Padding = new Avalonia.Thickness(16), Child = row, Name = "AiMovedHintCard" };
        card.Classes.Add("SettingsCard");
        return card;
    }

    private void OnOperationsModulesChanged() => Dispatcher.UIThread.Post(ApplyOperationsLock);

    private void ApplyOperationsLock()
    {
        var open = PaidTools.IsOpen(PaidTool.Operations);
        // 2026-12-12 (решение владельца, аудит 12.12): уже включённые слепой пересчёт, ревизия вслепую и контроль удалений продолжают работать без покупки — их карточки остаются, чтобы можно было выключить;
        // включить заново или впервые без покупки нельзя (RefuseNewEnable). Автозакрытие 23:59 и автоотметка в табеле — только после покупки.
        var prefs = UserPreferences.Instance;
        ShiftCloseCard.IsVisible = open || prefs.BlindCashCount;
        ShiftAutoCloseBox.IsVisible = open && MarketSpheres.IsGroceryShop;
        RevisionBlindCard.IsVisible = open || prefs.RevisionBlind;
        AutoMarkCard.IsVisible = open;
        CartRemovalCard.IsVisible = open || prefs.AskCartRemovalReason || prefs.RemovalBadgeApproval;
        // «Перенос данных» и «Экспорт в 1С» — тоже платные (свои модули); карточки строятся ниже и сами проверяют доступ.
    }

    /// <summary>2026-11-20 (владелец: «где импорт из других программ?»): заметная карточка «Перенос данных из другой программы» — открывает тот же мастер,
    /// что «Склад → Массовая загрузка». Видна только тем, у кого есть право на загрузку (владелец/администратор); обновляется при показе вкладки.</summary>
    internal Border BuildTransferCard()
    {
        var title = new TextBlock
        {
            Text = Tr.T("Перенос данных из другой программы", "Башка программадан маалыматты которуу", "Move data from another program",
                "Başka bir programdan veri aktarımı", "Boshqa dasturdan ma'lumot ko'chirish"),
        };
        title.Classes.Add("SettingsCardTitle");
        title.FontSize = 14;
        title.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var hint = new TextBlock
        {
            Text = Tr.T("Товары и клиентов можно перенести из 1С, МойСклад, Poster, Loyverse, Paloma365, Umag и других программ — из файла Excel или CSV. Мастер сам определит программу по столбцам и покажет, что будет загружено, прежде чем что-то записать.",
                "Товарларды жана кардарларды 1С, МойСклад, Poster, Loyverse, Paloma365, Umag жана башка программалардан Excel же CSV файлы аркылуу которууга болот. Мастер программаны мамычалар боюнча өзү аныктайт жана жазуудан мурун эмне жүктөлөрүн көрсөтөт.",
                "Products and customers can be moved from 1C, MoySklad, Poster, Loyverse, Paloma365, Umag and other programs — from an Excel or CSV file. The wizard recognises the program by its columns and shows what will be loaded before anything is saved.",
                "Ürünler ve müşteriler 1C, MoySklad, Poster, Loyverse, Paloma365, Umag ve diğer programlardan Excel veya CSV dosyasıyla aktarılabilir. Sihirbaz programı sütunlardan tanır ve bir şey kaydetmeden önce nelerin yükleneceğini gösterir.",
                "Mahsulot va mijozlarni 1C, MoySklad, Poster, Loyverse, Paloma365, Umag va boshqa dasturlardan Excel yoki CSV fayli orqali ko'chirish mumkin. Master dasturni ustunlar bo'yicha o'zi aniqlaydi va yozishdan oldin nima yuklanishini ko'rsatadi."),
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        var button = new Button
        {
            Content = Tr.T("Загрузить товары и клиентов из файла", "Товарларды жана кардарларды файлдан жүктөө", "Load products and customers from a file",
                "Ürünleri ve müşterileri dosyadan yükle", "Mahsulot va mijozlarni fayldan yuklash"),
            MinHeight = 40, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        };
        button.Classes.Add("btn-primary");
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, "TransferDataButton");
        button.Click += (_, _) => BulkImportWizardWindow.OpenTransfer(TopLevel.GetTopLevel(this) as Window);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(title);
        panel.Children.Add(hint);
        // 2026-11-26 («Заполним вашу базу»): рядом с загрузкой из файла — услуга «под ключ»: поддержка переносит базу сама (форма и готовое сообщение в WhatsApp).
        var turnkey = new Button
        {
            Content = Tr.T("Загрузим вашу базу под ключ", "Базаңызды ачкычка даяр жүктөйбүз", "We will load your database for you", "Veritabanınızı sizin için yükleyelim", "Bazangizni kalitga tayyor yuklaymiz"),
            MinHeight = 40, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        };
        turnkey.Classes.Add("btn-secondary");
        Avalonia.Automation.AutomationProperties.SetAutomationId(turnkey, "FillBaseServiceButton");
        turnkey.Click += (_, _) => FillBaseRequestWindow.Open(TopLevel.GetTopLevel(this) as Window);
        var buttons = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        button.Margin = new Avalonia.Thickness(0, 0, 8, 8);
        turnkey.Margin = new Avalonia.Thickness(0, 0, 8, 8);
        buttons.Children.Add(button);
        buttons.Children.Add(turnkey);
        panel.Children.Add(buttons);
        var card = new Border { Padding = new Avalonia.Thickness(16), Child = panel, Name = "TransferDataCard" };
        card.Classes.Add("SettingsCard");
        // 2026-12-11: «Перенос данных» на «Старте», «Мини», «Своё» — платно (PaidTool.DataTransfer); резервная копия и восстановление базы не закрываются.
        card.IsVisible = BulkImportWizardWindow.CanOpenTransfer() && PaidTools.IsOpen(PaidTool.DataTransfer);
        AttachedToVisualTree += (_, _) => card.IsVisible = BulkImportWizardWindow.CanOpenTransfer() && PaidTools.IsOpen(PaidTool.DataTransfer);
        return card;
    }

    /// <summary>2026-11-26 («создай то, чего у нас нет»): карточка «Экспорт в 1С» — открывает окно выгрузки номенклатуры, остатков, продаж, возвратов, приходов и контрагентов
    /// (Excel / CSV / CommerceML). Видна в программе владельца и в кассе тем, у кого есть право «Аналитика» (выгрузка отчётов); тариф проверяет само окно.</summary>
    internal Border BuildOneCExportCard()
    {
        var title = new TextBlock { Text = Tr.T("Экспорт в 1С", "1С'ке экспорт", "Export to 1C", "1C'ye aktarım", "1C ga eksport") };
        title.Classes.Add("SettingsCardTitle");
        title.FontSize = 14;
        var hint = new TextBlock
        {
            Text = Tr.T("Номенклатура, остатки, продажи, возвраты, приходы и контрагенты за период — в Excel, CSV или CommerceML для 1С:Розница и 1С:Бухгалтерии. Суммы совпадают с отчётами до копейки.",
                "Номенклатура, калдыктар, сатуулар, кайтаруулар, кирешелер жана контрагенттер мезгил боюнча — 1С:Розница жана 1С:Бухгалтерия үчүн Excel, CSV же CommerceML форматында. Суммалар отчёттор менен тыйынына чейин дал келет.",
                "Nomenclature, stock, sales, returns, receipts and counterparties for a period — to Excel, CSV or CommerceML for 1C:Retail and 1C:Accounting. Amounts match the reports to the last tyiyn.",
                "Bir döneme ait ürün listesi, stok, satış, iade, giriş ve cariler — 1C:Perakende ve 1C:Muhasebe için Excel, CSV veya CommerceML olarak. Tutarlar raporlarla kuruşu kuruşuna eşleşir.",
                "Davr uchun nomenklatura, qoldiqlar, sotuvlar, qaytarishlar, kirimlar va kontragentlar — 1C:Roznitsa va 1C:Buxgalteriya uchun Excel, CSV yoki CommerceML da. Summalar hisobotlar bilan tiyinigacha mos keladi."),
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        var button = new Button
        {
            Content = Tr.T("Выгрузить для 1С…", "1С үчүн чыгаруу…", "Export for 1C…", "1C için aktar…", "1C uchun chiqarish…"),
            MinHeight = 40, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
        };
        button.Classes.Add("btn-primary");
        Avalonia.Automation.AutomationProperties.SetAutomationId(button, "OneCExportOpenButton");
        button.Click += (_, _) => OneCExportWindow.Open(TopLevel.GetTopLevel(this) as Window);
        var panel = new StackPanel { Spacing = 8, Children = { title, hint, button } };
        var card = new Border { Padding = new Avalonia.Thickness(16), Child = panel, Name = "OneCExportCard" };
        card.Classes.Add("SettingsCard");
        card.IsVisible = CanOneCExport();
        AttachedToVisualTree += (_, _) => card.IsVisible = CanOneCExport();
        return card;
    }

    /// <summary>Программа владельца — всегда; касса — только при явном праве «Аналитика» (нет сервиса прав — карточки нет).</summary>
    internal static bool CanOneCExport()
    {
        if (!PaidTools.IsOpen(PaidTool.Export1C)) // 2026-12-11: «Выгрузить в 1С» на «Старте», «Мини», «Своё» — платно; тот же вход у карточки Маркетплейса
            return false;
        if (NurMarketKassa.Services.AppMode.IsOwner)
            return true;
        var permissions = App.AppHost?.Services is { } sp
            ? Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<NurMarketKassa.Core.Contracts.IPermissionService>(sp)
            : null;
        return permissions is not null && permissions.HasPermission(NurMarketKassa.Core.Contracts.PosPermissions.ViewAnalytics);
    }

    public OperationsSettingsView()
    {
        InitializeComponent();
        // 2026-12-11 (решение владельца): слепой пересчёт, автозакрытие 23:59, ревизия вслепую, автотабель и контроль удалений на «Старте», «Мини» и «Своё» — платный раздел «Операции»
        // (PaidTool.Operations). Без покупки карточек нет (кроме уже включённых слепого пересчёта, ревизии вслепую и контроля удалений — они работают, 2026-12-12); сохранённые значения не трогаются.
        ApplyOperationsLock();
        AttachedToVisualTree += (_, _) => { FuncModules.Changed += OnOperationsModulesChanged; ApplyOperationsLock(); };
        DetachedFromVisualTree += (_, _) => FuncModules.Changed -= OnOperationsModulesChanged;
        // 2026-10-22 (аудит 1.17.59, П-Г): всё про долги — рядом в «Операциях»: «Предоплата при продаже в долг» (DebtSaleCard)
        // и общая настройка компании «Оплата долга» следом за ней (раньше она была на вкладке «Экран»).
        DebtSaleTitle.Text = Tr.T("Продажа в долг", "Карызга сатуу", "Sale on credit", "Veresiye satış", "Qarzga sotuv");
        OpsCardList.Children.Insert(OpsCardList.Children.IndexOf(DebtSaleCard) + 1, new DebtPaymentSettingsCard());
        // 2026-10-30: нумерация документов закупок (ПР/ВП/ЗП) и показ наценки в накладной — в «Операциях» следом за долгами.
        OpsCardList.Children.Add(new PurchaseNumberingSettingsCard());
        // 2026-10-30: окно правки проведённых накладных закупок (24 ч / 48 ч / всегда) — меняет только владелец.
        OpsCardList.Children.Add(new PurchaseEditSettingsCard());
        // 2026-11-09: «Спрашивать количество при повторном скане» (Склад → Приёмка и Закупки → Приём товара) — один тумблер, по умолчанию ВКЛ.
        OpsCardList.Children.Add(new ReceivingRepeatScanSettingsCard());
        // 2026-12-03 (отзыв клиента): «Отложенный чек остаётся отложенным, пока не откроют сами» — только в кассе, по умолчанию ВЫКЛ.
        if (!NurMarketKassa.Services.AppMode.IsOwner)
            OpsCardList.Children.Add(new HeldReceiptSettingsCard());
        // 2026-12-03 (просьба владельца): «Запомнить последний поиск» — только в кассе, по умолчанию ВЫКЛ.
        if (!NurMarketKassa.Services.AppMode.IsOwner)
            OpsCardList.Children.Add(new RememberSearchSettingsCard());
        // 2026-11-14 (П0-1): «Налоги и ККМ» — режим фискализации, ставки НДС и НсП; только владелец и администратор, только когда сервер знает fiscal_kassa (FiscalSettingsCard).
        OpsCardList.Children.Add(new FiscalSettingsCard());
        // 2026-12-25 (модуль «Касса Плюс»): «Запреты продажи» (18+ и по часам) — правит владелец, только в программе владельца; без модуля карточка скрыта.
        if (NurMarketKassa.Services.AppMode.IsOwner)
            OpsCardList.Children.Add(new SaleRestrictionsSettingsCard());
        // 2026-10-30: тумблеры возможностей Нур Советника — карточка из кода сразу за карточкой Telegram-бота и ключей ИИ.
        _advisorCard = new AdvisorSettingsCard();
        OpsCardList.Children.Insert(OpsCardList.Children.IndexOf(AiKeysCard) + 1, _advisorCard);
        // 2026-11-20 (владелец: «убери настройки ИИ из Операции, у него своя вкладка»): окно настроек сразу снимает обе карточки на вкладку «ИИ»,
        // а здесь остаётся только подсказка с кнопкой-переходом (OpenAiTab ставит окно настроек).
        // 2026-11-21 (владелец: «Убрать ИИ и Сотрудники из настроек КАССЫ! Телеграм-бот тоже…»): в кассе подсказки «Открыть вкладку ИИ» нет и карточки Телеграм-бота владельца нет —
        // «Операции» остаются (QR-оплата, смена, удаления из чека, вид магазина). Поля карточки живут в коде (обработчики прежние), но в дерево кассы она не попадает.
        if (NurMarketKassa.Services.OwnerOnlySettings.Allowed)
            OpsCardList.Children.Insert(OpsCardList.Children.IndexOf(AiKeysCard), BuildAiHintCard());
        else
        {
            (TelegramCard.Parent as Panel)?.Children.Remove(TelegramCard);
            DetachAiCards(); // ключи ИИ и тумблеры Нур Советника — тоже только у владельца
            // 2026-11-21: подзаголовок страницы без слова «Telegram» (Resources: operations.pageSubtitle остаётся для программы владельца).
            // Bind (а не Text =): прежняя привязка DynamicResource иначе возвращала текст со словом «Telegram» при обновлении ресурсов.
            PageSubtitleText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(".") { Source = Tr.T("Вид магазина, закрытие смены, удаления из чека и оплата по QR", "Дүкөндүн түрү, сменаны жабуу, чектен өчүрүү жана QR менен төлөм",
                "Store type, shift closing, receipt removals and QR payment", "Mağaza türü, vardiya kapanışı, fişten silme ve QR ile ödeme", "Do'kon turi, smenani yopish, chekdan o'chirish va QR orqali to'lov"), Mode = Avalonia.Data.BindingMode.OneTime });
        }
        // 2026-11-20 (владелец: «где импорт из других программ?»): карточка «Перенос данных из другой программы» сразу под видом магазина.
        // 2026-11-21 (владелец: «перенос данных убери у программы кассы, он только у владельца»): в кассе карточки нет совсем, только в программе владельца.
        if (NurMarketKassa.Services.ImportAccess.Allowed)
            OpsCardList.Children.Insert(System.Math.Min(2, OpsCardList.Children.Count), BuildTransferCard());
        // 2026-11-26: «Экспорт в 1С» — следом за переносом данных (в кассе — для тех, у кого есть право «Аналитика»).
        OpsCardList.Children.Insert(System.Math.Min(NurMarketKassa.Services.ImportAccess.Allowed ? 3 : 2, OpsCardList.Children.Count), BuildOneCExportCard());
        AiKeysCardTitle.Text = Tr.T("Ключи ИИ", "ИИ ачкычтары", "AI keys", "Yapay zeka anahtarları", "AI kalitlari");
        AttachedToVisualTree += Lan_Attached;
        DetachedFromVisualTree += Lan_Detached;
        AttachedToVisualTree += SphereLock_Attached; // 2026-11-08: замок вида магазина обновляется на лету (сеанс поддержки, назначение)
        DetachedFromVisualTree += SphereLock_Detached;
    }

    // ── Работа без интернета: обмен продажами по локальной сети ─────────────────────

    private DispatcherTimer? _lanStatusTimer;
    private bool _lanLoading;

    private void RefreshLanUi()
    {
        LanTitle.Text = Tr.T("Работа без интернета: обмен между кассами",
            "Интернетсиз иштөө: кассалар ортосунда алмашуу",
            "Working without internet: exchange between tills",
            "İnternetsiz çalışma: kasalar arası veri paylaşımı",
            "Internetsiz ishlash: kassalar o'rtasida almashuv");
        LanDesc.Text = Tr.T(
            "Если интернет пропал, кассы магазина и программа владельца передают друг другу продажи по локальной сети (Wi-Fi или кабель), а на одном компьютере — внутри него. Остаток уменьшается сразу на всех кассах, владелец видит выручку. На сервер каждый чек отправляет только та касса, где его пробили.",
            "Интернет жоголсо, дүкөндүн кассалары жана ээсинин программасы сатууларды бири-бирине жергиликтүү тармак (Wi-Fi же кабель) аркылуу, ал эми бир компьютерде — анын ичинде өткөрүп берет. Калдык бардык кассаларда дароо азаят, ээси түшкөн акчаны көрөт. Ар бир чекти серверге аны урган касса гана жөнөтөт.",
            "If the internet goes down, the store's tills and the owner program pass sales to each other over the local network (Wi-Fi or cable), and on a single computer — within it. Stock goes down on all tills at once and the owner sees the revenue. Each receipt is sent to the server only by the till that rang it up.",
            "İnternet kesilirse mağazanın kasaları ve sahip programı satışları yerel ağ (Wi-Fi veya kablo) üzerinden, tek bilgisayarda ise kendi içinde birbirine aktarır. Stok tüm kasalarda hemen düşer, mağaza sahibi ciroyu görür. Her fişi sunucuya yalnızca onu kesen kasa gönderir.",
            "Internet uzilib qolsa, do'kon kassalari va egasining dasturi sotuvlarni bir-biriga mahalliy tarmoq (Wi-Fi yoki kabel) orqali, bitta kompyuterda esa uning ichida uzatadi. Qoldiq barcha kassalarda darhol kamayadi, do'kon egasi tushumni ko'radi. Har bir chekni serverga faqat uni urgan kassa yuboradi.");
        LanEnabledCheck.Content = Tr.T("Обмен включён", "Алмашуу күйгүзүлгөн", "Exchange is on", "Veri paylaşımı açık", "Almashuv yoqilgan");
        LanCodeLabel.Text = Tr.T(
            "Код магазина — одинаковый на всех кассах и в программе владельца этой точки. Пустой — обмен только внутри этого компьютера.",
            "Дүкөндүн коду — ушул дүкөндүн бардык кассаларында жана ээсинин программасында бирдей. Бош болсо — алмашуу ушул компьютердин ичинде гана.",
            "Shop code — the same on every till and in the owner program of this store. Empty — exchange only within this computer.",
            "Mağaza kodu — bu mağazanın tüm kasalarında ve sahip programında aynı olmalı. Boş bırakılırsa paylaşım yalnızca bu bilgisayar içinde yapılır.",
            "Do'kon kodi — shu do'konning barcha kassalarida va egasining dasturida bir xil. Bo'sh bo'lsa — almashuv faqat shu kompyuter ichida.");
        LanCodeBox.Watermark = Tr.T("например, NUR-7KQ4MZ", "мисалы, NUR-7KQ4MZ", "e.g. NUR-7KQ4MZ", "örneğin NUR-7KQ4MZ", "masalan, NUR-7KQ4MZ");
        LanSaveCodeButton.Content = Tr.T("Сохранить код", "Кодду сактоо", "Save code", "Kodu kaydet", "Kodni saqlash");
        LanNewCodeButton.Content = Tr.T("Придумать код", "Код түзүү", "Generate code", "Kod oluştur", "Kod yaratish");
        LanFirewallHint.Text = Tr.T(
            "После сохранения кода Windows может спросить разрешение для сети — нажмите «Разрешить», иначе другие кассы эту не увидят.",
            "Кодду сактагандан кийин Windows тармакка уруксат сурашы мүмкүн — «Уруксат берүү» дегенди басыңыз, болбосо башка кассалар бул кассаны көрбөйт.",
            "After you save the code, Windows may ask for network permission — click “Allow”, otherwise other tills won't see this one.",
            "Kodu kaydettikten sonra Windows ağ izni isteyebilir — «İzin ver»e basın, aksi hâlde diğer kasalar bu kasayı göremez.",
            "Kodni saqlagandan keyin Windows tarmoq uchun ruxsat so'rashi mumkin — «Ruxsat berish»ni bosing, aks holda boshqa kassalar bu kassani ko'rmaydi.");

        var prefs = UserPreferences.Instance;
        _lanLoading = true;
        LanEnabledCheck.IsChecked = prefs.LanSyncEnabled;
        _lanLoading = false;
        LanCodeBox.Text = prefs.LanShopCode ?? "";
        UpdateLanStatus();
    }

    private void UpdateLanStatus() =>
        LanStatusText.Text = NurMarketKassa.Services.Lan.LanSyncService.Instance.StatusLine();

    private void OnLanStatusChanged() => Dispatcher.UIThread.Post(UpdateLanStatus);

    private void Lan_Attached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        NurMarketKassa.Services.Lan.LanSyncService.Instance.StatusChanged += OnLanStatusChanged;
        // Появление и пропажа соседей событием не сообщаются — строку состояния обновляем сами.
        _lanStatusTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => UpdateLanStatus());
        _lanStatusTimer.Start();
    }

    private void Lan_Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        NurMarketKassa.Services.Lan.LanSyncService.Instance.StatusChanged -= OnLanStatusChanged;
        _lanStatusTimer?.Stop();
    }

    private void LanEnabled_Changed(object? sender, RoutedEventArgs e)
    {
        if (_lanLoading)
            return;
        var prefs = UserPreferences.Instance;
        var enabled = LanEnabledCheck.IsChecked == true;
        if (prefs.LanSyncEnabled == enabled)
            return;
        prefs.LanSyncEnabled = enabled;
        prefs.SaveToDisk();
        if (enabled)
            NurMarketKassa.Services.Lan.LanSyncService.Instance.Start();
        else
            NurMarketKassa.Services.Lan.LanSyncService.Instance.Stop();
        UpdateLanStatus();
    }

    private void LanSaveCode_Click(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var code = (LanCodeBox.Text ?? "").Trim();
        LanCodeBox.Text = code;
        if (string.Equals(prefs.LanShopCode ?? "", code, StringComparison.Ordinal))
        {
            UpdateLanStatus();
            return;
        }

        prefs.LanShopCode = code;
        prefs.SaveToDisk();
        NurMarketKassa.Services.Lan.LanSyncService.Instance.Restart();
        UpdateLanStatus();
    }

    /// <summary>Код — общий секрет магазина: по нему кассы узнают своих. Случайный надёжнее
    /// придуманного вручную («1234» подберёт кто угодно в той же сети).</summary>
    private void LanNewCode_Click(object? sender, RoutedEventArgs e)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[6];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)];
        LanCodeBox.Text = "NUR-" + new string(chars);
    }

    // ── Сфера магазина ───────────────────────────────────────────────────────────────

    private void RefreshSphereUi()
    {
        SphereTitle.Text = Tr.T("Сфера магазина", "Дүкөндүн тармагы", "Store type", "Mağaza türü", "Do'kon turi");
        // 2026-11-08, владелец: вид магазина после первого выбора меняет только техподдержка (было «меняется в любой момент»).
        SphereHint.Text = Tr.T(
            "Под что настроена касса. На продажи и отчёты не влияет.",
            "Касса кайсы тармакка ыңгайлаштырылган. Сатууларга жана отчётторго таасир этпейт.",
            "What the till is set up for. Sales and reports aren't affected.",
            "Kasanın hangi işe göre ayarlandığı. Satışları ve raporları etkilemez.",
            "Kassa qaysi soha uchun sozlangan. Sotuv va hisobotlarga ta'sir qilmaydi.");
        // 2026-11-21 (отчёт «Проверка сфер», п. 6): названия — те же, что на плитках окна выбора сферы (SphereCatalog), «Магазин одежды» вместо «Одежда и похожие».
        SphereGroceryRadio.Content = SphereCatalog.Get(MarketSpheres.Grocery).Title.Get();
        SphereClothingRadio.Content = SphereCatalog.Get(MarketSpheres.Clothing).Title.Get();
        SphereServicesRadio.Content = SphereCatalog.Get(MarketSpheres.Services).Title.Get();

        var sphere = UserPreferences.Instance.MarketSphere;
        // 2026-11-12 (ХМ14): точная сфера (hardware…) — отдельная кнопка из каталога сфер; три базовые отмечаются только при совпадении профиля.
        var profile = MarketSpheres.Profile;
        SphereGroceryRadio.IsChecked = profile.Id == MarketSpheres.Grocery;
        SphereClothingRadio.IsChecked = profile.Id == MarketSpheres.Clothing;
        SphereServicesRadio.IsChecked = profile.Id == MarketSpheres.Services;
        RefreshExtraSphereRadios(profile.Id);
        SphereDescription.Text = profile.Id != sphere ? profile.Description.Get() : sphere switch
        {
            MarketSpheres.Clothing => Tr.T(
                "При оплате появляется блок «Консультант»: кто помог покупателю, и процент ему с этой продажи — как на сайте.",
                "Төлөө учурунда «Консультант» блогу чыгат: сатып алуучуга ким жардам бергени жана ага ушул сатуудан канча пайыз тиешелүү экени — сайттагыдай.",
                "The payment window shows a “Consultant” block: who helped the customer and their percentage of the sale, as on the website.",
                "Ödeme sırasında «Danışman» bölümü görünür: müşteriye kim yardım etti ve bu satıştan alacağı yüzde — sitedeki gibi.",
                "To'lov oynasida «Maslahatchi» bloki paydo bo'ladi: xaridorga kim yordam bergani va unga shu sotuvdan beriladigan foiz — saytdagidek."),
            MarketSpheres.Services => Tr.T(
                "Каталог открывается на вкладке «Услуги». Услуги продаются без остатка: касса не просит пополнить склад и не показывает у них количество.",
                "Каталог «Кызматтар» өтмөгүндө ачылат. Кызматтар калдыксыз сатылат: касса кампаны толуктоону сурабайт жана алардын санын көрсөтпөйт.",
                "The catalog opens on the “Services” tab. Services are sold without stock: the till doesn't ask to restock them or show their quantity.",
                "Katalog «Hizmetler» sekmesinde açılır. Hizmetler stoksuz satılır: kasa stok eklemenizi istemez ve miktarlarını göstermez.",
                "Katalog «Xizmatlar» bo'limida ochiladi. Xizmatlar qoldiqsiz sotiladi: kassa omborni to'ldirishni so'ramaydi va ularning sonini ko'rsatmaydi."),
            _ => Tr.T(
                "Обычная касса магазина, как было.",
                "Дүкөндүн кадимки кассасы, мурункудай.",
                "A regular store till, as before.",
                "Her zamanki mağaza kasası.",
                "Oddiy do'kon kassasi, avvalgidek."),
        };
        RefreshHardwareUi(); // 2026-11-12 (ХМ14): размер магазина «Хозтовары» (OperationsSettingsView.Sphere.cs)
        RefreshBazaarUi(); // 2026-11-20: режим «Базара» (розница / опт)
        // 2026-10-06 (О-31, О-32): правила обмена — только у одежды.
        RefreshExchangeRulesCard();
        RefreshSphereLockUi(); // 2026-11-08: замок «только через техподдержку» (OperationsSettingsView.Sphere.cs)
    }

    private void Sphere_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-11-08: под замком переключить нельзя (кнопки и так серые) — возвращаем текущий вид.
        if (!MarketSphereLock.CanChangeNow)
        {
            RefreshSphereUi();
            return;
        }
        var firstChoice = MarketSphereLock.IsFirstChoice;
        var sphere = SelectedExtraSphere() // 2026-11-12 (ХМ14): плитки сфер из каталога (Хозтовары…)
            ?? (SphereClothingRadio.IsChecked == true ? MarketSpheres.Clothing
            : SphereServicesRadio.IsChecked == true ? MarketSpheres.Services
            : MarketSpheres.Grocery);
        MarketSpheres.Set(sphere);
        OnSphereChosen(sphere, firstChoice);
        _ = CompanyModules.PushProfileAsync(); // 2026-11-21: профиль модулей на сервере = выбранная сфера (владелец; кассиру сервер откажет — останется в этой кассе)
        if (firstChoice)
            MarketSphereLock.NoteLocalChoice(); // первый выбор израсходован — дальше через техподдержку
        RefreshSphereUi();
        // 2026-09-28: вид магазина теперь хранится и у компании на сервере — все кассы
        // перестраиваются сами при входе (BE-18). См. OperationsSettingsView.Sphere.cs.
        _ = SaveSphereOnServerAsync(sphere);
    }

    // ── Закрытие смены: слепой пересчёт (2026-10-16, редизайн, этап 1) ────────────────

    private void RefreshShiftCloseUi()
    {
        ShiftCloseTitle.Text = Tr.T("Закрытие смены", "Сменаны жабуу", "Closing the shift", "Vardiya kapanışı", "Smenani yopish");
        BlindCashCountCheck.Content = Tr.T("Слепой пересчёт наличных", "Накталай акчаны сокур эсептөө", "Blind cash count",
            "Kör nakit sayımı", "Naqd pulni ko'r sanash");
        BlindCashCountDesc.Text = Tr.T(
            "При закрытии смены кассир сначала пересчитывает ящик и вводит сумму, и только после кнопки «Пересчитал» видит сумму по системе и расхождение. Так недостачу нельзя «подогнать» под подсказку.",
            "Сменаны жабууда кассир адегенде кутуну санап, сумманы киргизет, ал эми система боюнча сумманы жана айырманы «Санадым» баскычынан кийин гана көрөт. Ошентип, жетишпегенди көрсөтмөгө «ылайыктап» коюуга болбойт.",
            "When closing the shift, the cashier first counts the drawer and enters the amount, and sees the system amount and the difference only after pressing “Counted”. This way a shortage cannot be “adjusted” to the hint.",
            "Vardiya kapatılırken kasiyer önce çekmeceyi sayıp tutarı girer; sistem tutarını ve farkı ancak «Saydım» düğmesine bastıktan sonra görür. Böylece açık, ipucuna göre «ayarlanamaz».",
            "Smenani yopishda kassir avval tortmani sanab, summani kiritadi va tizim bo'yicha summa hamda farqni faqat «Sanadim» tugmasidan keyin ko'radi. Shunday qilib, kamomadni ko'rsatmaga «moslab» bo'lmaydi.");
        // Обработчик сравнивает значение перед записью — эта установка лишнего сохранения не делает.
        BlindCashCountCheck.IsChecked = UserPreferences.Instance.BlindCashCount;
        BlindCashCountDesc.Text += " " + SharedForAllTillsNote();

        // 2026-12-06 (ТЗ «Склад лучше UMAG», волна 1): «Ревизия вслепую».
        RevisionBlindTitle.Text = Tr.T("Ревизия склада", "Кампаны ревизиялоо", "Stocktake", "Stok sayımı", "Ombor inventarizatsiyasi");
        RevisionBlindCheck.Content = Tr.T("Ревизия вслепую", "Сокур ревизия", "Blind stocktake", "Kör sayım", "Ko'r inventarizatsiya");
        RevisionBlindDesc.Text = Tr.T(
            "Кассир при ревизии не видит учётный остаток, разницу и деньги по расхождению, а остатки на вкладке «Склад» скрыты, пока ревизия не закончена. Расхождения открываются только после PIN владельца или бейджа старшего; владелец и администратор видят всё сразу. Так посчитанное нельзя «подогнать» под учёт.",
            "Кассир ревизияда эсептик калдыкты, айырманы жана айырма боюнча акчаны көрбөйт, ал эми «Кампа» өтмөгүндөгү калдыктар ревизия бүтмөйүнчө жашырылган. Айырмалар ээсинин PIN коду же улуунун бейджинен кийин гана ачылат; ээси жана администратор баарын дароо көрөт. Ошентип, саналганды эсепке «ылайыктап» коюуга болбойт.",
            "During a stocktake the cashier does not see the book quantity, the difference or the money for the difference, and stock on the “Warehouse” tab is hidden until the stocktake is finished. Differences open only after the owner PIN or a senior's badge; the owner and administrators see everything at once. So the count cannot be “adjusted” to the books.",
            "Kasiyer sayım sırasında sistem miktarını, farkı ve fark tutarını görmez; «Depo» sekmesindeki stoklar da sayım bitene kadar gizlidir. Farklar yalnızca sahip PIN'inden veya yetkili rozetinden sonra açılır; sahip ve yöneticiler her şeyi hemen görür. Böylece sayılan, sisteme göre «ayarlanamaz».",
            "Kassir inventarizatsiyada hisob qoldig'ini, farqni va farq bo'yicha pulni ko'rmaydi, «Ombor» yorlig'idagi qoldiqlar esa inventarizatsiya tugaguncha yashirin. Farqlar faqat egasining PIN kodi yoki katta xodim beydjidan keyin ochiladi; egasi va administratorlar hammasini darhol ko'radi. Shunday qilib, sanalganni hisobga «moslab» bo'lmaydi.")
            + " " + SharedForAllTillsNote();
        RevisionBlindCheck.IsChecked = UserPreferences.Instance.RevisionBlind;

        // 2026-11-28: автозакрытие смены в 23:59 — переключатель виден только в сфере «Продуктовый» (в остальных правило не действует).
        ShiftAutoCloseBox.IsVisible = MarketSpheres.IsGroceryShop && PaidTools.IsOpen(PaidTool.Operations); // 2026-12-12: без покупки автозакрытие 23:59 не включается
        ShiftAutoCloseCheck.Content = MidnightShiftTexts.SettingToggle();
        ShiftAutoCloseDesc.Text = MidnightShiftTexts.SettingHint();
        Avalonia.Automation.AutomationProperties.SetName(ShiftAutoCloseCheck, MidnightShiftTexts.SettingTitle());
        ShiftAutoCloseCheck.IsChecked = MidnightShiftRule.IsEnabled(UserPreferences.Instance.ShiftAutoCloseMidnight, true);
    }

    /// <summary>2026-11-28: переключатель автозакрытия смены в 23:59. Пока не трогали — в файле настроек поля нет (по умолчанию включено); записываем только настоящее изменение.</summary>
    private void ShiftAutoClose_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = ShiftAutoCloseCheck.IsChecked == true;
        if (MidnightShiftRule.IsEnabled(prefs.ShiftAutoCloseMidnight, true) == enabled)
            return;
        prefs.ShiftAutoCloseMidnight = enabled;
        prefs.SaveToDisk();
        PosLogger.Log($"Настройки: автозакрытие смены в 23:59 — {(enabled ? "включено" : "выключено")}.", "SETTINGS");
    }

    /// <summary>2026-10-27, аудит владельца Б-1: правила закрытия смены и контроля удалений — общие настройки компании (SettingsCloudSync, CompanyKeys):
    /// меняет владелец или администратор, действуют на всех кассах; у кассира поле только для чтения (сервер не даст сохранить).</summary>
    private static string SharedForAllTillsNote() => Tr.T("Настройка общая для всех касс магазина: меняет владелец или администратор.",
        "Бул жөндөө дүкөндүн бардык кассалары үчүн жалпы: ээси же администратор өзгөртөт.",
        "This setting is shared by all tills of the shop: the owner or an administrator changes it.",
        "Bu ayar mağazanın tüm kasaları için ortaktır: sahibi veya yönetici değiştirir.",
        "Bu sozlama do'konning barcha kassalari uchun umumiy: egasi yoki administrator o'zgartiradi.");

    /// <summary>2026-12-12 (решение владельца, аудит 12.12): раздел «Операции» не куплен — включить слепой пересчёт, ревизию вслепую или контроль удалений нельзя (выключить можно): тумблер возвращается, открывается окно «подключите».</summary>
    private bool RefuseNewEnable(CheckBox check, bool enabled)
    {
        if (!enabled || PaidTools.IsOpen(PaidTool.Operations))
            return false;
        check.IsChecked = false;
        NurMarketKassa.AvaloniaHost.Services.PaidToolGate.Ensure(PaidTool.Operations, TopLevel.GetTopLevel(this) as Window);
        return true;
    }

    private void BlindCashCount_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = BlindCashCountCheck.IsChecked == true;
        if (prefs.BlindCashCount == enabled)
            return;
        if (RefuseNewEnable(BlindCashCountCheck, enabled))
            return;
        prefs.BlindCashCount = enabled;
        prefs.SaveToDisk();
        App.GetRequiredService<MainWindowHostBridge>().Window?.UpdateHeaderCash(); // 2026-12-07: сумма наверху прячется или возвращается сразу
    }

    /// <summary>2026-12-06: «Ревизия вслепую» — общая настройка магазина (как «Слепой пересчёт наличных»); обработчик сравнивает значение перед записью.</summary>
    private void RevisionBlind_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = RevisionBlindCheck.IsChecked == true;
        if (prefs.RevisionBlind == enabled)
            return;
        if (RefuseNewEnable(RevisionBlindCheck, enabled))
            return;
        prefs.RevisionBlind = enabled;
        prefs.SaveToDisk();
        PosLogger.Log($"Настройки: ревизия вслепую — {(enabled ? "включена" : "выключена")}.", "SETTINGS");
    }

    // ── Автоотметка сотрудников в табеле (2026-11-08) ────────────────────────────────

    private static readonly string[] AutoMarkModes = [StaffAutoMark.ModeOff, StaffAutoMark.ModeShift, StaffAutoMark.ModeLogin];
    private bool _autoMarkLoading;

    private void RefreshAutoMarkUi()
    {
        AutoMarkTitle.Text = Tr.T("Автоматически отмечать сотрудника в табеле", "Кызматкерди табелде автоматтык белгилөө", "Mark staff in the timesheet automatically",
            "Çalışanı çizelgede otomatik işaretle", "Xodimni tabelda avtomatik belgilash");
        _autoMarkLoading = true;
        try
        {
            AutoMarkCombo.ItemsSource = new[]
            {
                Tr.T("Выключено", "Өчүк", "Off", "Kapalı", "O'chiq"),
                Tr.T("При открытии смены кассиром", "Кассир сменаны ачканда", "When a cashier opens a shift", "Kasiyer vardiya açınca", "Kassir smenani ochganda"),
                Tr.T("При входе в кассу", "Кассага киргенде", "When signing in to the till", "Kasaya girişte", "Kassaga kirganda"),
            };
            AutoMarkCombo.SelectedIndex = Math.Max(0, Array.IndexOf(AutoMarkModes, StaffAutoMark.Mode));
        }
        finally { _autoMarkLoading = false; }
        AutoMarkDesc.Text = Tr.T(
            "Касса сама ставит отметку «Был» на сегодня с временем прихода, а при закрытии смены дописывает часы. Ручная отметка владельца всегда главнее и не перезаписывается. Отметки хранятся на этом компьютере (Табель → «Отметки»). На зарплату и деньги не влияет.",
            "Касса бүгүнкү күнгө келген убактысы менен «Келди» деп өзү белгилейт, ал эми сменаны жапканда сааттарды кошуп жазат. Ээсинин кол менен коюлган белгиси дайыма маанилүү жана кайра жазылбайт. Белгилер ушул компьютерде сакталат (Табель → «Белгилер»). Эмгек акыга жана акчага таасир этпейт.",
            "The till marks “Present” for today with the arrival time by itself and adds the hours when the shift closes. The owner’s manual mark always wins and is never overwritten. Marks are stored on this computer (Timesheet → “Marks”). It does not affect salary or money.",
            "Kasa bugün için geliş saatiyle «Geldi» işaretini kendisi koyar, vardiya kapanınca saatleri ekler. Sahibinin elle işareti her zaman önceliklidir ve üzerine yazılmaz. İşaretler bu bilgisayarda saklanır (Çizelge → «İşaretler»). Maaşı ve parayı etkilemez.",
            "Kassa bugun uchun kelgan vaqti bilan «Keldi» belgisini o'zi qo'yadi, smena yopilganda soatlarni qo'shadi. Egasining qo'lda qo'ygan belgisi doim ustun va ustidan yozilmaydi. Belgilar shu kompyuterda saqlanadi (Tabel → «Belgilar»). Maosh va pulga ta'sir qilmaydi.");
        AutoMarkDesc.Text += " " + SharedForAllTillsNote();
    }

    private void AutoMark_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_autoMarkLoading || AutoMarkCombo.SelectedIndex < 0 || AutoMarkCombo.SelectedIndex >= AutoMarkModes.Length)
            return;
        var mode = AutoMarkModes[AutoMarkCombo.SelectedIndex];
        var prefs = UserPreferences.Instance;
        if (StaffAutoMark.Mode == mode)
            return;
        prefs.StaffAutoMarkMode = mode;
        prefs.SaveToDisk();
        PosLogger.Log($"Табель: режим автоотметки — {mode}.", "STAFF");
    }

    // ── Контроль удалений из чека (2026-10-17, редизайн, этап 4) ────────────────────

    private void RefreshCartRemovalUi()
    {
        CartRemovalTitle.Text = Tr.T("Контроль удалений", "Өчүрүүлөрдү көзөмөлдөө", "Removal control", "Silme kontrolü", "O'chirishlar nazorati");
        AskRemovalReasonCheck.Content = Tr.T("Спрашивать причину удаления строки из чека", "Чектен сапты өчүргөндө себебин суроо",
            "Ask for a reason when a line is removed from the receipt", "Fişten satır çıkarılınca nedenini sor",
            "Chekdan qator olib tashlanganda sababini so'rash");
        RemovalThresholdLabel.Text = Tr.T("если сумма строки от", "эгер саптын суммасы", "if the line amount is at least",
            "satır tutarı en az", "agar qator summasi kamida");
        RemovalThresholdUnit.Text = Tr.T("сом", "сомдон ашса", "som", "som ise", "so'm bo'lsa");
        // 2026-12-05 (живая проверка): в новом виде меню «Удалено из чека» лежит в группе «Работа», в старом — в «Системе»; называем оба
        // (текст читают и в программе владельца, где вид меню кассы неизвестен).
        // 2026-12-04 (этап 1): на «Старте», «Мини» и «Своё» у владельца журнал открывается из «Доп. функций».
        var where = NurMarketKassa.Services.OwnerExtras.MenuAvailable
            ? "☰ → " + NurMarketKassa.AvaloniaHost.Views.Dialogs.ExtraFeaturesDialog.MenuText
            : Tr.T("☰ → Работа; в старом виде меню — ☰ → Система", "☰ → Иш; менюнун эски көрүнүшүндө — ☰ → Система", "☰ → Work; in the classic menu — ☰ → System",
                "☰ → İş; klasik menüde — ☰ → Sistem", "☰ → Ish; eski menyu ko'rinishida — ☰ → Tizim");
        CartRemovalDesc.Text = NurMarketKassa.Services.OwnerOnlySettings.EmployeesPath(Tr.T(
            $"Обычное удаление — сразу, без окна. Журнал «Удалено из чека» ({where}) пишется всегда на этой кассе (на все кассы — нужен сервер NurCRM). Код на удаление из корзины для кассиров — в Настройки → Сотрудники и на сайте.",
            $"Кадимки өчүрүү — дароо, терезесиз. «Чектен алынгандар» журналы ({where}) ушул кассада дайыма жазылат (бардык кассалар үчүн — NurCRM сервери керек). Кассирлер үчүн себеттен өчүрүү коду — Жөндөөлөр → Кызматкерлер бөлүмүндө жана сайтта.",
            $"A normal removal happens at once, without a window. The “Removed from receipt” log ({where}) is always kept on this till (for all tills — needs the NurCRM server). The cart-removal code for cashiers is in Settings → Staff and on the website.",
            $"Normal silme hemen, pencere olmadan yapılır. «Fişten çıkarılanlar» günlüğü ({where}) bu kasada her zaman tutulur (tüm kasalar için — NurCRM sunucusu gerekir). Kasiyerler için sepetten silme kodu Ayarlar → Çalışanlar bölümünde ve web sitesindedir.",
            $"Oddiy o'chirish darhol, oynasiz. «Chekdan olib tashlanganlar» jurnali ({where}) shu kassada doim yoziladi (barcha kassalar uchun — NurCRM serveri kerak). Kassirlar uchun savatdan o'chirish kodi — Sozlamalar → Xodimlar bo'limida va saytda."));
        // Обработчики сравнивают значение перед записью — эти установки лишнего сохранения не делают.
        var prefs = UserPreferences.Instance;
        AskRemovalReasonCheck.IsChecked = prefs.AskCartRemovalReason;
        RemovalThresholdBox.Text = prefs.CartRemovalReasonThreshold.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        CartRemovalDesc.Text += " " + SharedForAllTillsNote();
        RefreshRemovalBadgeUi(); // 2026-12-05
    }

    private void AskRemovalReason_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = AskRemovalReasonCheck.IsChecked == true;
        if (prefs.AskCartRemovalReason == enabled)
            return;
        if (RefuseNewEnable(AskRemovalReasonCheck, enabled))
            return;
        prefs.AskCartRemovalReason = enabled;
        prefs.SaveToDisk();
    }

    private void RemovalThreshold_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter)
            SaveRemovalThreshold();
    }

    private void RemovalThreshold_LostFocus(object? sender, RoutedEventArgs e) => SaveRemovalThreshold();

    /// <summary>Порог в сомах (0 — спрашивать при любом удалении). Неверный ввод — поле к сохранённому значению.</summary>
    private void SaveRemovalThreshold()
    {
        var prefs = UserPreferences.Instance;
        var raw = (RemovalThresholdBox.Text ?? "").Replace(" ", "").Replace(" ", "").Replace(',', '.');
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            || value < 0 || value > 10_000_000)
        {
            RemovalThresholdBox.Text = prefs.CartRemovalReasonThreshold.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        value = Math.Round(value, 2);
        RemovalThresholdBox.Text = value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        if (Math.Abs(prefs.CartRemovalReasonThreshold - value) < 0.001)
            return;
        prefs.CartRemovalReasonThreshold = value;
        prefs.SaveToDisk();
    }

    public void LoadBankQrSettings()
    {
        RefreshSphereUi();
        RefreshLanUi();
        RefreshShiftCloseUi();
        RefreshAutoMarkUi();
        RefreshCartRemovalUi();
        _bankSettings = new ObservableCollection<BankQrSetting>();
        var prefs = UserPreferences.Instance;

        // Обработчик сравнивает значение перед записью, поэтому эта установка не вызывает
        // лишнего сохранения настроек.
        DynamicQrCheck.IsChecked = prefs.DynamicPaymentQrEnabled;
        // 2026-12-11 (решение владельца: на «Старте» не купленное в Настройках не показывается): «QR с суммой» — платная функция (плитка payment_qr); значение не трогаем.
        var dynamicQrShown = !(NurMarketKassa.Services.StartPlanPolicy.StrictStart && !PaidTools.CardModuleOn("payment_qr"));
        DynamicQrCheck.IsVisible = dynamicQrShown;
        DynamicQrStatusText.IsVisible = dynamicQrShown;

        ShowTelegramToken(prefs);
        TelegramSummaryCheck.IsChecked = prefs.TelegramShiftSummaryEnabled;
        TelegramCommandsCheck.IsChecked = prefs.TelegramCommandsEnabled;
        OwnerPhoneBox.Text = prefs.OwnerPhone ?? "";
        RefreshAiKeyBoxes();
        // 2026-10-05, владелец: «строго соблюдай разделение тарифов». Бот на «Старте» — только купленный в
        // Маркетплейсе; ИИ (ключи Gemini, Groq, OpenRouter) — только «Стандарт».
        TelegramCard.IsVisible = TariffGate.CanUseTelegramBot;
        AiKeysPanel.IsVisible = TariffGate.CanUseAi && CanEditAiKeys;
        AiKeysHiddenText.IsVisible = TariffGate.CanUseAi && !CanEditAiKeys;
        AiTariffLockText.IsVisible = !TariffGate.CanUseAi && !TariffGate.PaidOnlyIfBought; // 2026-12-11: на «Старте» не купленное не показывается (без надписей-замков)
        AiTariffLockText.Text = TariffGate.AiLockedMessage;
        UpdateTelegramStatus();

        void AddBankRow(string bank, bool isCustom)
        {
            string? qrPath = prefs.BankQrPaths?.TryGetValue(bank, out var qr) == true ? qr : null;
            string? logoPath = prefs.BankLogoPaths?.TryGetValue(bank, out var customLogo) == true
                ? customLogo
                : null;

            // Пустой список отмеченных означает «владелец ещё не выбирал» — отмечаем те же
            // три банка, что показывались до обновления, чтобы касса не изменилась сама собой.
            var visible = prefs.VisibleBankNames is { Count: > 0 }
                ? prefs.VisibleBankNames
                : KyrgyzBanks.DefaultVisible.ToList();

            var row = new BankQrSetting
            {
                BankName = bank,
                LogoPath = logoPath,
                QrCodePath = qrPath,
                IsCustom = isCustom,
                ShowAtCheckout = visible.Contains(bank, StringComparer.OrdinalIgnoreCase),
            };
            row.PropertyChanged += BankRow_PropertyChanged;
            _bankSettings.Add(row);
        }

        foreach (var bank in _banks)
            AddBankRow(bank, isCustom: false);
        foreach (var bank in prefs.CustomBankNames)
            AddBankRow(bank, isCustom: true);

        BankQrItemsControl.ItemsSource = _bankSettings;
        RefreshDynamicQrStatus();
    }

    /// <summary>2026-11-26 (отчёт «Конкуренты», п. 1): подсказка под переключателем «QR с суммой» — какие из загруженных QR банков прошли самопроверку
    /// (контрольная сумма QR сходится с формулой ELQR) и получат QR с суммой, а каким останется обычный QR. Распознавание картинок — в фоне.</summary>
    private void RefreshDynamicQrStatus()
    {
        var items = _bankSettings.Where(b => !string.IsNullOrEmpty(b.QrCodePath)).Select(b => (b.BankName, Path: b.QrCodePath!)).ToList();
        if (items.Count == 0)
        {
            DynamicQrStatusText.Text = Tr.T("Загрузите QR банка ниже — тогда проверим, подходит ли он для QR с суммой.",
                "Төмөндө банктын QR'ын жүктөңүз — суммасы бар QR үчүн ылайыктуубу, текшеребиз.",
                "Upload a bank QR below — we will check whether it suits a QR with the amount.",
                "Aşağıya bankanın QR'ını yükleyin — tutarlı QR için uygun olup olmadığını kontrol ederiz.",
                "Quyida bank QR'ini yuklang — summali QR uchun mosligini tekshiramiz.");
            return;
        }
        DynamicQrStatusText.Text = Tr.T("Проверяем QR банков…", "Банктардын QR'ын текшерүүдөбүз…", "Checking the bank QR codes…", "Banka QR'ları kontrol ediliyor…", "Bank QR'lari tekshirilmoqda…");
        _ = Task.Run(() =>
        {
            var ok = new List<string>();
            var no = new List<string>();
            foreach (var (name, path) in items)
                (DynamicPaymentQrService.Inspect(path) == DynamicPaymentQrService.QrSupport.Ok ? ok : no).Add(name);
            var text = new System.Text.StringBuilder();
            if (ok.Count > 0)
                text.Append(Tr.T("QR с суммой будет у банков: ", "Суммасы бар QR төмөнкү банктарда болот: ", "A QR with the amount will work for: ", "Tutarlı QR şu bankalarda çalışır: ", "Summali QR quyidagi banklarda ishlaydi: ")).Append(string.Join(", ", ok)).Append('.');
            if (no.Count > 0)
            {
                if (text.Length > 0)
                    text.Append(' ');
                text.Append(Tr.T("Обычный QR (без суммы, покупатель вводит её сам): ", "Кадимки QR (суммасыз, сатып алуучу сумманы өзү жазат): ", "Regular QR (no amount, the customer types it): ", "Normal QR (tutarsız, müşteri kendisi girer): ", "Oddiy QR (summasiz, xaridor o'zi kiritadi): "))
                    .Append(string.Join(", ", no)).Append('.');
            }
            Dispatcher.UIThread.Post(() => DynamicQrStatusText.Text = text.ToString());
        });
    }

    private void UpdateTelegramStatus()
    {
        var prefs = UserPreferences.Instance;
        // 2026-10-05, владелец: «при подключении в админке бота касса тоже должна подключаться». Бот на сервере NurCRM —
        // общий для компании: сводки и ответы идут с сервера, на кассе его подключать не нужно.
        if (NurMarketKassa.Services.Api.ServerTelegramBotApi.LastKnownServerMode == true)
        {
            TelegramStatusText.Text = Tr.T("✓ Бот работает на сервере NurCRM для всей компании — на этой кассе подключать его не нужно.",
                "✓ Бот NurCRM серверинде бүт компания үчүн иштейт — бул кассада аны туташтыруунун кереги жок.",
                "✓ The bot runs on the NurCRM server for the whole company — no need to connect it on this till.",
                "✓ Bot, tüm şirket için NurCRM sunucusunda çalışıyor — bu kasada bağlamaya gerek yok.",
                "✓ Bot NurCRM serverida butun kompaniya uchun ishlaydi — bu kassada uni ulash shart emas.");
            return;
        }
        if (string.IsNullOrWhiteSpace(prefs.TelegramChatId))
        {
            TelegramStatusText.Text = Tr.T("Получатель не определён.", "Алуучу аныкталган жок.", "Recipient not set.", "Alıcı belirlenmedi.", "Qabul qiluvchi aniqlanmagan.");
            return;
        }

        TelegramStatusText.Text = string.IsNullOrWhiteSpace(prefs.TelegramChatTitle)
            ? Tr.T($"Получатель определён (чат {prefs.TelegramChatId}).", $"Алуучу аныкталды (чат {prefs.TelegramChatId}).", $"Recipient set (chat {prefs.TelegramChatId}).", $"Alıcı belirlendi (sohbet {prefs.TelegramChatId}).", $"Qabul qiluvchi aniqlandi (chat {prefs.TelegramChatId}).")
            : Tr.T($"Получатель: {prefs.TelegramChatTitle}.", $"Алуучу: {prefs.TelegramChatTitle}.", $"Recipient: {prefs.TelegramChatTitle}.", $"Alıcı: {prefs.TelegramChatTitle}.", $"Qabul qiluvchi: {prefs.TelegramChatTitle}.");
    }

    private void SaveTelegramToken()
    {
        var prefs = UserPreferences.Instance;
        var token = (TelegramTokenBox.Text ?? "").Trim();
        if (_telegramTokenHidden && token.Length == 0)
            return; // 2026-11-06: В3 Л5-21 — токен скрыт (поле пустое с пометкой «задан»): пустое поле = «не менялось», а не «стереть»
        if (prefs.TelegramBotToken == token)
            return;
        // 2026-10-21 (бот, ВАЖНО 13): другой бот — прежний получатель и владелец недействительны, подтверждаются заново кодом.
        if (TelegramBotOwner.BotId(prefs.TelegramBotToken) is { } oldBot && oldBot != TelegramBotOwner.BotId(token))
        {
            prefs.TelegramChatId = null;
            prefs.TelegramChatTitle = null;
            TelegramBotOwner.Reset();
        }
        prefs.TelegramBotToken = token;
        prefs.SaveToDisk();
    }

    private CancellationTokenSource? _telegramDetectCts;

    /// <summary>2026-10-21 (бот, К1): получатель и владелец — по одноразовому коду, который владелец отправляет боту. Раньше
    /// бралось чат последнего сообщения боту от кого угодно — получателем мог стать покупатель.</summary>
    private async void TelegramDetect_Click(object? sender, RoutedEventArgs e)
    {
        SaveTelegramToken();
        TelegramDetectButton.IsEnabled = false;
        _telegramDetectCts?.Cancel();
        _telegramDetectCts = new CancellationTokenSource();
        try
        {
            var token = UserPreferences.Instance.TelegramBotToken ?? "";
            if (string.IsNullOrWhiteSpace(token))
            {
                TelegramStatusText.Text = Tr.T("Сначала вставьте токен бота.", "Адегенде боттун токенин коюңуз.", "Paste the bot token first.", "Önce bot token'ını yapıştırın.", "Avval bot tokenini qo'ying.");
                return;
            }
            await TelegramBotService.TryRememberBotUsernameAsync(token.Trim()).ConfigureAwait(true);
            var (code, completion) = TelegramBotOwner.Begin(_telegramDetectCts.Token);
            TelegramStatusText.Text = Tr.T(
                $"Отправьте боту код {code} из СВОЕГО Telegram: в личный чат с ботом — просто цифры, в группу магазина — /code {code}. Код действует 10 минут. Жду…",
                $"Ботко {code} кодун ӨЗҮҢҮЗДҮН Telegram'дан жөнөтүңүз: бот менен жеке чатка — сандарды гана, дүкөндүн тобуна — /code {code}. Код 10 мүнөт жарактуу. Күтүп жатам…",
                $"Send the code {code} to the bot from YOUR Telegram: in a private chat with the bot — just the digits, in the shop group — /code {code}. The code is valid for 10 minutes. Waiting…",
                $"{code} kodunu bota KENDİ Telegram'ınızdan gönderin: botla özel sohbette — sadece rakamlar, mağaza grubunda — /code {code}. Kod 10 dakika geçerli. Bekliyorum…",
                $"{code} kodini botga O'Z Telegram'ingizdan yuboring: bot bilan shaxsiy chatga — faqat raqamlar, do'kon guruhiga — /code {code}. Kod 10 daqiqa amal qiladi. Kutyapman…");
            var result = await completion.ConfigureAwait(true);
            if (!result.Ok)
            {
                if (result.Error is not null)
                    TelegramStatusText.Text = result.Error;
                return;
            }
            UpdateTelegramStatus();
        }
        finally
        {
            TelegramDetectButton.IsEnabled = true;
        }
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // 2026-10-21: настройки закрыли — код подтверждения больше не ждём.
        _telegramDetectCts?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private async void TelegramTest_Click(object? sender, RoutedEventArgs e)
    {
        SaveTelegramToken();
        TelegramTestButton.IsEnabled = false;
        TelegramStatusText.Text = Tr.T("Отправляю…", "Жөнөтүлүүдө…", "Sending…", "Gönderiliyor…", "Yuborilmoqda…");
        try
        {
            // 2026-10-21 (бот): «&» и «<» в названии магазина ломали пробное сообщение — экранируем; текст на языке программы.
            var shop = System.Net.WebUtility.HtmlEncode(UserPreferences.Instance.StoreName ?? "");
            var error = await TelegramBotService
                .SendAsync($"<b>{shop}</b>\n\n" + Tr.T("Пробное сообщение из кассы. Если вы его видите — бот настроен верно.",
                    "Кассадан сынак билдирүү. Аны көрүп жатсаңыз — бот туура жөндөлгөн.", "A test message from the kassa. If you see it, the bot is set up correctly.",
                    "Kasadan deneme mesajı. Görüyorsanız bot doğru ayarlanmış.", "Kassadan sinov xabari. Uni ko'rayotgan bo'lsangiz — bot to'g'ri sozlangan."))
                .ConfigureAwait(true);
            TelegramStatusText.Text = error ?? Tr.T("Отправлено — проверьте Telegram.", "Жөнөтүлдү — Telegram'ды текшериңиз.", "Sent — check Telegram.", "Gönderildi — Telegram'ı kontrol edin.", "Yuborildi — Telegram'ni tekshiring.");
        }
        finally
        {
            TelegramTestButton.IsEnabled = true;
        }
    }

    private void TelegramSummary_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = TelegramSummaryCheck.IsChecked == true;
        if (prefs.TelegramShiftSummaryEnabled == enabled)
            return;
        prefs.TelegramShiftSummaryEnabled = enabled;
        prefs.SaveToDisk();
    }

    /// <summary>Открывает мастер подключения бота. После закрытия перечитываем поля: мастер
    /// мог сохранить токен, получателя и переключатели, и настройки не должны показывать
    /// устаревшие значения.</summary>
    private async void TelegramWizard_Click(object? sender, RoutedEventArgs e)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(owner, NurMarketKassa.Services.FuncRights.ManageTgBot))
            return;
        var window = new TelegramBotSetupWindow();

        if (owner != null)
            await window.ShowDialog(owner).ConfigureAwait(true);
        else
            window.Show();

        var prefs = UserPreferences.Instance;
        ShowTelegramToken(prefs);
        TelegramSummaryCheck.IsChecked = prefs.TelegramShiftSummaryEnabled;
        TelegramCommandsCheck.IsChecked = prefs.TelegramCommandsEnabled;
        UpdateTelegramStatus();
    }

    private void TelegramCommands_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = TelegramCommandsCheck.IsChecked == true;
        if (prefs.TelegramCommandsEnabled == enabled)
            return;

        prefs.TelegramCommandsEnabled = enabled;
        prefs.SaveToDisk();

        // Опрос поднимаем (или гасим) сразу, не дожидаясь перезапуска кассы: владелец только
        // что включил функцию и ждёт, что бот начнёт отвечать прямо сейчас.
        App.GetRequiredService<MainWindowHostBridge>().Window?.StartTelegramBot();
    }

    /// <summary>Ручная рассылка напоминаний. Уходит только подписавшимся на бота — Telegram не
    /// позволяет написать человеку по номеру телефона (см. TelegramBotPollingService).</summary>
    private async void TelegramDebtReminders_Click(object? sender, RoutedEventArgs e)
    {
        if (!TelegramBotService.IsConfigured)
        {
            TelegramStatusText.Text = Tr.T(
                "Сначала подключите бота: вставьте токен и определите получателя.",
                "Адегенде ботту туташтырыңыз: токенди коюп, алуучуну аныктаңыз.",
                "Connect the bot first: paste the token and detect the recipient.",
                "Önce botu bağlayın: token'ı yapıştırın ve alıcıyı belirleyin.",
                "Avval botni ulang: tokenni qo'ying va qabul qiluvchini aniqlang.");
            return;
        }

        TelegramDebtRemindersButton.IsEnabled = false;
        TelegramStatusText.Text = Tr.T("Рассылаю напоминания…", "Эскертмелер жөнөтүлүүдө…", "Sending reminders…", "Hatırlatmalar gönderiliyor…", "Eslatmalar yuborilmoqda…");
        try
        {
            // 2026-09-28: должники и chat_id — со сводки сервера (BE-03/BE-04), старый путь — запасной.
            var bot = new TelegramBotPollingService(
                App.GetRequiredService<NurMarketKassa.Services.Api.ISalesApiService>(),
                App.GetRequiredService<NurMarketKassa.Services.Api.IClientsApiService>(),
                App.GetRequiredService<NurMarketKassa.Services.Api.ClientDebtsApiService>());

            var sent = await bot.SendDebtRemindersAsync().ConfigureAwait(true);
            // 2026-10-21 (бот, ВАЖНО 8): повторная рассылка тем, кому уже писали за 20 часов, не уходит — говорим об этом честно.
            var skipped = bot.LastRemindersSkippedRecent;
            var skippedText = skipped > 0
                ? Tr.T($" Ещё {skipped} — уже получили напоминание за последние 20 часов, повторно не шлём.", $" Дагы {skipped} — акыркы 20 саатта эскертме алышкан, кайра жөнөтпөйбүз.",
                    $" {skipped} more already got a reminder in the last 20 hours — not sent again.", $" {skipped} kişi son 20 saatte hatırlatma aldı — tekrar gönderilmedi.",
                    $" Yana {skipped} kishi oxirgi 20 soatda eslatma olgan — qayta yuborilmadi.")
                : "";
            TelegramStatusText.Text = sent > 0 || skipped > 0
                ? Tr.T($"Отправлено напоминаний: {sent}.", $"Жөнөтүлгөн эскертмелер: {sent}.", $"Reminders sent: {sent}.", $"Gönderilen hatırlatma sayısı: {sent}.", $"Yuborilgan eslatmalar: {sent}.") + skippedText
                : Tr.T(
                    "Некому отправлять: должники не подписаны на бота. Список со ссылками WhatsApp пришлёт команда /dolgi.",
                    "Алуучулар жок: карызкорлор ботко жазылышкан эмес. WhatsApp шилтемелери бар тизмени /dolgi буйругу жөнөтөт.",
                    "No one to send to: the debtors haven't subscribed to the bot. The /dolgi command will send you a list with WhatsApp links.",
                    "Gönderilecek kimse yok: borçlular bota abone olmamış. WhatsApp bağlantılı listeyi /dolgi komutu gönderir.",
                    "Eslatma yuboriladigan hech kim yo'q: qarzdorlar botga obuna bo'lmagan. WhatsApp havolalari bilan ro'yxatni /dolgi buyrug'i yuboradi.");
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"OperationsSettingsView: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
            TelegramStatusText.Text = Tr.T("Не удалось разослать напоминания: ", "Эскертмелерди жөнөтүү мүмкүн болгон жок: ", "Couldn't send reminders: ", "Hatırlatmalar gönderilemedi: ", "Eslatmalarni yuborib bo'lmadi: ") + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
        }
        finally
        {
            TelegramDebtRemindersButton.IsEnabled = true;
        }
    }

    /// <summary>2026-09-30: ключ ИИ-помощника бота (Google Gemini, бесплатный). Пустое поле — ИИ выключен.</summary>
    private void TelegramAiKey_LostFocus(object? sender, RoutedEventArgs e) => SaveTelegramAiKey();

    // 2026-10-22 (аудит 1.17.59, П-Г, Б3): ключи ИИ видны кассиру открытым текстом. Теперь: кассир их не видит вовсе (только
    // «задан / не задан»); владелец/админ — поля пустые с пометкой «ключ задан» (ключ в Text не лежит, его не прочитать
    // ни глазом, ни через автоматизацию), «Показать» вставляет ключи в поля. Пустое скрытое поле = «не менялось».
    private bool _aiKeysRevealed;

    /// <summary>Видеть и показывать ключи ИИ и токен бота: только владелец/админ по роли из профиля NurCRM.
    /// 2026-11-06: В3 Л5-21 — автономный режим сюда больше НЕ входит: ключи, введённые при входе через NurCRM, лежат в тех же настройках, и вошедший автономно их видел.</summary>
    private static bool CanSeeAiKeys
    {
        get
        {
            // 2026-11-05 (ревью волн 0–3, Л4-10): запуск с ключом --owner сам по себе ключи ИИ не открывает (кассир мог так их увидеть) — только роль из профиля.
            if (App.AppHost?.Services is not { } sp)
                return false;
            if (Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<NurMarketKassa.Core.Contracts.IAutonomousAuthService>(sp) is { IsCurrentSessionAutonomous: true })
                return false;
            return Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<NurMarketKassa.Services.Api.IAuthApiService>(sp) is { } auth
                   && PermissionService.IsOwnerOrAdmin(auth.UserPayload);
        }
    }

    /// <summary>Вводить новые ключи ИИ: владелец/админ и автономный режим (владелец автономной кассы вводит свои ключи, но уже сохранённые не видит — их показывает только <see cref="CanSeeAiKeys"/>).</summary>
    private static bool CanEditAiKeys =>
        CanSeeAiKeys
        || (App.AppHost?.Services is { } sp
            && Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<NurMarketKassa.Core.Contracts.IAutonomousAuthService>(sp) is { IsCurrentSessionAutonomous: true });

    // 2026-11-06: В3 Л5-21 — токен бота: тем, кто не вправе видеть ключи, поле показывается пустым с пометкой «токен задан» (как ключи ИИ); пустое поле при сохранении = «не менялось».
    private bool _telegramTokenHidden;

    private void ShowTelegramToken(UserPreferences prefs)
    {
        _telegramTokenHidden = !CanSeeAiKeys && !string.IsNullOrWhiteSpace(prefs.TelegramBotToken);
        TelegramTokenBox.Text = _telegramTokenHidden ? "" : prefs.TelegramBotToken ?? "";
        TelegramTokenBox.Watermark = _telegramTokenHidden
            ? "•••••••• " + Tr.T("(токен задан)", "(токен коюлган)", "(token is set)", "(token ayarlı)", "(token kiritilgan)")
            : "123456789:AA...";
    }

    private void RefreshAiKeyBoxes()
    {
        var prefs = UserPreferences.Instance;
        var canSee = CanSeeAiKeys;
        var canEdit = CanEditAiKeys;
        if (!canSee)
            _aiKeysRevealed = false;
        static string State(string? key) => string.IsNullOrWhiteSpace(key)
            ? Tr.T("не задан", "коюлган эмес", "not set", "ayarlanmadı", "kiritilmagan")
            : Tr.T("задан", "коюлган", "set", "ayarlandı", "kiritilgan");
        AiKeysHiddenText.Text = Tr.T(
            $"Ключи ИИ: Gemini — {State(prefs.TelegramAiKey)}, Groq — {State(prefs.GroqApiKey)}, OpenRouter — {State(prefs.OpenRouterApiKey)}. Смотреть и менять их может только владелец.",
            $"ЖИ ачкычтары: Gemini — {State(prefs.TelegramAiKey)}, Groq — {State(prefs.GroqApiKey)}, OpenRouter — {State(prefs.OpenRouterApiKey)}. Аларды ээси гана көрүп, өзгөртө алат.",
            $"AI keys: Gemini — {State(prefs.TelegramAiKey)}, Groq — {State(prefs.GroqApiKey)}, OpenRouter — {State(prefs.OpenRouterApiKey)}. Only the owner can view and change them.",
            $"YZ anahtarları: Gemini — {State(prefs.TelegramAiKey)}, Groq — {State(prefs.GroqApiKey)}, OpenRouter — {State(prefs.OpenRouterApiKey)}. Yalnızca sahibi görebilir ve değiştirebilir.",
            $"SI kalitlari: Gemini — {State(prefs.TelegramAiKey)}, Groq — {State(prefs.GroqApiKey)}, OpenRouter — {State(prefs.OpenRouterApiKey)}. Faqat egasi ko'ra va o'zgartira oladi.");
        if (!canEdit)
        {
            TelegramAiKeyBox.Text = GroqKeyBox.Text = OpenRouterKeyBox.Text = "";
            return;
        }
        AiKeysRevealButton.IsVisible = canSee; // 2026-11-06: В3 Л5-21 — «Показать ключи» только тем, кто вправе их видеть

        TelegramAiManyKeysButton.Content = Tr.T("Несколько ключей…", "Бир нече ачкыч…", "Several keys…", "Birden çok anahtar…", "Bir nechta kalit…");
        AiKeysRevealButton.Content = _aiKeysRevealed
            ? Tr.T("Скрыть ключи", "Ачкычтарды жашыруу", "Hide keys", "Anahtarları gizle", "Kalitlarni yashirish")
            : Tr.T("Показать ключи", "Ачкычтарды көрсөтүү", "Show keys", "Anahtarları göster", "Kalitlarni ko'rsatish");
        void Set(TextBox box, string? key, string hint)
        {
            box.PasswordChar = _aiKeysRevealed ? '\0' : '•';
            box.Text = _aiKeysRevealed ? key ?? "" : "";
            box.Watermark = !_aiKeysRevealed && !string.IsNullOrWhiteSpace(key)
                ? "•••••••• " + Tr.T("(ключ задан)", "(ачкыч коюлган)", "(key is set)", "(anahtar ayarlı)", "(kalit kiritilgan)")
                : hint;
        }
        Set(TelegramAiKeyBox, prefs.TelegramAiKey, "AIza...");
        Set(GroqKeyBox, prefs.GroqApiKey, "gsk_...");
        Set(OpenRouterKeyBox, prefs.OpenRouterApiKey, "sk-or-...");
    }

    private void AiKeysReveal_Click(object? sender, RoutedEventArgs e)
    {
        if (!CanSeeAiKeys)
            return;
        // Что набрано в скрытом поле — сначала сохраняем, потом переключаем вид.
        SaveTelegramAiKey();
        SaveProviderKey(GroqKeyBox, isGroq: true);
        SaveProviderKey(OpenRouterKeyBox, isGroq: false);
        _aiKeysRevealed = !_aiKeysRevealed;
        RefreshAiKeyBoxes();
    }

    private void SaveTelegramAiKey()
    {
        var prefs = UserPreferences.Instance;
        var key = (TelegramAiKeyBox.Text ?? "").Trim();
        if ((prefs.TelegramAiKey ?? "") == key || (!_aiKeysRevealed && key.Length == 0))
            return;
        prefs.TelegramAiKey = string.IsNullOrEmpty(key) ? null : key;
        prefs.SaveToDisk();
        if (!_aiKeysRevealed)
            RefreshAiKeyBoxes();
    }

    /// <summary>2026-10-26: окно списка ключей Gemini (до 10, из разных Google-аккаунтов). Поле выше — основной (первый) ключ.</summary>
    private async void TelegramAiManyKeys_Click(object? sender, RoutedEventArgs e)
    {
        SaveTelegramAiKey();
        await GeminiKeysWindow.ShowAsync(TopLevel.GetTopLevel(this) as Window).ConfigureAwait(true);
        RefreshAiKeyBoxes();
    }

    private void TelegramAiGetKey_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://aistudio.google.com/app/apikey") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"OperationsSettingsView: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
            TelegramAiStatusText.Text = "https://aistudio.google.com/app/apikey — " + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
        }
    }

    private async void TelegramAiTest_Click(object? sender, RoutedEventArgs e)
    {
        SaveTelegramAiKey();
        var key = UserPreferences.Instance.TelegramAiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            TelegramAiStatusText.Text = Tr.T("Вставьте ключ Google.", "Google ачкычын коюңуз.", "Paste the Google key.", "Google anahtarını yapıştırın.", "Google kalitini qo'ying.");
            return;
        }

        TelegramAiTestButton.IsEnabled = false;
        TelegramAiStatusText.Text = Tr.T("Проверяю…", "Текшерилүүдө…", "Checking…", "Kontrol ediliyor…", "Tekshirilmoqda…");
        try
        {
            var (ok, message) = await TelegramAiChat.TestKeyAsync(key!, CancellationToken.None).ConfigureAwait(true);
            TelegramAiStatusText.Text = ok
                ? Tr.T("ИИ отвечает: ", "ЖИ жооп берет: ", "AI replies: ", "YZ yanıt veriyor: ", "SI javob bermoqda: ") + message
                : Tr.T("Не получилось: ", "Болбоду: ", "Failed: ", "Olmadı: ", "Bo'lmadi: ") + message;
        }
        finally
        {
            TelegramAiTestButton.IsEnabled = true;
        }
    }

    /// <summary>2026-10-05, владелец: «где вставить ключ ИИ? тут нету». Ключи Groq и OpenRouter — как ключ Gemini:
    /// сохраняются при уходе из поля, «Проверить» — запрос к модели (AiProviders). Пустое поле — выключено.</summary>
    private void GroqKey_LostFocus(object? sender, RoutedEventArgs e) => SaveProviderKey(GroqKeyBox, isGroq: true);

    private void OpenRouterKey_LostFocus(object? sender, RoutedEventArgs e) => SaveProviderKey(OpenRouterKeyBox, isGroq: false);

    private void SaveProviderKey(TextBox box, bool isGroq)
    {
        var prefs = UserPreferences.Instance;
        var key = (box.Text ?? "").Trim();
        if (((isGroq ? prefs.GroqApiKey : prefs.OpenRouterApiKey) ?? "") == key || (!_aiKeysRevealed && key.Length == 0))
            return;
        if (isGroq)
            prefs.GroqApiKey = string.IsNullOrEmpty(key) ? null : key;
        else
            prefs.OpenRouterApiKey = string.IsNullOrEmpty(key) ? null : key;
        prefs.SaveToDisk();
        if (!_aiKeysRevealed)
            RefreshAiKeyBoxes();
    }

    private void GroqGetKey_Click(object? sender, RoutedEventArgs e) => OpenKeyPage("https://console.groq.com/keys", GroqStatusText);

    private void OpenRouterGetKey_Click(object? sender, RoutedEventArgs e) => OpenKeyPage("https://openrouter.ai/keys", OpenRouterStatusText);

    private static void OpenKeyPage(string url, TextBlock status)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"OperationsSettingsView: сбой, показанный пользователю: {ex}", "WARNING"); // 2026-11-13 (Н-4): сырой текст — в журнал, на экран — понятный
            status.Text = url + " — " + NurMarketKassa.Services.ServerOutageMonitor.UserText(ex);
        }
    }

    private async void GroqTest_Click(object? sender, RoutedEventArgs e) =>
        await TestProviderKeyAsync(GroqKeyBox, GroqTestButton, GroqStatusText, isGroq: true).ConfigureAwait(true);

    private async void OpenRouterTest_Click(object? sender, RoutedEventArgs e) =>
        await TestProviderKeyAsync(OpenRouterKeyBox, OpenRouterTestButton, OpenRouterStatusText, isGroq: false).ConfigureAwait(true);

    private async Task TestProviderKeyAsync(TextBox box, Button button, TextBlock status, bool isGroq)
    {
        SaveProviderKey(box, isGroq);
        var key = isGroq ? UserPreferences.Instance.GroqApiKey : UserPreferences.Instance.OpenRouterApiKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            status.Text = Tr.T("Вставьте ключ.", "Ачкычты коюңуз.", "Paste the key.", "Anahtarı yapıştırın.", "Kalitni qo'ying.");
            return;
        }

        button.IsEnabled = false;
        status.Text = Tr.T("Проверяю…", "Текшерилүүдө…", "Checking…", "Kontrol ediliyor…", "Tekshirilmoqda…");
        try
        {
            var (ok, message) = isGroq
                ? await AiProviders.TestGroqAsync(key!, CancellationToken.None).ConfigureAwait(true)
                : await AiProviders.TestOpenRouterAsync(key!, CancellationToken.None).ConfigureAwait(true);
            status.Text = (ok ? "✓ " : Tr.T("Не получилось: ", "Болбоду: ", "Failed: ", "Olmadı: ", "Bo'lmadi: ")) + message;
            PosLogger.Log($"Настройки: ключ {(isGroq ? "Groq" : "OpenRouter")} {(ok ? "работает" : "не подошёл")}.", "INFO");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void OwnerPhone_LostFocus(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var phone = (OwnerPhoneBox.Text ?? "").Trim();
        if (prefs.OwnerPhone == phone)
            return;
        prefs.OwnerPhone = phone;
        prefs.SaveToDisk();
    }

    /// <summary>Переключатель «QR с суммой чека». По умолчанию выключен: формула контрольной
    /// суммы ELQR сверена с настоящими QR MBank, но приложения других банков на таком коде не
    /// проверялись — включать осознанно, после пробного сканирования.</summary>
    private void DynamicQr_Changed(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        var enabled = DynamicQrCheck.IsChecked == true;
        if (prefs.DynamicPaymentQrEnabled == enabled)
            return;
        prefs.DynamicPaymentQrEnabled = enabled;
        prefs.SaveToDisk();
    }


    /// <summary>Сохраняет отметки «показывать при оплате». Пишем весь список целиком, а не
    /// по одной записи: так в настройках не остаётся банков, которые владелец уже снял.</summary>
    private void BankRow_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BankQrSetting.ShowAtCheckout) || _bankSettings is null)
            return;

        var prefs = UserPreferences.Instance;
        prefs.VisibleBankNames = _bankSettings
            .Where(x => x.ShowAtCheckout)
            .Select(x => x.BankName)
            .ToList();
        prefs.SaveToDisk();
    }

    private void AddBank_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        var name = AddBankDialog.Show(owner, KyrgyzBanks.All
            .Where(x => !_banks.Contains(x, StringComparer.OrdinalIgnoreCase)
                && !UserPreferences.Instance.CustomBankNames.Contains(x, StringComparer.OrdinalIgnoreCase))
            .ToList());
        if (string.IsNullOrWhiteSpace(name))
            return;

        var prefs = UserPreferences.Instance;
        bool alreadyExists = _banks.Contains(name, StringComparer.OrdinalIgnoreCase)
            || prefs.CustomBankNames.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (alreadyExists)
        {
            PosMessageBox.Show(
                Tr.T("Банк с таким названием уже есть в списке.", "Мындай аталыштагы банк тизмеде бар.", "A bank with this name is already on the list.", "Bu adda bir banka listede zaten var.", "Bunday nomli bank ro'yxatda allaqachon bor."),
                Tr.T("Новый банк", "Жаңы банк", "New bank", "Yeni banka", "Yangi bank"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        prefs.CustomBankNames.Add(name);
        if (!prefs.VisibleBankNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            // Банк добавляют, чтобы им платить. Заставлять после этого искать галочку —
            // лишний шаг, который владелец пропустит и решит, что добавление не сработало.
            if (prefs.VisibleBankNames.Count == 0)
                prefs.VisibleBankNames = KyrgyzBanks.DefaultVisible.ToList();
            prefs.VisibleBankNames.Add(name);
        }
        prefs.SaveToDisk();
        LoadBankQrSettings();
    }

    private void RemoveBank_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BankQrSetting setting } || !setting.IsCustom)
            return;

        if (PosMessageBox.Show(
                TopLevel.GetTopLevel(this) as Window,
                Tr.T(
                    $"Удалить банк {setting.BankName} из списка вместе с загруженным QR-кодом?",
                    $"{setting.BankName} банкын жүктөлгөн QR-коду менен кошо тизмеден өчүрөсүзбү?",
                    $"Remove bank {setting.BankName} from the list along with its uploaded QR code?",
                    $"{setting.BankName} bankası, yüklenen QR koduyla birlikte listeden silinsin mi?",
                    $"{setting.BankName} banki yuklangan QR-kodi bilan birga ro'yxatdan o'chirilsinmi?"),
                Tr.T("Удаление банка", "Банкты өчүрүү", "Remove bank", "Bankayı sil", "Bankni o'chirish"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                // 2026-10-22 (модалки, пакет 4): «Удалить» красной вместо «Продолжить».
                confirmText: Tr.T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"),
                cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                danger: true) != MessageBoxResult.Yes)
        {
            return;
        }

        var prefs = UserPreferences.Instance;
        string? previousQrPath = setting.QrCodePath;
        prefs.CustomBankNames.RemoveAll(b => string.Equals(b, setting.BankName, StringComparison.OrdinalIgnoreCase));
        prefs.BankQrPaths?.Remove(setting.BankName);
        prefs.BankLogoPaths?.Remove(setting.BankName);
        prefs.SaveToDisk();
        DeleteManagedQrFile(previousQrPath);
        LoadBankQrSettings();
    }

    private async void ChangeLogo_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BankQrSetting setting })
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.T($"Выберите логотип для {setting.BankName}", $"{setting.BankName} үчүн логотип тандаңыз", $"Select a logo for {setting.BankName}", $"{setting.BankName} için logo seçin", $"{setting.BankName} uchun logotip tanlang"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Tr.T("Изображения", "Сүрөттөр", "Images", "Görseller", "Rasmlar")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp" } }
            }
        });

        var path = files.Count > 0 ? await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.PermanentPathAsync(files[0]).ConfigureAwait(true) : null; // 2026-11-05 (А4-06): Android — копия в папку данных
        if (string.IsNullOrEmpty(path))
            return;

        setting.LogoPath = path;

        var prefs = UserPreferences.Instance;
        prefs.BankLogoPaths ??= new Dictionary<string, string>();
        prefs.BankLogoPaths[setting.BankName] = path;
        prefs.SaveToDisk();
    }

    private async void LoadQrCode_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not BankQrSetting setting)
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.T($"Выберите QR-код для банка {setting.BankName}", $"{setting.BankName} банкы үчүн QR-код тандаңыз", $"Select a QR code for {setting.BankName}", $"{setting.BankName} bankası için QR kodu seçin", $"{setting.BankName} banki uchun QR-kod tanlang"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Tr.T("Изображения", "Сүрөттөр", "Images", "Görseller", "Rasmlar")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp" } }
            }
        });

        var path = files.Count > 0 ? await NurMarketKassa.AvaloniaHost.Services.ImportFileBridge.PermanentPathAsync(files[0]).ConfigureAwait(true) : null; // 2026-11-05 (А4-06)
        if (string.IsNullOrEmpty(path))
            return;

        if (topLevel is Window owner)
            await OpenQrEditorAsync(owner, setting, path);
    }

    private async void EditQrCode_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BankQrSetting setting }
            || string.IsNullOrWhiteSpace(setting.QrCodePath)
            || !File.Exists(setting.QrCodePath)
            || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        await OpenQrEditorAsync(owner, setting, setting.QrCodePath);
    }

    private void RemoveQrCode_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BankQrSetting setting })
            return;

        if (PosMessageBox.Show(
                TopLevel.GetTopLevel(this) as Window,
                Tr.T($"Убрать QR-код банка {setting.BankName}?", $"{setting.BankName} банкынын QR-кодун өчүрөсүзбү?", $"Remove the QR code for {setting.BankName}?", $"{setting.BankName} bankasının QR kodu kaldırılsın mı?", $"{setting.BankName} bankining QR-kodi olib tashlansinmi?"),
                Tr.T("Удаление QR-кода", "QR-кодду өчүрүү", "Remove QR code", "QR kodunu kaldır", "QR-kodni olib tashlash"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                // 2026-10-22 (модалки, пакет 4): «Убрать» красной вместо «Продолжить».
                confirmText: Tr.T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash"),
                cancelText: Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                danger: true) != MessageBoxResult.Yes)
        {
            return;
        }

        string? previousPath = setting.QrCodePath;
        setting.QrCodePath = null;
        SaveBankQrSettings();
        DeleteManagedQrFile(previousPath);
    }

    private async Task OpenQrEditorAsync(Window owner, BankQrSetting setting, string sourcePath)
    {
        string? previousPath = setting.QrCodePath;
        var dialog = new QrCropDialog(sourcePath, setting.BankName);
        string? editedPath = await dialog.ShowDialog<string?>(owner);
        if (string.IsNullOrWhiteSpace(editedPath))
            return;

        setting.QrCodePath = editedPath;
        SaveBankQrSettings();

        if (!string.Equals(previousPath, editedPath, StringComparison.OrdinalIgnoreCase))
            DeleteManagedQrFile(previousPath);
    }

    private static void DeleteManagedQrFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            string managedDirectory = Path.GetFullPath(QrCropDialog.GetManagedQrDirectory())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string candidate = Path.GetFullPath(path);
            if (candidate.StartsWith(managedDirectory, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                File.Delete(candidate);
        }
        catch
        {
            // The preference is already removed; failure to clean an old managed copy is harmless.
        }
    }

    private void SaveBankQrSettings()
    {
        var prefs = UserPreferences.Instance;
        prefs.BankQrPaths ??= new Dictionary<string, string>();
        prefs.BankQrPaths.Clear();
        foreach (var bs in _bankSettings)
        {
            if (!string.IsNullOrEmpty(bs.QrCodePath))
                prefs.BankQrPaths[bs.BankName] = bs.QrCodePath;
        }

        prefs.SaveToDisk();
        RefreshDynamicQrStatus(); // 2026-11-26: загрузили/убрали QR банка — подсказка «подходит ли для QR с суммой» обновляется

        // Экран покупателя кеширует InformationImagePath до следующего события
        // (продажа/статус оплаты). Без явного пинка новый QR не появится там,
        // пока не пройдёт следующая продажа.
        _ = App.GetRequiredService<AvaloniaCustomerDisplayService>().ApplySettingsAsync();
    }
}
