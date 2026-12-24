using NurMarketKassa.Core.Application;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>«Помощник: калькуляция» программы владельца (2026-09-26). Пять вкладок по образцу
/// конкурентов: цена и наценка с округлением и налогом (Эвотор, Контур.Маркет), себестоимость
/// партии с распределением доп. расходов (МойСклад), проверка цен всего склада и стоимость склада
/// (Loyverse), безубыточность и цель, скидка/акция. Считает на месте и на сервер ничего не
/// пишет — цены меняются в «Складе» (или кликом по строке «Проверки цен», 2026-11-27: откроется карточка товара).
///
/// Формулы: наценка = (Ц − З) / З; маржа = (Ц − З) / Ц; цена от маржи с налогом с выручки t:
/// Ц = З / (1 − М − t); безубыточность = постоянные расходы / (маржа − t); чтобы скидка d при марже
/// m принесла ту же прибыль, продавать надо в m / (m − d) раз больше.</summary>
public partial class CalculatorWindow : Window, IOwnerSection
{
    private static readonly double[] TaxPresets = { 0, 0.5, 1, 2, 4 };
    private static readonly double[] RoundSteps = { 0, 1, 5, 10 };

    private readonly ObservableCollection<BatchRow> _batchRows = new();
    private readonly List<AuditRow> _auditAll = new();
    private IReadOnlyList<CatalogProductTileVm> _products = Array.Empty<CatalogProductTileVm>();

    private string _tab = "price";
    private string _mode = "markup";
    private string _split = "sum";
    private string _auditFilter = "all";
    // 2026-09-26, «калькуляция цен неправильно»: по умолчанию цена округлялась вверх до 1 сом, и
    // 35 + 30% показывалось как 46 без расчётных 45,50. Теперь по умолчанию точная цена, округление —
    // по выбору, и тогда рядом видна цена до округления.
    private double _roundStep = 0;
    private double? _currentPrice;
    private bool _salesLoaded;
    private double? _monthRevenue;
    private double? _monthGrossProfit;
    private bool _ready;

    public CalculatorWindow()
    {
        InitializeComponent();
        if (AppMode.IsOwner)
            SectionMinHeight.Track(RootGrid, RootGrid, BatchPage, AuditPage); // 2026-12-23 (аудит владельца №5, п. 1): в программе владельца раздел прокручивается по высоте, когда нижней таблице не хватает места (SectionMinHeight)
        for (var i = 0; i < 3; i++)
            _batchRows.Add(new BatchRow());
        BatchGrid.ItemsSource = _batchRows;
        ReloadProducts(); // 2026-12-24 (аудит владельца №11, п. 4): каталог читается в фоне, окно открывается сразу
        BuildChips();
        ApplyTexts();
        WireAuditEdit(); // 2026-11-27: клик/Enter по строке «Проверки цен» открывает карточку товара
        _ready = true;
        // 2026-11-19: расчёт попадает в «Последние расчёты», когда поле закончили править
        foreach (var box in new[] { CostBox, ModeValueBox, TaxBox })
            box.LostFocus += (_, _) => CommitHistory();
        RecalcPrice();
        RecalcBatch();
        RecalcBreakEven();
        RecalcPromo();
        Tr.LanguageChanged += OnLanguageChanged;
        // 2026-10-01, владелец: «в калькуляции проверка товаров не обновляется и выдаёт старые
        // данные». Раздел программы владельца не закрывается, а прячется — товары читались один раз
        // при открытии окна, и цены/остатки после правки в «Складе» или с кассы не менялись до
        // перезапуска. Теперь перечитываем: после синхронизации каталога, при каждом показе раздела
        // и по кнопке «Обновить» (она же сначала тянет каталог с сервера).
        CatalogCacheService.CatalogChanged += OnCatalogChanged;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible && _ready)
                ReloadProducts();
        };
        Closed += (_, _) =>
        {
            Tr.LanguageChanged -= OnLanguageChanged;
            CatalogCacheService.CatalogChanged -= OnCatalogChanged;
            _catalogPause?.Stop();
            _productsGen++; // идущее чтение каталога больше не применяется
        };
    }

    // 2026-12-24 (аудит владельца №11, п. 4): синхронизация присылает изменения каталога пачками — перечитываем раз через 1,5 с после последнего, а не на каждое
    private Avalonia.Threading.DispatcherTimer? _catalogPause;

    private void OnCatalogChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_catalogPause == null)
        {
            _catalogPause = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _catalogPause.Tick += (_, _) =>
            {
                _catalogPause.Stop();
                ReloadProducts();
            };
        }
        _catalogPause.Stop();
        _catalogPause.Start();
    });

    /// <summary>2026-10-01: свежие товары из локальной базы (её обновляет синхронизация каталога).
    /// 2026-12-24 (аудит владельца №11, п. 4): база (до 15 тыс. товаров) читается в фоне; результат старого чтения, если уже идёт новое, не применяется.</summary>
    private void ReloadProducts() => _ = ReloadProductsAsync();

    private async Task ReloadProductsAsync()
    {
        try
        {
            if (await LoadProductsAsync().ConfigureAwait(true))
            {
                RecalcAudit();
                UpdateAuditStamp();
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Калькуляция: каталог не обновлён: {ex.Message}", "WARNING");
        }
    }

    private int _productsGen;

    /// <summary>Последнее чтение каталога (для тестов — дождаться окончания).</summary>
    internal Task<bool> ProductsLoad { get; private set; } = Task.FromResult(false);

    // 2026-10-21 (пакет 1, п. 111): «Обновить · 14:53» не походило на кнопку — на кнопке только «Обновить», время — подписью рядом.
    private void UpdateAuditStamp()
    {
        AuditRefreshButton.Content = Tr.T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash");
        var time = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
        AuditStampText.Text = Tr.T($"данные на {time}", $"{time} абалы", $"as of {time}", $"{time} itibarıyla", $"{time} holatiga");
    }

    private async void AuditRefresh_Click(object? sender, RoutedEventArgs e)
    {
        AuditRefreshButton.IsEnabled = false;
        AuditRefreshButton.Content = Tr.T("Обновление…", "Жаңыртылууда…", "Refreshing…", "Yenileniyor…", "Yangilanmoqda…");
        try
        {
            var result = await App.GetRequiredService<NurMarketKassa.Core.Contracts.ICatalogCacheService>()
                .SyncCatalogFullAsync().ConfigureAwait(true);
            if (!result.Success)
                PosLogger.Log($"Калькуляция: каталог не обновлён с сервера: {result.ErrorMessage}", "WARNING");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Калькуляция: обновление каталога упало: {ex.Message}", "WARNING");
        }
        finally
        {
            ReloadProducts();
            AuditRefreshButton.IsEnabled = true;
        }
    }

    private void OnLanguageChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        ApplyTexts();
        BuildChips();
        RecalcAll();
    });

    // ------------------------------------------------------------------ данные

    /// <summary>2026-12-24 (аудит владельца №11, п. 4): чтение SQLite — в Task.Run; true — товары применены (не перебиты более новым чтением).</summary>
    private Task<bool> LoadProductsAsync()
    {
        var gen = ++_productsGen;
        return ProductsLoad = LoadAsync();

        async Task<bool> LoadAsync()
        {
            var products = await Task.Run(ReadProducts).ConfigureAwait(true);
            if (gen != _productsGen)
                return false;
            ApplyProducts(products);
            return true;
        }
    }

    private static IReadOnlyList<CatalogProductTileVm> ReadProducts()
    {
        try
        {
            LocalProductRepository.Instance.EnsureSchema();
            return LocalProductRepository.Instance.LoadAllTiles();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Калькуляция: каталог не прочитан: {ex.Message}", "WARNING");
            return Array.Empty<CatalogProductTileVm>();
        }
    }

    private void ApplyProducts(IReadOnlyList<CatalogProductTileVm> products)
    {
        _products = products;
        _auditAll.Clear();
        foreach (var p in _products)
        {
            if (p.IsBundle)
                continue;
            _auditAll.Add(new AuditRow(p.Title, p.PurchasePrice, LocalCartService.ParsePrice(p.PriceLine), p.Quantity, p.Unit ?? "", p.Id));
        }
    }

    // ------------------------------------------------------------------ тексты

    private void ApplyTexts()
    {
        Title = Tr.T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya");
        TitleText.Text = Title;
        SubtitleText.Text = Tr.T("Помощник владельца: цена, себестоимость, проверка цен, безубыточность и акции",
            "Дүкөн ээсинин жардамчысы: баа, өздүк нарк, бааларды текшерүү, зыянсыздык жана акциялар",
            "Owner's helper: price, landed cost, price check, break-even and promotions",
            "İşletme sahibi yardımcısı: fiyat, maliyet, fiyat kontrolü, başabaş noktası ve kampanyalar",
            "Ega uchun yordamchi: narx, tannarx, narxlarni tekshirish, zararsizlik va aksiyalar");

        TabPriceButton.Content = Tr.T("Цена и наценка", "Баа жана үстөк", "Price & markup", "Fiyat ve kâr oranı", "Narx va ustama");
        TabBatchButton.Content = Tr.T("Себестоимость партии", "Партиянын өздүк наркы", "Batch landed cost", "Parti maliyeti", "Partiya tannarxi");
        TabAuditButton.Content = Tr.T("Проверка цен", "Бааларды текшерүү", "Price check", "Fiyat kontrolü", "Narxlarni tekshirish");
        TabBreakEvenButton.Content = Tr.T("Безубыточность и цель", "Зыянсыздык жана максат", "Break-even & goal", "Başabaş noktası ve hedef", "Zararsizlik va maqsad");
        TabPromoButton.Content = Tr.T("Скидка и акция", "Арзандатуу жана акция", "Discount & promo", "İndirim ve kampanya", "Chegirma va aksiya");

        // 1. Цена
        PriceInputsTitle.Text = Tr.T("Исходные данные", "Баштапкы маалымат", "Inputs", "Girdiler", "Boshlang'ich ma'lumotlar");
        ProductSearchLabel.Text = Tr.T("Товар (необязательно) — подставит закупку и текущую цену", "Товар (милдеттүү эмес) — сатып алуу баасын жана учурдагы бааны өзү коёт",
            "Product (optional) — fills in cost and current price", "Ürün (isteğe bağlı) — alış fiyatını ve mevcut fiyatı doldurur", "Mahsulot (ixtiyoriy) — xarid narxi va joriy narxni o'zi qo'yadi");
        ProductSearchBox.Watermark = Tr.T("Название или штрихкод…", "Аталышы же штрихкоду…", "Name or barcode…", "Ad veya barkod…", "Nomi yoki shtrix-kodi…");
        CostLabel.Text = Tr.T("Закупочная цена (себестоимость), сом", "Сатып алуу баасы (өздүк нарк), сом", "Purchase cost, som", "Alış fiyatı (maliyet), som", "Xarid narxi (tannarx), so'm");
        ModeLabel.Text = Tr.T("Как считать цену", "Бааны кантип эсептөө", "How to set the price", "Fiyat nasıl hesaplansın", "Narx qanday hisoblansin");
        ModeMarkupButton.Content = Tr.T("От наценки %", "Үстөктөн %", "From markup %", "Kâr oranına göre %", "Ustama % bo'yicha");
        ModeMarginButton.Content = Tr.T("От маржи %", "Маржадан %", "From margin %", "Marja göre %", "Marja % bo'yicha");
        ModePriceButton.Content = Tr.T("Проверить цену", "Бааны текшерүү", "Check price", "Fiyatı kontrol et", "Narxni tekshirish");
        UpdateModeUnit();
        TaxLabel.Text = Tr.T("Налог с выручки, %", "Түшүмдөн салык, %", "Tax on revenue, %", "Ciro vergisi, %", "Tushumdan soliq, %");
        TaxHint.Text = Tr.T(
            "Кыргызстан: единый налог для торговли — 0,5% при выручке до 50 млн сом в год (выше — 4% наличные / 2% безнал); налог с продаж — 1–2%; патент — 0%. Ставку уточните у бухгалтера.",
            "Кыргызстан: соода үчүн бирдиктүү салык — жылдык түшүм 50 млн сомго чейин болсо 0,5% (андан жогору — накталай 4% / накталай эмес 2%); сатуудан салык — 1–2%; патент — 0%. Ставканы бухгалтерден тактаңыз.",
            "Kyrgyzstan: single tax for retail — 0.5% on revenue up to 50 million som a year (above that, 4% cash / 2% cashless); sales tax 1–2%; patent 0%. Confirm the rate with your accountant.",
            "Kırgızistan: ticarette tek vergi — yıllık ciro 50 milyon soma kadarsa %0,5 (üzerinde nakit %4 / nakitsiz %2); satış vergisi %1–2; patent %0. Oranı muhasebecinize danışın.",
            "Qirg'iziston: savdo uchun yagona soliq — yillik tushum 50 mln so'mgacha bo'lsa 0,5% (undan yuqori — naqd 4% / naqdsiz 2%); savdo solig'i — 1–2%; patent — 0%. Stavkani buxgalterdan aniqlashtiring.");
        RoundLabel.Text = Tr.T("Округлять цену вверх до", "Бааны жогору карай тегеректөө", "Round the price up to", "Fiyatı yukarı yuvarla", "Narxni yuqoriga yaxlitlash");
        PriceResultTitle.Text = Tr.T("Результат", "Жыйынтык", "Result", "Sonuç", "Natija");
        ResPriceLabel.Text = Tr.T("Цена продажи", "Сатуу баасы", "Selling price", "Satış fiyatı", "Sotuv narxi");
        ResProfitLabel.Text = Tr.T("Прибыль с единицы", "Бирдиктен пайда", "Profit per unit", "Birim başına kâr", "Birlik boshiga foyda");
        ResTaxLabel.Text = Tr.T("Налог с единицы", "Бирдиктен салык", "Tax per unit", "Birim başına vergi", "Birlik boshiga soliq");
        ResMarkupLabel.Text = Tr.T("Наценка", "Үстөк", "Markup", "Kâr oranı", "Ustama");
        ResMarginLabel.Text = Tr.T("Маржа", "Маржа", "Margin", "Marj", "Marja");
        FormulaHint.Text = Tr.T(
            "Наценка = (цена − закупка) / закупка. Маржа = (цена − закупка) / цена. Наценка 30% — это маржа 23%, наценка 100% — маржа 50%.",
            "Үстөк = (баа − сатып алуу) / сатып алуу. Маржа = (баа − сатып алуу) / баа. 30% үстөк — 23% маржа, 100% үстөк — 50% маржа.",
            "Markup = (price − cost) / cost. Margin = (price − cost) / price. A 30% markup is a 23% margin; a 100% markup is a 50% margin.",
            "Kâr oranı = (fiyat − alış) / alış. Marj = (fiyat − alış) / fiyat. %30 kâr oranı %23 marja, %100 kâr oranı ise %50 marja denk gelir.",
            "Ustama = (narx − xarid) / xarid. Marja = (narx − xarid) / narx. 30% ustama — 23% marja, 100% ustama — 50% marja.");

        // 2026-11-19: пример и история расчётов цены
        ExampleTitle.Text = Tr.T("Пример", "Мисал", "Example", "Örnek", "Misol");
        ExampleText.Text = Tr.T("Закупка 100 сом и наценка 30% дают цену 130 сом и прибыль 30 сом с единицы. Введите свою закупку слева — результат появится здесь сразу.",
            "Сатып алуу 100 сом жана 30% үстөк — баасы 130 сом, бирдиктен пайда 30 сом. Сол жакка өзүңүздүн сатып алуу бааңызды киргизиңиз — жыйынтык ушул жерде дароо чыгат.",
            "A cost of 100 som with a 30% markup gives a price of 130 som and 30 som profit per unit. Enter your own cost on the left — the result appears here at once.",
            "100 som alış ve %30 kâr oranı: fiyat 130 som, birim başına kâr 30 som. Solda kendi alış fiyatınızı girin — sonuç hemen burada görünür.",
            "100 so'm xarid va 30% ustama — narx 130 so'm, birlik boshiga foyda 30 so'm. Chapga o'z xarid narxingizni kiriting — natija shu yerda darhol chiqadi.");
        ExampleButton.Content = Tr.T("Подставить пример", "Мисалды коюу", "Use the example", "Örneği kullan", "Misolni qo'yish");
        RenderHistory();

        // 2. Партия
        ExtraCostsLabel.Text = Tr.T("Доп. расходы на партию (доставка, таможня), сом", "Партияга кошумча чыгым (жеткирүү, бажы), сом",
            "Extra costs for the batch (delivery, customs), som", "Parti ek masrafları (nakliye, gümrük), som", "Partiya uchun qo'shimcha xarajatlar (yetkazib berish, bojxona), so'm");
        // 2026-10-21 (пакет 1, п. 111): «Курс валюты закупки (1 — если в сомах)» — коротко, а пояснение с примером под полем.
        RateLabel.Text = Tr.T("Курс валюты к сому", "Валютанын сомго курсу", "Currency rate to som", "Kurun soma oranı", "Valyutaning so'mga kursi");
        RateHint.Text = Tr.T("Цены в сомах — оставьте 1. В долларах — впишите курс, например 87,5.",
            "Баалар сом менен болсо — 1 калтырыңыз. Доллар менен болсо — курсту жазыңыз, мисалы 87,5.",
            "Prices in som — leave 1. In dollars — enter the rate, e.g. 87.5.",
            "Fiyatlar somsa 1 bırakın. Dolarsa kuru yazın, örneğin 87,5.",
            "Narxlar so'mda bo'lsa — 1 qoldiring. Dollarda bo'lsa — kursni yozing, masalan 87,5.");
        // 2026-10-21 (пакет 1, п. 74): пустая таблица без подсказки, что делать.
        BatchHint.Text = Tr.T(
            "Впишите товары накладной: название, количество и цену закупки (нажмите на ячейку таблицы). Доставку и другие расходы программа разделит между строками и покажет себестоимость единицы и цену продажи.",
            "Накладнойдун товарларын жазыңыз: аты, саны жана сатып алуу баасы (таблицанын уячасын басыңыз). Жеткирүү жана башка чыгымдарды программа саптарга бөлүштүрүп, бирдиктин өздүк наркын жана сатуу баасын көрсөтөт.",
            "Enter the items of the delivery note: name, quantity and purchase price (click a table cell). The app splits delivery and other costs between the rows and shows the landed unit cost and selling price.",
            "İrsaliyedeki ürünleri girin: ad, miktar ve alış fiyatı (tablo hücresine tıklayın). Program nakliye ve diğer masrafları satırlara dağıtır, birim maliyeti ve satış fiyatını gösterir.",
            "Nakladnoydagi mahsulotlarni yozing: nomi, soni va xarid narxi (jadval katagini bosing). Dastur yetkazib berish va boshqa xarajatlarni qatorlarga taqsimlab, birlik tannarxi va sotuv narxini ko'rsatadi.");
        BatchMarkupLabel.Text = Tr.T("Наценка для цены продажи, %", "Сатуу баасы үчүн үстөк, %", "Markup for the selling price, %", "Satış fiyatı için kâr oranı, %", "Sotuv narxi uchun ustama, %");
        SplitLabel.Text = Tr.T("Расходы распределить", "Чыгымды бөлүштүрүү", "Split costs by", "Masrafları dağıt", "Xarajatlarni taqsimlash");
        SplitSumButton.Content = Tr.T("по сумме", "сумма боюнча", "amount", "tutara göre", "summa bo'yicha");
        SplitQtyButton.Content = Tr.T("по количеству", "саны боюнча", "quantity", "miktara göre", "miqdor bo'yicha");
        SplitWeightButton.Content = Tr.T("по весу", "салмагы боюнча", "weight", "ağırlığa göre", "og'irlik bo'yicha");
        var batchHeaders = new[]
        {
            Tr.T("Товар", "Товар", "Item", "Ürün", "Mahsulot"),
            Tr.T("Кол-во", "Саны", "Qty", "Miktar", "Soni"),
            Tr.T("Цена закупки", "Сатып алуу баасы", "Unit cost", "Alış fiyatı", "Xarid narxi"),
            Tr.T("Вес, кг", "Салмагы, кг", "Weight, kg", "Ağırlık, kg", "Og'irlik, kg"),
            Tr.T("Доля расходов", "Чыгымдын үлүшү", "Cost share", "Masraf payı", "Xarajat ulushi"),
            Tr.T("Себестоимость ед.", "Бирдиктин өздүк наркы", "Landed unit cost", "Birim maliyet", "Birlik tannarxi"),
            Tr.T("Цена продажи", "Сатуу баасы", "Selling price", "Satış fiyatı", "Sotuv narxi"),
        };
        for (var i = 0; i < batchHeaders.Length && i < BatchGrid.Columns.Count; i++)
            BatchGrid.Columns[i].Header = batchHeaders[i];
        AddRowButton.Content = Tr.T("+ Строка", "+ Сап", "+ Row", "+ Satır", "+ Qator");
        RemoveRowButton.Content = Tr.T("Удалить выбранную строку", "Тандалган сапты өчүрүү", "Delete selected row", "Seçili satırı sil", "Tanlangan qatorni o'chirish");

        // 3. Проверка цен
        StockCostLabel.Text = Tr.T("Склад по закупке", "Кампа сатып алуу баасы боюнча", "Stock at cost", "Stok değeri (alış)", "Ombor (xarid narxida)");
        StockRetailLabel.Text = Tr.T("Склад по цене продажи", "Кампа сатуу баасы боюнча", "Stock at retail", "Stok değeri (satış)", "Ombor (sotuv narxida)");
        StockProfitLabel.Text = Tr.T("Будущая прибыль склада", "Кампанын келечектеги пайдасы", "Potential profit", "Stoktan beklenen kâr", "Ombordan kutilayotgan foyda");
        StockMarginLabel.Text = Tr.T("Средняя маржа склада", "Кампанын орточо маржасы", "Average stock margin", "Ortalama stok marjı", "Omborning o'rtacha marjasi");
        ThresholdLabel.Text = Tr.T("Порог маржи, %", "Маржанын чеги, %", "Margin threshold, %", "Marj eşiği, %", "Marja chegarasi, %");
        AuditSearchBox.Watermark = Tr.T("Поиск товара…", "Товар издөө…", "Search product…", "Ürün ara…", "Mahsulot qidirish…");
        UpdateAuditStamp();
        var auditHeaders = new[]
        {
            Tr.T("Товар", "Товар", "Item", "Ürün", "Mahsulot"),
            Tr.T("Закупка", "Сатып алуу", "Cost", "Alış", "Xarid"),
            Tr.T("Цена", "Баа", "Price", "Fiyat", "Narx"),
            Tr.T("Наценка", "Үстөк", "Markup", "Kâr oranı", "Ustama"),
            Tr.T("Маржа", "Маржа", "Margin", "Marj", "Marja"),
            Tr.T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq"),
            Tr.T("Прибыль остатка", "Калдыктын пайдасы", "Stock profit", "Stok kârı", "Qoldiqdan foyda"),
            Tr.T("Внимание", "Көңүл буруңуз", "Warning", "Dikkat", "Diqqat"),
        };
        for (var i = 0; i < auditHeaders.Length && i < AuditGrid.Columns.Count; i++)
            AuditGrid.Columns[i].Header = auditHeaders[i];

        // 4. Безубыточность
        // 2026-10-21 (пакет 1, п. 111): поля — тремя группами: расходы, продажи, цель.
        CostsTitle.Text = Tr.T("Расходы в месяц", "Айлык чыгымдар", "Monthly costs", "Aylık giderler", "Oylik xarajatlar");
        SalesFiguresTitle.Text = Tr.T("Продажи", "Сатуулар", "Sales", "Satışlar", "Sotuvlar");
        GoalTitle.Text = Tr.T("Цель", "Максат", "Goal", "Hedef", "Maqsad");
        RentLabel.Text = Tr.T("Аренда, сом", "Ижара, сом", "Rent, som", "Kira, som", "Ijara, so'm");
        SalaryCostLabel.Text = Tr.T("Зарплата, сом", "Эмгек акы, сом", "Salaries, som", "Maaşlar, som", "Ish haqi, so'm");
        UtilitiesLabel.Text = Tr.T("Коммунальные, интернет, сом", "Коммуналдык, интернет, сом", "Utilities, internet, som", "Faturalar, internet, som", "Kommunal xizmatlar, internet, so'm");
        OtherCostsLabel.Text = Tr.T("Прочее (патент, налоги, реклама), сом", "Башка (патент, салыктар, жарнама), сом", "Other (patent, taxes, ads), som", "Diğer (patent, vergi, reklam), som", "Boshqa (patent, soliq, reklama), so'm");
        AvgMarginLabel.Text = Tr.T("Средняя маржа, %", "Орточо маржа, %", "Average margin, %", "Ortalama marj, %", "O'rtacha marja, %");
        BeTaxLabel.Text = Tr.T("Налог с выручки, %", "Түшүмдөн салык, %", "Tax on revenue, %", "Ciro vergisi, %", "Tushumdan soliq, %");
        AvgCheckLabel.Text = Tr.T("Средний чек, сом", "Орточо чек, сом", "Average receipt, som", "Ortalama fiş, som", "O'rtacha chek, so'm");
        WorkDaysLabel.Text = Tr.T("Рабочих дней в месяце", "Айдагы жумуш күндөрү", "Working days per month", "Aydaki iş günü sayısı", "Oydagi ish kunlari");
        GoalLabel.Text = Tr.T("Желаемая чистая прибыль в месяц, сом", "Айына каалаган таза пайда, сом", "Target net profit per month, som", "Hedef aylık net kâr, som", "Oyiga istalgan sof foyda, so'm");
        FillFromSalesButton.Content = Tr.T("Взять маржу и средний чек из продаж за 30 дней", "Маржа менен орточо чекти 30 күндүк сатуудан алуу",
            "Take margin and average receipt from the last 30 days", "Marjı ve ortalama fişi son 30 günün satışlarından al", "Marja va o'rtacha chekni oxirgi 30 kunlik sotuvdan olish");
        BeResultTitle.Text = Tr.T("Результат", "Жыйынтык", "Result", "Sonuç", "Natija");
        BeMonthLabel.Text = Tr.T("Выручка без убытка в месяц", "Зыянсыздык үчүн айлык түшүм", "Monthly break-even revenue", "Aylık başabaş cirosu", "Zarar ko'rmaslik uchun oylik tushum");
        GoalMonthLabel.Text = Tr.T("Выручка для желаемой прибыли", "Каалаган пайда үчүн түшүм", "Revenue for the target profit", "Hedef kâr için ciro", "Istalgan foyda uchun tushum");
        FactLabel.Text = Tr.T("Этот месяц по факту", "Бул ай иш жүзүндө", "This month so far", "Bu ay şu ana kadar", "Shu oy (haqiqatda)");
        BeFormulaHint.Text = Tr.T(
            "Без убытка = расходы / (маржа − налог). Пример: расходы 100 000, маржа 25%, налог 0,5% → 408 163 сом выручки в месяц.",
            "Зыянсыз = чыгымдар / (маржа − салык). Мисал: чыгым 100 000, маржа 25%, салык 0,5% → айына 408 163 сом түшүм.",
            "Break-even = costs / (margin − tax). Example: costs 100,000, margin 25%, tax 0.5% → 408,163 som of revenue per month.",
            "Başabaş = giderler / (marj − vergi). Örnek: gider 100.000, marj %25, vergi %0,5 → ayda 408.163 som ciro.",
            "Zararsizlik = xarajatlar / (marja − soliq). Misol: xarajatlar 100 000, marja 25%, soliq 0,5% → oyiga 408 163 so'm tushum.");

        // 5. Акция
        PromoTitle.Text = Tr.T("Скидка на товар", "Товарга арзандатуу", "Product discount", "Ürün indirimi", "Mahsulotga chegirma");
        PromoMarginLabel.Text = Tr.T("Маржа товара сейчас, %", "Товардын азыркы маржасы, %", "Current product margin, %", "Mevcut ürün marjı, %", "Mahsulotning hozirgi marjasi, %");
        PromoDiscountLabel.Text = Tr.T("Скидка, %", "Арзандатуу, %", "Discount, %", "İndirim, %", "Chegirma, %");
        PromoHint.Text = Tr.T("Маржу товара видно на вкладке «Проверка цен».", "Товардын маржасы «Бааларды текшерүү» өтмөгүндө көрүнөт.",
            "The product margin is shown on the “Price check” tab.", "Ürün marjı «Fiyat kontrolü» sekmesinde görünür.", "Mahsulot marjasi «Narxlarni tekshirish» bo'limida ko'rinadi.");
        PromoResultTitle.Text = Tr.T("Что это значит", "Бул эмнени билдирет", "What it means", "Ne anlama gelir", "Bu nimani anglatadi");
        PromoVolumeLabel.Text = Tr.T("Чтобы заработать столько же, продавайте больше в", "Ошончо пайда табуу үчүн сатууну канча эсе көбөйтүү керек",
            "Sales needed to earn the same", "Aynı kârı elde etmek için gereken satış artışı", "Xuddi shuncha topish uchun necha barobar ko'p sotish kerak");
        PromoNewMarginLabel.Text = Tr.T("Маржа со скидкой", "Арзандатуудан кийинки маржа", "Margin after discount", "İndirimli marj", "Chegirma bilan marja");

        BuildAuditFilters();
    }

    private void BuildChips()
    {
        TaxChips.Children.Clear();
        foreach (var rate in TaxPresets)
        {
            var chip = new Button { Content = rate.ToString("0.#", UiNumber) + "%", Tag = rate, Classes = { "chip" } };
            chip.Click += (_, _) =>
            {
                // 2026-10-21 (пакет 1, п. 111): «0,5», а не «0.5» — запятая, как во всей программе.
                TaxBox.Text = rate.ToString("0.##", UiNumber);
                BeTaxBox.Text = TaxBox.Text;
            };
            TaxChips.Children.Add(chip);
        }
        SyncTaxChips();

        RoundChips.Children.Clear();
        foreach (var step in RoundSteps)
        {
            var chip = new Button
            {
                Content = step == 0 ? Tr.T("без округления", "тегеректөөсүз", "no rounding", "yuvarlama yok", "yaxlitlashsiz") : $"{step:0} {Som()}",
                Tag = step,
                Classes = { "chip" },
            };
            chip.Classes.Set("active", Math.Abs(step - _roundStep) < 0.001);
            chip.Click += (_, _) =>
            {
                _roundStep = step;
                foreach (var c in RoundChips.Children.OfType<Button>())
                    c.Classes.Set("active", ReferenceEquals(c, chip));
                RecalcPrice();
            };
            RoundChips.Children.Add(chip);
        }
    }

    /// <summary>2026-12-23 (аудит владельца №5, п. 1): узкое окно — фильтры «Проверки цен» строкой над порогом, поиском и «Обновить» (иначе фильтрам оставалось 14 px).</summary>
    private void AuditToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // 2026-12-24 (аудит №8, проверка OwnerSectionsSmallScreens 1280×1024): при ширине панели 1100–1250 фильтры, порог, поиск, «Обновить» и «данные на 06:20»
        // в одну строку не помещались — обрезалась подпись времени. Отдельной строкой фильтры встают уже до 1260 px.
        var narrow = e.NewSize.Width < 1260;
        Grid.SetColumnSpan(AuditFilters, narrow ? 5 : 1);
        AuditFilters.Margin = narrow ? new Thickness(0, 0, 0, 8) : default;
        foreach (var c in AuditToolbar.Children.OfType<Control>().Where(c => !ReferenceEquals(c, AuditFilters)))
        {
            Grid.SetRow(c, narrow ? 1 : 0);
        }
    }

    private void BuildAuditFilters()
    {
        AuditFilters.Children.Clear();
        void Add(string key, string text)
        {
            var chip = new Button { Content = text, Tag = key, Classes = { "chip" } };
            chip.Classes.Set("active", key == _auditFilter);
            chip.Click += (_, _) =>
            {
                _auditFilter = key;
                foreach (var c in AuditFilters.Children.OfType<Button>())
                    c.Classes.Set("active", ReferenceEquals(c, chip));
                RecalcAudit();
            };
            AuditFilters.Children.Add(chip);
        }

        Add("all", Tr.T("Все", "Баары", "All", "Tümü", "Hammasi"));
        Add("loss", Tr.T("В убыток или в ноль", "Зыяндуу же пайдасыз", "At or below cost", "Zararına veya sıfır kârla", "Zarar yoki foydasiz"));
        Add("low", Tr.T("Маржа ниже порога", "Маржа чектен төмөн", "Margin below threshold", "Marj eşiğin altında", "Marja chegaradan past"));
        Add("nocost", Tr.T("Без закупочной цены", "Сатып алуу баасы жок", "No cost price", "Alış fiyatı yok", "Xarid narxi yo'q"));
        Add("negative", Tr.T("Минус на складе", "Кампада минус", "Negative stock", "Eksi stok", "Omborda manfiy qoldiq"));
    }

    // ------------------------------------------------------------------ вкладки

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tab })
            return;
        _tab = tab;
        foreach (var b in new[] { TabPriceButton, TabBatchButton, TabAuditButton, TabBreakEvenButton, TabPromoButton })
            b.Classes.Set("active", ReferenceEquals(b, sender));
        PricePage.IsVisible = tab == "price";
        BatchPage.IsVisible = tab == "batch";
        AuditPage.IsVisible = tab == "audit";
        BreakEvenPage.IsVisible = tab == "breakeven";
        PromoPage.IsVisible = tab == "promo";

        if (tab == "audit")
            RecalcAudit();
        if (tab == "breakeven" && !_salesLoaded)
            _ = FillFromSalesAsync();
    }

    private void RecalcAll()
    {
        RecalcPrice();
        RecalcBatch();
        RecalcAudit();
        RecalcBreakEven();
        RecalcPromo();
    }

    // ------------------------------------------------------------------ 1. цена и наценка

    private void ProductSearch_TextChanged(object? sender, TextChangedEventArgs e)
    {
        var q = (ProductSearchBox.Text ?? "").Trim();
        if (q.Length < 2)
        {
            ProductMatches.IsVisible = false;
            return;
        }

        var matches = _products
            .Where(p => SearchMatch.Matches(q, p.Title, p.Barcode, p.Article)) // 2026-10-29: единый поиск (слова в любом порядке, раскладка)
            .Take(8)
            .ToList();
        ProductMatches.ItemsSource = matches.Select(p => new ProductChoice(p)).ToList();
        ProductMatches.IsVisible = matches.Count > 0;
    }

    private void ProductMatches_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProductMatches.SelectedItem is not ProductChoice choice)
            return;

        var p = choice.Product;
        _currentPrice = LocalCartService.ParsePrice(p.PriceLine);
        // 2026-10-21 (пакет 1, п. 111): «38,5», а не «38.5».
        CostBox.Text = p.PurchasePrice.ToString("0.##", UiNumber);
        SelectedProductText.Text = Tr.T($"Выбран: {p.Title}", $"Тандалды: {p.Title}", $"Selected: {p.Title}", $"Seçilen: {p.Title}", $"Tanlandi: {p.Title}");
        SelectedProductText.IsVisible = true;
        ProductMatches.IsVisible = false;
        ProductMatches.SelectedItem = null;
        RecalcPrice();
    }

    private void Mode_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode } || mode == _mode)
            return;
        _mode = mode;
        foreach (var b in new[] { ModeMarkupButton, ModeMarginButton, ModePriceButton })
            b.Classes.Set("active", ReferenceEquals(b, sender));
        ModeValueBox.Text = mode switch
        {
            "margin" => "25",
            "price" => _currentPrice is > 0 ? _currentPrice.Value.ToString("0.##", UiNumber) : "0",
            _ => "30",
        };
        UpdateModeUnit();
        RecalcPrice();
    }

    // 2026-10-21 (пакет 1, п. 111): «30» без «%» — знак внутри поля: «%» у наценки и маржи, «сом» у проверки цены.
    private void UpdateModeUnit() =>
        ModeValueBox.InnerRightContent = new TextBlock { Classes = { "unit" }, Text = _mode == "price" ? Som() : "%" };

    // 2026-10-21 (пакет 1, п. 111): в поле налога 0, а ни один чип не выбран — выбранным становится чип с этой ставкой.
    private void SyncTaxChips()
    {
        var tax = Num(TaxBox.Text);
        foreach (var chip in TaxChips.Children.OfType<Button>())
            chip.Classes.Set("active", chip.Tag is double rate && Math.Abs(rate - tax) < 0.001);
    }

    private void PriceInputs_Changed(object? sender, TextChangedEventArgs e) => RecalcPrice();

    private void RecalcPrice()
    {
        if (!_ready)
            return;

        // 2026-12-24 (независимый аудит владельца №10, п. 7): цена, наценка, налог и прибыль — decimal (деньги), а не double
        var cost = NumM(CostBox.Text);
        var value = NumM(ModeValueBox.Text);
        var tax = NumM(TaxBox.Text) / 100;
        SyncTaxChips();
        ResWarning.IsVisible = false;
        ExampleBox.IsVisible = cost <= 0; // 2026-11-19: пока закупка не введена — пример вместо пустой зоны
        _lastCalc = null;

        decimal price;
        decimal exact;
        switch (_mode)
        {
            case "margin":
            {
                // Маржа — доля прибыли в цене: цена = закупка / (1 − маржа). Налог, как и в режиме
                // наценки, вычитается из прибыли, а не прибавляется к цене — иначе введённые 25%
                // превращались в показанные 26% (было до 2026-09-26).
                var denominator = 1 - value / 100;
                if (denominator <= 0)
                {
                    ShowPriceWarning(Tr.T("Маржа не может быть 100% и больше.", "Маржа 100% же андан көп боло албайт.",
                        "Margin cannot be 100% or more.", "Marj %100 veya daha fazla olamaz.", "Marja 100% yoki undan ko'p bo'la olmaydi."));
                    ClearPriceResults();
                    return;
                }

                exact = cost / denominator;
                break;
            }
            case "price":
                exact = value;
                break;
            default:
                exact = cost * (1 + value / 100);
                break;
        }

        price = _mode == "price" ? exact : RoundUp(exact);
        var rounded = Math.Abs(price - Math.Round(exact, 2, MidpointRounding.AwayFromZero)) >= 0.005m; // 2026-12-24 (аудит владельца №12, п. 4): как касса — от нуля
        ResExactPriceText.IsVisible = rounded;
        if (rounded)
            ResExactPriceText.Text = Tr.T($"без округления {Money(exact)}", $"тегеректөөсүз {Money(exact)}", $"before rounding {Money(exact)}",
                $"yuvarlamadan önce {Money(exact)}", $"yaxlitlashsiz {Money(exact)}");

        var taxPerUnit = price * tax;
        var profit = price - cost - taxPerUnit;
        // 2026-10-22 (аудит 1.17.59, П-З): пустой ввод (цена 0) — не жёлтая плашка с «0 сом», а нейтральная карточка с прочерком.
        var hasPrice = price > 0;
        ResMainCard.Classes.Set("main", hasPrice);
        ResPriceValue.Text = hasPrice ? Money(price) : "—";
        ResProfitValue.Text = Money(profit);
        ResTaxValue.Text = Money(taxPerUnit);
        ResMarkupValue.Text = cost > 0 ? Percent((double)((price - cost) / cost * 100)) : "—";
        ResMarginValue.Text = price > 0 ? Percent((double)((price - cost) / price * 100)) : "—";
        if (cost > 0 && price > 0)
            _lastCalc = (cost, price, (double)((price - cost) / cost * 100));

        if (price > 0 && profit <= 0)
            ShowPriceWarning(Tr.T("Цена не покрывает закупку и налог — каждая продажа в убыток.", "Баа сатып алуу баасын жана салыкты жаппайт — ар бир сатуу зыян алып келет.",
                "The price does not cover cost and tax — every sale loses money.", "Fiyat, alış maliyetini ve vergiyi karşılamıyor — her satış zarar getirir.", "Narx xarid va soliqni qoplamaydi — har bir sotuv zarar keltiradi."));

        if (_currentPrice is > 0 && _mode != "price")
        {
            var cp = OwnerJsonMoney.FromDouble(_currentPrice.Value);
            var currentProfit = cp - cost - cp * tax;
            CurrentPriceText.Text = Tr.T(
                $"Сейчас в каталоге: {Money(cp)} — наценка {PercentOrDash(cost, cp)}, прибыль с единицы {Money(currentProfit)}",
                $"Азыр каталогдо: {Money(cp)} — үстөк {PercentOrDash(cost, cp)}, бирдиктен пайда {Money(currentProfit)}",
                $"Current catalog price: {Money(cp)} — markup {PercentOrDash(cost, cp)}, profit per unit {Money(currentProfit)}",
                $"Katalogda şu an: {Money(cp)} — kâr oranı {PercentOrDash(cost, cp)}, birim kâr {Money(currentProfit)}",
                $"Hozir katalogda: {Money(cp)} — ustama {PercentOrDash(cost, cp)}, birlik boshiga foyda {Money(currentProfit)}");
            CurrentPriceBox.IsVisible = true;
        }
        else
        {
            CurrentPriceBox.IsVisible = false;
        }
    }

    // 2026-11-19: последние расчёты цены (пока открыта программа; в общий список попадает расчёт, когда поле ввода закончили править).
    private static readonly List<(decimal Cost, decimal Price, double Markup)> PriceHistory = new();
    private (decimal Cost, decimal Price, double Markup)? _lastCalc;

    private void CommitHistory()
    {
        if (_lastCalc is not { } c)
            return;
        if (PriceHistory.Count > 0 && Math.Abs(PriceHistory[0].Cost - c.Cost) < 0.005m && Math.Abs(PriceHistory[0].Price - c.Price) < 0.005m)
            return;
        PriceHistory.Insert(0, c);
        if (PriceHistory.Count > 5)
            PriceHistory.RemoveRange(5, PriceHistory.Count - 5);
        RenderHistory();
    }

    private void RenderHistory()
    {
        HistoryTitle.Text = Tr.T("Последние расчёты", "Акыркы эсептөөлөр", "Recent calculations", "Son hesaplamalar", "So'nggi hisob-kitoblar");
        HistoryList.Children.Clear();
        foreach (var h in PriceHistory)
        {
            var line = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall") // 2026-12-24 (аудит владельца №12, п. 7): токен шкалы вместо 13,5 (шага 13,5 нет — ближайший 13)
            {
                Text = Tr.T($"Закупка {Money(h.Cost)} → цена {Money(h.Price)} (наценка {Percent(h.Markup)})", $"Сатып алуу {Money(h.Cost)} → баа {Money(h.Price)} (үстөк {Percent(h.Markup)})",
                    $"Cost {Money(h.Cost)} → price {Money(h.Price)} (markup {Percent(h.Markup)})", $"Alış {Money(h.Cost)} → fiyat {Money(h.Price)} (kâr oranı {Percent(h.Markup)})",
                    $"Xarid {Money(h.Cost)} → narx {Money(h.Price)} (ustama {Percent(h.Markup)})"),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            };
            line.Bind(TextBlock.ForegroundProperty, line.GetResourceObservable("BrushText"));
            HistoryList.Children.Add(line);
        }
        HistoryBox.IsVisible = PriceHistory.Count > 0;
    }

    private void Example_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-11-19: пример «закупка 100 сом, наценка 30 %» — подставляется в поля, результат считается сразу.
        Mode_Click(ModeMarkupButton, new RoutedEventArgs());
        CostBox.Text = "100";
        ModeValueBox.Text = "30";
        RecalcPrice();
        CommitHistory();
    }

    private void ShowPriceWarning(string text)
    {
        ResWarning.Text = text;
        ResWarning.IsVisible = true;
    }

    private void ClearPriceResults()
    {
        ResMainCard.Classes.Set("main", false);
        foreach (var t in new[] { ResPriceValue, ResProfitValue, ResTaxValue, ResMarkupValue, ResMarginValue })
            t.Text = "—";
        ResExactPriceText.IsVisible = false;
    }

    private decimal RoundUp(decimal price) =>
        // 2026-12-24 (аудит владельца №12, п. 4): без шага — до копеек «от нуля», как касса и MoneyText (было «к чётному»: x,xx5 → вниз)
        _roundStep > 0 ? Math.Ceiling(Math.Round(price, 6) / (decimal)_roundStep) * (decimal)_roundStep : Math.Round(price, 2, MidpointRounding.AwayFromZero);

    private static string PercentOrDash(decimal cost, decimal price) =>
        cost > 0 ? Percent((double)((price - cost) / cost * 100)) : "—";

    // ------------------------------------------------------------------ 2. себестоимость партии

    private void Batch_Changed(object? sender, TextChangedEventArgs e) => RecalcBatch();

    private void BatchGrid_CellEditEnded(object? sender, DataGridCellEditEndedEventArgs e) => RecalcBatch();

    private void Split_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string split })
            return;
        _split = split;
        foreach (var b in new[] { SplitSumButton, SplitQtyButton, SplitWeightButton })
            b.Classes.Set("active", ReferenceEquals(b, sender));
        RecalcBatch();
    }

    private void AddBatchRow_Click(object? sender, RoutedEventArgs e)
    {
        _batchRows.Add(new BatchRow());
        BatchGrid.ScrollIntoView(_batchRows[^1], null);
    }

    private void RemoveBatchRow_Click(object? sender, RoutedEventArgs e)
    {
        if (BatchGrid.SelectedItem is BatchRow row)
            _batchRows.Remove(row);
        else if (_batchRows.Count > 0)
            _batchRows.RemoveAt(_batchRows.Count - 1);
        RecalcBatch();
    }

    private void RecalcBatch()
    {
        if (!_ready)
            return;

        // 2026-12-24 (аудит №10, п. 7): себестоимость партии — decimal
        var extra = NumM(ExtraCostsBox.Text);
        var rate = NumM(RateBox.Text);
        if (rate <= 0)
            rate = 1;
        var markup = NumM(BatchMarkupBox.Text) / 100;

        var rows = _batchRows.Where(r => NumM(r.QuantityText) > 0).ToList();
        decimal Basis(BatchRow r) => _split switch
        {
            "qty" => NumM(r.QuantityText),
            "weight" => NumM(r.WeightText) * NumM(r.QuantityText),
            _ => NumM(r.QuantityText) * NumM(r.PriceText) * rate,
        };
        var totalBasis = rows.Sum(Basis);
        var totalPurchase = rows.Sum(r => NumM(r.QuantityText) * NumM(r.PriceText) * rate);

        foreach (var r in _batchRows)
        {
            var qty = NumM(r.QuantityText);
            if (qty <= 0)
            {
                r.SetResults("", "", "");
                continue;
            }

            var share = totalBasis > 0 ? extra * Basis(r) / totalBasis : 0m;
            var unitCost = (NumM(r.PriceText) * rate * qty + share) / qty;
            // Math.Round до 6 знаков — как в RoundUp: 70 × 1,1 в double = 77,00000000000001, и без
            // этого округление вверх давало 78 вместо 77.
            var suggested = _roundStep > 0
                ? Math.Ceiling(Math.Round(unitCost * (1 + markup), 6) / (decimal)_roundStep) * (decimal)_roundStep
                : unitCost * (1 + markup);
            r.SetResults(Money(share), Money(unitCost), Money(suggested));
        }

        var noWeight = _split == "weight" && rows.Any(r => NumM(r.WeightText) <= 0);
        BatchTotalsText.Text = Tr.T(
            $"Закупка: {Money(totalPurchase)}  ·  расходы: {Money(extra)}  ·  себестоимость партии: {Money(totalPurchase + extra)}",
            $"Сатып алуу: {Money(totalPurchase)}  ·  чыгым: {Money(extra)}  ·  партиянын өздүк наркы: {Money(totalPurchase + extra)}",
            $"Purchase: {Money(totalPurchase)}  ·  extra: {Money(extra)}  ·  batch cost: {Money(totalPurchase + extra)}",
            $"Alış: {Money(totalPurchase)}  ·  masraf: {Money(extra)}  ·  parti maliyeti: {Money(totalPurchase + extra)}",
            $"Xarid: {Money(totalPurchase)}  ·  xarajat: {Money(extra)}  ·  partiya tannarxi: {Money(totalPurchase + extra)}")
            + (noWeight ? Tr.T("  ·  укажите вес у всех строк", "  ·  бардык саптарга салмакты жазыңыз", "  ·  enter the weight for all rows",
                "  ·  tüm satırlara ağırlık girin", "  ·  barcha qatorlarga og'irlikni kiriting") : "");
    }

    // ------------------------------------------------------------------ 3. проверка цен

    private void Audit_Changed(object? sender, TextChangedEventArgs e) => RecalcAudit();

    private void RecalcAudit()
    {
        if (!_ready)
            return;

        var threshold = Num(ThresholdBox.Text);
        var q = (AuditSearchBox.Text ?? "").Trim();

        // Прибыль и маржа — только по товарам с закупочной ценой: у товара без закупки вся цена
        // попадала в прибыль, будто товар достался даром.
        // 2026-12-24 (аудит №10, п. 7): стоимость склада — сумма в decimal (цены строк из каталога остаются double)
        decimal stockCost = 0, stockRetail = 0, costedRetail = 0;
        foreach (var r in _auditAll)
        {
            r.Evaluate(threshold);
            if (r.Stock > 0)
            {
                var stock = OwnerJsonMoney.FromDouble(r.Stock);
                stockCost += OwnerJsonMoney.FromDouble(r.Cost) * stock;
                stockRetail += OwnerJsonMoney.FromDouble(r.Price) * stock;
                if (r.Cost > 0)
                    costedRetail += OwnerJsonMoney.FromDouble(r.Price) * stock;
            }
        }

        StockCostValue.Text = Money(stockCost);
        StockRetailValue.Text = Money(stockRetail);
        StockProfitValue.Text = Money(costedRetail - stockCost);
        StockMarginValue.Text = costedRetail > 0 ? Percent((double)((costedRetail - stockCost) / costedRetail * 100)) : "—";

        IEnumerable<AuditRow> rows = _auditAll;
        rows = _auditFilter switch
        {
            "loss" => rows.Where(r => r.Cost > 0 && r.Price <= r.Cost),
            "low" => rows.Where(r => r.Cost > 0 && r.Price > r.Cost && r.Margin < threshold),
            "nocost" => rows.Where(r => r.Cost <= 0),
            "negative" => rows.Where(r => r.Stock < 0),
            _ => rows,
        };
        if (q.Length > 0)
            rows = rows.Where(r => SearchMatch.Matches(q, r.Name)); // 2026-10-29: единый поиск

        AuditGrid.ItemsSource = rows.OrderBy(r => r.SortKey).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ 4. безубыточность

    private void BreakEven_Changed(object? sender, TextChangedEventArgs e) => RecalcBreakEven();

    private void FillFromSales_Click(object? sender, RoutedEventArgs e) => _ = FillFromSalesAsync();

    /// <summary>Маржа и средний чек — за последние 30 дней, факт — с 1-го числа (отчёт сервера, как в сводке).</summary>
    private async Task FillFromSalesAsync()
    {
        _salesLoaded = true;
        FillFromSalesButton.IsEnabled = false;
        FillFromSalesHint.Text = Tr.T("Загрузка продаж…", "Сатуулар жүктөлүүдө…", "Loading sales…", "Satışlar yükleniyor…", "Sotuvlar yuklanmoqda…");
        try
        {
            // 2026-12-24 (независимый аудит владельца №14, Б-4): «сегодня» по часам сервера (ServerClock), как «Финансы» и «Сводка», а не по часам ПК
            var today = ServerClock.Today;
            // 2026-10-06, ТЗ ч.12, п. 3.7: оба периода — одним запросом итогов (summary); нет его — два отчёта, как раньше.
            var monthStart = new DateTime(today.Year, today.Month, 1);
            JsonElement c30 = default, cm = default;
            if (await App.SalesApi.MarketSummaryCardsAsync(new[] { (today.AddDays(-29), today), (monthStart, today) }).ConfigureAwait(true) is { Count: 2 } cards)
            {
                c30 = cards[0];
                cm = cards[1];
            }
            else
            {
                var last30 = await App.SalesApi.MarketSalesReportAsync(today.AddDays(-29), today).ConfigureAwait(true);
                var month = await App.SalesApi.MarketSalesReportAsync(monthStart, today).ConfigureAwait(true);
                if (last30.ValueKind == JsonValueKind.Object && last30.TryGetProperty("cards", out var l30))
                    c30 = l30;
                if (month.ValueKind == JsonValueKind.Object && month.TryGetProperty("cards", out var lm))
                    cm = lm;
            }

            // 2026-10-31 (стресс-тест 1.17.68, п. 9): сервер ответил пусто/ошибкой — раньше молча оставались нули; теперь «Нет связи» (кнопка «Заполнить» — повтор).
            if (c30.ValueKind != JsonValueKind.Object && cm.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("sales report is empty");
            if (c30.ValueKind == JsonValueKind.Object)
            {
                var margin = Card(c30, "margin_percent");
                var avg = Card(c30, "avg_check");
                // 2026-10-21 (пакет 1, п. 111): «25,5», а не «25.5».
                if (margin > 0)
                    AvgMarginBox.Text = margin.ToString("0.#", UiNumber);
                if (avg > 0)
                    AvgCheckBox.Text = avg.ToString("0", CultureInfo.InvariantCulture);
            }

            if (cm.ValueKind == JsonValueKind.Object)
            {
                _monthRevenue = Card(cm, "revenue");
                _monthGrossProfit = Card(cm, "gross_profit");
            }

            FillFromSalesHint.Text = Tr.T("Маржа и средний чек взяты из продаж за 30 дней, факт — с 1-го числа.",
                "Маржа жана орточо чек 30 күндүк сатуудан алынды, факт — айдын 1-күнүнөн бери.",
                "Margin and average receipt are taken from the last 30 days of sales; actual figures are from the 1st of the month.",
                "Marj ve ortalama fiş son 30 günün satışlarından, gerçekleşen değer ayın 1'inden itibaren alındı.",
                "Marja va o'rtacha chek 30 kunlik sotuvdan olindi, amaldagi ko'rsatkich — oyning 1-sanasidan.");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Калькуляция: продажи не загружены: {ex.Message}", "WARNING");
            FillFromSalesHint.Text = Tr.T("Сервер NurCRM недоступен — введите маржу и средний чек вручную.", // 2026-11-01 (В-08): единая фраза о сбое сервера
                "NurCRM сервери жеткиликсиз — маржаны жана орточо чекти кол менен жазыңыз.",
                "The NurCRM server is unavailable — enter margin and average receipt manually.",
                "NurCRM sunucusu kullanılamıyor — marjı ve ortalama fişi elle girin.",
                "NurCRM serveri mavjud emas — marja va o'rtacha chekni qo'lda kiriting.");
        }
        finally
        {
            FillFromSalesButton.IsEnabled = true;
            RecalcBreakEven();
        }
    }

    private void RecalcBreakEven()
    {
        if (!_ready)
            return;

        var fixedCosts = Num(RentBox.Text) + Num(SalaryBox.Text) + Num(UtilitiesBox.Text) + Num(OtherBox.Text);
        var margin = Num(AvgMarginBox.Text) / 100;
        var tax = Num(BeTaxBox.Text) / 100;
        var avgCheck = Num(AvgCheckBox.Text);
        var days = Num(WorkDaysBox.Text);
        if (days <= 0)
            days = 30;
        var goal = Num(GoalBox.Text);
        var effective = margin - tax;

        BeWarning.IsVisible = false;
        FactBar.Children.Clear();
        FactBar.ColumnDefinitions.Clear();

        if (effective <= 0)
        {
            BeWarning.Text = Tr.T("Маржа не больше налога — прибыль невозможна при любой выручке.", "Маржа салыктан ашпайт — түшүм канча болсо да пайда болбойт.",
                "Margin is not above the tax — no amount of revenue can make a profit.", "Marj vergiden yüksek değil — hiçbir ciroda kâr edilemez.", "Marja soliqdan katta emas — har qanday tushumda foyda bo'lmaydi.");
            BeWarning.IsVisible = true;
            BeMonthValue.Text = GoalMonthValue.Text = FactValue.Text = "—";
            BeDayText.Text = GoalDayText.Text = FactText.Text = "";
            return;
        }

        var breakEven = fixedCosts / effective;
        var goalRevenue = (fixedCosts + goal) / effective;
        // 2026-10-21 (пакет 1, п. 111, 75): при пустых расходах было «0 сом» и сразу «100% от безубыточности» с полной
        // зелёной полосой — противоречие. Без расходов безубыточность не считается: прочерк и подсказка, что вписать.
        var noCosts = fixedCosts <= 0;
        if (FactBar.Parent is Control factTrack)
            factTrack.IsVisible = !noCosts && _monthRevenue is not null;
        if (noCosts)
        {
            BeMonthValue.Text = "—";
            BeDayText.Text = Tr.T("Впишите расходы в месяц слева — аренду, зарплату, коммунальные. Тогда посчитаю, сколько нужно продавать без убытка.",
                "Сол жакка айлык чыгымдарды жазыңыз — ижара, эмгек акы, коммуналдык. Ошондо зыянсыз болуш үчүн канча сатуу керектигин эсептейм.",
                "Enter the monthly costs on the left — rent, salaries, utilities. Then I will show how much you need to sell to break even.",
                "Soldaki aylık giderleri girin — kira, maaş, faturalar. Sonra zarar etmemek için ne kadar satmanız gerektiğini hesaplarım.",
                "Chapdagi oylik xarajatlarni yozing — ijara, ish haqi, kommunal. Shunda zarar ko'rmaslik uchun qancha sotish kerakligini hisoblayman.");
        }
        else
        {
            BeMonthValue.Text = Money(breakEven);
            BeDayText.Text = PerDayText(breakEven / days, avgCheck);
        }
        if (noCosts && goal <= 0)
        {
            GoalMonthValue.Text = "—";
            GoalDayText.Text = Tr.T("Впишите желаемую прибыль в месяц.", "Айына каалаган пайданы жазыңыз.", "Enter the target profit per month.",
                "Hedef aylık kârı girin.", "Oyiga istalgan foydani yozing.");
        }
        else
        {
            GoalMonthValue.Text = Money(goalRevenue);
            GoalDayText.Text = PerDayText(goalRevenue / days, avgCheck);
        }

        if (_monthRevenue is { } monthRevenue && noCosts)
        {
            // Факт месяца без расходов: выручка и прогноз видны, сравнения с безубыточностью нет (и полосы тоже).
            var today = ServerClock.Today;
            var forecast = monthRevenue / today.Day * DateTime.DaysInMonth(today.Year, today.Month);
            FactValue.Text = Money(monthRevenue);
            FactText.Text = Tr.T($"Прогноз на месяц: {Money(forecast)}. Сравню с безубыточностью, когда впишете расходы.",
                $"Айга болжол: {Money(forecast)}. Чыгымдарды жазганыңызда зыянсыздык менен салыштырам.",
                $"Monthly forecast: {Money(forecast)}. I will compare it with break-even once you enter the costs.",
                $"Ay tahmini: {Money(forecast)}. Giderleri girdiğinizde başabaş noktasıyla karşılaştırırım.",
                $"Oylik prognoz: {Money(forecast)}. Xarajatlarni yozganingizda zararsizlik bilan solishtiraman.");
        }
        else if (_monthRevenue is { } revenue)
        {
            var today = ServerClock.Today;
            var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
            var forecast = revenue / today.Day * daysInMonth;
            var forecastProfit = forecast * effective - fixedCosts;
            FactValue.Text = Money(revenue);
            var share = breakEven > 0 ? Math.Min(1, revenue / breakEven) : 1;
            FactBar.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(share, 0.001), GridUnitType.Star));
            FactBar.ColumnDefinitions.Add(new ColumnDefinition(Math.Max(1 - share, 0.001), GridUnitType.Star));
            var fill = new Border { CornerRadius = new CornerRadius(5) };
            fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable(revenue >= breakEven ? "BrushSuccess" : "BrushAccent"));
            FactBar.Children.Add(fill);
            FactText.Text = Tr.T(
                $"{Percent(breakEven > 0 ? revenue / breakEven * 100 : 100)} от безубыточности. Прогноз на месяц: {Money(forecast)}, чистая прибыль ≈ {Money(forecastProfit)}",
                $"Зыянсыздык чегинин {Percent(breakEven > 0 ? revenue / breakEven * 100 : 100)} аткарылды. Айга болжол: {Money(forecast)}, таза пайда ≈ {Money(forecastProfit)}",
                $"{Percent(breakEven > 0 ? revenue / breakEven * 100 : 100)} of break-even. Monthly forecast: {Money(forecast)}, net profit ≈ {Money(forecastProfit)}",
                $"Başabaş noktasına göre {Percent(breakEven > 0 ? revenue / breakEven * 100 : 100)}. Ay tahmini: {Money(forecast)}, net kâr ≈ {Money(forecastProfit)}",
                $"Zararsizlik nuqtasiga nisbatan {Percent(breakEven > 0 ? revenue / breakEven * 100 : 100)}. Oylik prognoz: {Money(forecast)}, sof foyda ≈ {Money(forecastProfit)}");
        }
        else
        {
            FactValue.Text = "—";
            FactText.Text = "";
        }
    }

    private static string PerDayText(double perDay, double avgCheck)
    {
        var checks = avgCheck > 0 ? Math.Ceiling(perDay / avgCheck) : 0;
        return avgCheck > 0
            ? Tr.T($"≈ {Money(perDay)} в день · {checks:0} чеков в день", $"≈ күнүнө {Money(perDay)} · күнүнө {checks:0} чек",
                $"≈ {Money(perDay)} per day · {checks:0} receipts per day", $"≈ günde {Money(perDay)} · günde {checks:0} fiş", $"≈ kuniga {Money(perDay)} · kuniga {checks:0} chek")
            : Tr.T($"≈ {Money(perDay)} в день", $"≈ күнүнө {Money(perDay)}", $"≈ {Money(perDay)} per day", $"≈ günde {Money(perDay)}", $"≈ kuniga {Money(perDay)}");
    }

    // ------------------------------------------------------------------ 5. скидка и акция

    private void Promo_Changed(object? sender, TextChangedEventArgs e) => RecalcPromo();

    private void RecalcPromo()
    {
        if (!_ready)
            return;

        var m = Num(PromoMarginBox.Text);
        var d = Num(PromoDiscountBox.Text);
        if (m <= 0 || m >= 100 || d < 0 || d >= 100)
        {
            PromoVolumeValue.Text = PromoNewMarginValue.Text = "—";
            PromoExplain.Text = "";
            return;
        }

        if (d >= m)
        {
            PromoVolumeValue.Text = "∞";
            PromoNewMarginValue.Text = Percent((m - d) / (100 - d) * 100);
            PromoExplain.Text = Tr.T("Скидка съедает всю наценку — каждая продажа по акции в убыток.", "Арзандатуу бардык үстөктү жеп коёт — акциядагы ар бир сатуу зыян алып келет.",
                "The discount eats up the entire markup — every promo sale loses money.", "İndirim tüm kâr oranını yiyor — kampanyadaki her satış zararına.", "Chegirma butun ustamani yeb qo'yadi — aksiyadagi har bir sotuv zarar keltiradi.");
            return;
        }

        var factor = m / (m - d);
        PromoVolumeValue.Text = factor.ToString("0.##", UiNumber) + "×";
        PromoNewMarginValue.Text = Percent((m - d) / (100 - d) * 100);
        PromoExplain.Text = Tr.T(
            $"Если раньше продавали 100 штук, со скидкой {d:0.#}% нужно продать {Math.Ceiling(100 * factor):0}, чтобы прибыль не упала (+{(factor - 1) * 100:0}%).",
            $"Мурда 100 даана сатылса, {d:0.#}% арзандатуу менен пайда азайбашы үчүн {Math.Ceiling(100 * factor):0} сатуу керек (+{(factor - 1) * 100:0}%).",
            $"If you used to sell 100 units, with a {d:0.#}% discount you need to sell {Math.Ceiling(100 * factor):0} to keep the same profit (+{(factor - 1) * 100:0}%).",
            $"Önceden 100 adet satıyorsanız, %{d:0.#} indirimle kârın düşmemesi için {Math.Ceiling(100 * factor):0} adet satmalısınız (+%{(factor - 1) * 100:0}).",
            $"Avval 100 dona sotilgan bo'lsa, {d:0.#}% chegirma bilan foyda kamaymasligi uchun {Math.Ceiling(100 * factor):0} dona sotish kerak (+{(factor - 1) * 100:0}%).");
    }

    // ------------------------------------------------------------------ окно

    private void DragArea_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    /// <summary>Калькуляция разделом программы владельца (см. <see cref="IOwnerSection"/>): название
    /// уже стоит над разделом, а подзаголовок лишь перечислял вкладки, которые видны сразу под ним.
    /// Шапка с кнопками «свернуть» и ✕ не нужна — раздел начинается с вкладок.</summary>
    public void AsOwnerSection() => HeaderGrid.IsVisible = false;

    private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ числа

    private static readonly CultureInfo UiNumber = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Число из поля: запятая и точка, пробелы между разрядами.</summary>
    internal static double Num(string? text)
    {
        var s = (text ?? "").Trim().Replace(" ", "").Replace(" ", "").Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
    }

    /// <summary>2026-12-24 (независимый аудит владельца №10, п. 7): деньги из поля — decimal (запятая и точка, пробелы между разрядами).</summary>
    internal static decimal NumM(string? text)
    {
        var s = (text ?? "").Trim().Replace(" ", "").Replace("\u00A0", "").Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0m;
    }

    private static double Card(JsonElement cards, string name)
    {
        if (!cards.TryGetProperty(name, out var v))
            return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
            _ => 0,
        };
    }

    private static string Som() => Tr.T("сом", "сом", "som", "som", "so'm");

    // 2026-12-24 (независимый аудит владельца №10, п. 7–8): общий формат MoneyText (целые — без копеек), а не свой N0/N2 ru-RU
    internal static string Money(double value) => double.IsFinite(value) ? Money(OwnerJsonMoney.FromDouble(value)) : MoneyText.NotANumber;

    internal static string Money(decimal value) =>
        Math.Abs(value - Math.Round(value)) < 0.005m ? MoneyText.SomWhole(value) : MoneyText.Som(value);

    internal static string Percent(double value) => value.ToString("0.#", UiNumber) + "%";

    // ------------------------------------------------------------------ строки таблиц

    private sealed record ProductChoice(CatalogProductTileVm Product)
    {
        public override string ToString() =>
            $"{Product.Title}  ·  {Tr.T("закупка", "сатып алуу", "cost", "alış", "xarid")} {Money(Product.PurchasePrice)}  ·  {Tr.T("цена", "баа", "price", "fiyat", "narx")} {Money(LocalCartService.ParsePrice(Product.PriceLine))}";
    }

    public sealed class BatchRow : INotifyPropertyChanged
    {
        public string Name { get; set; } = "";
        public string QuantityText { get; set; } = "";
        public string PriceText { get; set; } = "";
        public string WeightText { get; set; } = "";
        public string ShareText { get; private set; } = "";
        public string UnitCostText { get; private set; } = "";
        public string SuggestedPriceText { get; private set; } = "";

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetResults(string share, string unitCost, string suggested)
        {
            ShareText = share;
            UnitCostText = unitCost;
            SuggestedPriceText = suggested;
            Raise(nameof(ShareText));
            Raise(nameof(UnitCostText));
            Raise(nameof(SuggestedPriceText));
        }

        private void Raise([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class AuditRow
    {
        public AuditRow(string name, double cost, double price, double stock, string unit, string? productId = null)
        {
            ProductId = productId ?? "";
            Name = name;
            Cost = cost;
            Price = price;
            Stock = stock;
            // 2026-10-21 (пакет 1, п. 111): «шт» и «шт.» вперемешку — единица без точки на конце.
            Unit = (unit ?? "").Trim().TrimEnd('.');
            Markup = cost > 0 ? (price - cost) / cost * 100 : double.NaN;
            Margin = price > 0 && cost > 0 ? (price - cost) / price * 100 : double.NaN;
            StockProfit = cost > 0 && stock > 0 ? (price - cost) * stock : 0;
        }

        /// <summary>2026-11-27: id товара каталога — по нему клик по строке открывает карточку товара.</summary>
        public string ProductId { get; }
        public string Name { get; }
        public double Cost { get; }
        public double Price { get; }
        public double Stock { get; }
        public string Unit { get; }
        public double Markup { get; }
        public double Margin { get; }
        public double StockProfit { get; }
        public string Flag { get; private set; } = "";
        public int SortKey { get; private set; }

        public string CostText => Cost > 0 ? Money(Cost) : "—";
        public string PriceText => Money(Price);
        public string MarkupText => double.IsNaN(Markup) ? "—" : Percent(Markup);
        public string MarginText => double.IsNaN(Margin) ? "—" : Percent(Margin);
        public string StockText => Stock.ToString(Math.Abs(Stock % 1) < 1e-6 ? "N0" : "N3", UiNumber) + (Unit.Length > 0 ? " " + Unit : "");
        public string StockProfitText => StockProfit != 0 ? Money(StockProfit) : "—";

        internal void Evaluate(double threshold)
        {
            if (Cost > 0 && Price < Cost)
            {
                Flag = Tr.T("⚠ в убыток", "⚠ зыянга", "⚠ below cost", "⚠ zararına", "⚠ zarar");
                SortKey = 0;
            }
            else if (Cost > 0 && Math.Abs(Price - Cost) < 0.005)
            {
                Flag = Tr.T("⚠ без наценки", "⚠ үстөксүз", "⚠ no markup", "⚠ kârsız", "⚠ ustamasiz");
                SortKey = 0;
            }
            else if (Stock < 0)
            {
                Flag = Tr.T("⚠ минус на складе", "⚠ кампада минус", "⚠ negative stock", "⚠ eksi stok", "⚠ omborda manfiy qoldiq");
                SortKey = 1;
            }
            else if (Cost <= 0)
            {
                Flag = Tr.T("нет закупки", "сатып алуу баасы жок", "no cost price", "alış fiyatı yok", "xarid narxi yo'q");
                SortKey = 2;
            }
            else if (Margin < threshold)
            {
                Flag = Tr.T("низкая маржа", "төмөн маржа", "low margin", "düşük marj", "past marja");
                SortKey = 3;
            }
            else
            {
                Flag = "";
                SortKey = 4;
            }
        }
    }
}
