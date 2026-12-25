using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Разбор одного товара: сколько его продали, когда и что с ним делать.
///
/// Открывается нажатием на столбец диаграммы Парето или на строку таблицы ABC. Смысл в том,
/// что ABC отвечает «какие товары важны», но не отвечает «что именно с этим товаром
/// происходит»: растёт он или падает, в какие месяцы его берут, хватит ли остатка. Раньше за
/// этим приходилось уходить в «Продажи» и «Склад» и сопоставлять цифры вручную.
///
/// Считается по локальной истории продаж (SoldLineItems) и каталогу, поэтому работает и без
/// интернета.</summary>
public sealed class ProductAnalyticsWindow : Window
{
    private static readonly string[] MonthShort = Tr.T(
        "янв,фев,мар,апр,май,июн,июл,авг,сен,окт,ноя,дек",
        "янв,фев,мар,апр,май,июн,июл,авг,сен,окт,ноя,дек",
        "Jan,Feb,Mar,Apr,May,Jun,Jul,Aug,Sep,Oct,Nov,Dec",
        "Oca,Şub,Mar,Nis,May,Haz,Tem,Ağu,Eyl,Eki,Kas,Ara",
        "yan,fev,mar,apr,may,iyn,iyl,avg,sen,okt,noy,dek").Split(',');

    /// <summary>2026-12-20 (баг владельца: прибыль по партиям): запоминаем на время сеанса, какой вид был выбран («Общая сводка» / «По партиям»).</summary>
    private static bool s_lastViewBatches;

    /// <summary>Загрузчик прибыли по партиям (productId, с, по-не-включая). В программе — <see cref="ProductBatchProfitLoader"/>, в проверках — заглушка.</summary>
    public delegate Task<BatchProfitReport> BatchReportLoader(string productId, DateTime from, DateTime toExclusive, CancellationToken ct);

    private readonly BatchReportLoader _batchLoader;
    private readonly bool _showCost;
    private readonly bool _batchesOn;
    private readonly string _productIdOverride;
    private readonly DateTime _from, _to;
    private readonly StackPanel _summaryPanel = new() { Spacing = 12 };
    private readonly StackPanel _batchesPanel = new() { Spacing = 10, IsVisible = false };
    private readonly Button _viewSummary = new() { Name = "ViewSummary", MinHeight = 44, Padding = new Avalonia.Thickness(16, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _viewBatches = new() { Name = "ViewBatches", MinHeight = 44, Padding = new Avalonia.Thickness(16, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _viewHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _profitCaption, _profitValue;
    private StackPanel? _profitPanel;
    private TextBlock? _profitNote;
    private decimal _tileRevenue; // 2026-12-21 (проверка 2): деньги плитки — decimal
    private string _productId = "";
    private CancellationTokenSource? _cts;

    /// <summary>Строки таблицы «По партиям» (для проверки).</summary>
    public IReadOnlyList<object> BatchRowsForTests => _batchRows;
    private List<object> _batchRows = new();
    public bool BatchesViewShown => _batchesPanel.IsVisible;
    private string? _hintText;
    /// <summary>Выручка плитки «Выручка» (для проверки).</summary>
    public decimal TileRevenueForTests => _tileRevenue;
    /// <summary>Текст подсказки ⓘ под таблицей партий (для проверки); нет подсказки — null.</summary>
    public string? BatchesHintForTests => _hintText;
    /// <summary>Подписи под таблицей партий видимым текстом (для проверки).</summary>
    public IReadOnlyList<string> BatchNotesForTests => _batchNotes;
    private List<string> _batchNotes = new();
    private BatchProfitReport? _batchReport; // 2026-12-23 (аудит владельца №6, п. 9): для выгрузки «По партиям» в Excel
    private string _productName = "";
    public bool BatchesViewEnabled => _viewBatches.IsEnabled;

    /// <summary>2026-12-23 (аудит владельца №7, п. 10): продажи товара за период с сервера (отчёт «Товары») — когда в истории этого компьютера их нет (ПК владельца).</summary>
    private readonly OwnerProductSales.ServerLoader _serverSales;
    private readonly StackPanel _serverPeriodPanel = new() { Name = "ProductServerPeriod", Spacing = 4 };
    private readonly CancellationTokenSource _serverCts = new();

    public ProductAnalyticsWindow(string productName, DateTime periodFrom, DateTime periodTo,
        BatchReportLoader? batchLoader = null, bool? showCost = null, bool? batchesOn = null, string? productId = null,
        OwnerProductSales.ServerLoader? serverSales = null)
    {
        _batchLoader = batchLoader ?? ProductBatchProfitLoader.LoadAsync;
        _serverSales = serverSales ?? ((f, t, ct) => App.SalesApi is { } api
            ? OwnerProductSales.LoadServerAsync(api, f, t, ct)
            : Task.FromResult<IReadOnlyList<OwnerProductSales.Line>?>(null));
        _showCost = showCost ?? WarehouseWindow.RevisionShowPurchase;
        _batchesOn = batchesOn ?? ProductBatchProfitLoader.Available;
        _productIdOverride = productId ?? "";
        _from = periodFrom.Date;
        _to = periodTo.Date;
        _productName = productName;
        Title = Tr.T("Разбор товара", "Товарды талдоо", "Product breakdown",
                     "Ürün analizi", "Mahsulot tahlili");
        Width = 860;
        Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = this.FindResource("BrushWindow") as IBrush ?? Brushes.White;

        // 2026-12-23 (аудит владельца №5, быстродействие): история продаж и списания читаются из SQLite в фоне (Task.Run), а не в конструкторе в потоке интерфейса;
        // до готовности — заглушка «Загрузка…». Партии грузятся после построения окна (им нужен id товара из истории).
        var scroll = new ScrollViewer
        {
            Padding = new Avalonia.Thickness(18),
            Content = Ink(new ThemedText("NurFontBody") { Text = Tr.T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…"), Name = "ProductLoading" }, "BrushTextSoft"),
        };
        Content = scroll;
        var catalog = CatalogCacheService.Products.ToArray();
        var dataTask = Task.Run(() => LoadData(productName, catalog));
        Opened += async (_, _) =>
        {
            // 2026-12-21 (аудит): окно 700 px выше экрана 1024×600 — по высоте рабочей области экрана
            // 2026-12-23 (аудит владельца №5, адаптивность): и по ширине (860 px шире экрана 800) — общая подгонка под рабочую область (DialogScreenFit)
            NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit.FitToKassaScreen(this, 24);
            ProductData data;
            try
            {
                data = await dataTask.ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Разбор товара: история не прочитана ({ex.Message}).", "WARNING");
                data = new ProductData(new(), new(), null, null);
            }
            scroll.Content = Build(productName, periodFrom, periodTo, data);
            // 2026-12-23 (аудит владельца №8, п. 7): продажи периода с сервера — ВСЕГДА (главные цифры), локальная история — дополнение (по месяцам, движение).
            // Было: сервер спрашивали только при пустой истории, а при одной-двух локальных продажах владелец видел неполные цифры.
            var serverTask = _productId.Length > 0 ? LoadServerPeriodAsync(hasLocal: data.All.Count > 0) : Task.CompletedTask;
            await LoadBatchesAsync().ConfigureAwait(true);
            await serverTask.ConfigureAwait(true);
        };
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _serverCts.Cancel();
        };
    }

    /// <summary>2026-12-23 (аудит владельца №5, быстродействие): данные окна из базы — читаются в фоне.</summary>
    private sealed record ProductData(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> All,
        List<(double Quantity, string Reason, DateTime CreatedAt)> WriteOffs,
        DateTime? HistoryStart,
        Models.Pos.CatalogProductTileVm? CatalogMatch);

    private ProductData LoadData(string productName, Models.Pos.CatalogProductTileVm[] catalog)
    {
        var catalogMatch = (_productIdOverride.Length > 0 ? catalog.FirstOrDefault(p => string.Equals(p.Id, _productIdOverride, StringComparison.OrdinalIgnoreCase)) : null)
            ?? catalog.FirstOrDefault(p => string.Equals(p.Title, productName, StringComparison.OrdinalIgnoreCase));
        var historyId = _productIdOverride.Length > 0 ? _productIdOverride : catalogMatch?.Id;
        var all = SoldLineItemsStore.LoadForProduct(productName, historyId).OrderByDescending(l => l.SoldAt).ToList();
        if (all.Count == 0)
            return new ProductData(all, new(), null, catalogMatch);
        var writeOffs = DatabaseService.Instance.LoadWriteOffsForProduct(productName, historyId);
        DateTime? historyStart = null;
        try { historyStart = SoldLineItemsStore.GetEarliestDate(); } catch (Exception ex) { PosLogger.Log($"Разбор товара: начало истории не прочитано ({ex.Message}).", "WARNING"); }
        return new ProductData(all, writeOffs, historyStart, catalogMatch);
    }

    private Control Build(string productName, DateTime periodFrom, DateTime periodTo, ProductData data)
    {
        var root = new StackPanel { Spacing = 12 };

        // 2026-12-21 (аудит): размеры шрифта и цвета подписей — из ресурсов темы (ThemedText + кисти BrushText/BrushTextSoft), а не числом и не разовой кистью: при смене темы цвет и размер меняются
        root.Children.Add(Ink(new ThemedText("NurFontTitle")
        {
            Text = productName,
            FontWeight = FontWeight.Bold,
            TextWrapping = TextWrapping.Wrap,
        }, "BrushText"));

        // Выборка по товару делается запросом к базе, а не фильтром по всей истории: на
        // 300 тыс. строк полный проход занимал 1179 мс и создавал триста тысяч лишних
        // объектов, причём в UI-потоке.
        // 2026-12-22 (повторный аудит 22.12, п. 7): по id товара (из ABC или каталога), а не только по названию
        // 2026-12-23 (аудит владельца №4, п. 7): карточка — по id товара (у одноимённых товаров были чужие остаток и закупка), по названию — только когда id нет
        var catalogMatch = data.CatalogMatch;
        var historyId = _productIdOverride.Length > 0 ? _productIdOverride : catalogMatch?.Id;
        var all = data.All;

        if (all.Count == 0)
        {
            // 2026-12-23 (аудит владельца №4, п. 7): честная причина — у товара (id есть) просто нет продаж в истории ЭТОГО компьютера; «группа товаров» — только без id.
            // Партии с сервера всё равно грузятся (раньше не запрашивались из-за пустой локальной истории).
            _productId = historyId ?? "";
            root.Children.Add(Ink(new ThemedText("NurFontCaption")
            {
                Text = _productId.Length > 0
                    ? Tr.T("В истории продаж этого компьютера нет продаж этого товара (программа владельца хранит только последние чеки). Прибыль по партиям за период — с сервера, на вкладке «По партиям».",
                        "Бул компьютердин сатуу тарыхында бул товардын сатуусу жок (ээсинин программасы акыркы чектерди гана сактайт). Мезгил үчүн партиялар боюнча пайда — серверден, «Партиялар боюнча» өтмөгүндө.",
                        "This computer's sales history has no sales of this product (the owner app keeps only the latest receipts). Profit by batch for the period comes from the server, on the “By batch” tab.",
                        "Bu bilgisayarın satış geçmişinde bu ürünün satışı yok (sahip programı yalnızca son fişleri tutar). Dönemin parti bazında kârı sunucudan, «Partilere göre» sekmesinde.",
                        "Bu kompyuter sotuv tarixida bu mahsulot sotuvi yo'q (egasi dasturi faqat oxirgi cheklarni saqlaydi). Davr uchun partiyalar bo'yicha foyda — serverdan, «Partiyalar bo'yicha» yorlig'ida.")
                    : Tr.T(
                    "По этой строке нет истории продаж по названию товара. Так бывает у срезов «Категории» и «Бренды»: там строка — это группа товаров, а не один товар.",
                    "Бул сапта товардын аталышы боюнча сатуу тарыхы жок. «Категориялар» жана «Бренддер» кесилиштеринде ушундай болот: ал жерде сап — бир товар эмес, товарлардын тобу.",
                    "There is no sales history for this row's product name. This happens in the “Categories” and “Brands” views, where a row is a group of products rather than a single product.",
                    "Bu satır için ürün adına göre satış geçmişi yok. «Kategoriler» ve «Markalar» görünümlerinde böyle olur: orada satır tek bir ürün değil, bir ürün grubudur.",
                    "Bu qator uchun mahsulot nomi bo'yicha sotuv tarixi yo'q. «Kategoriyalar» va «Brendlar» kesimlarida shunday bo'ladi: u yerda qator — bitta mahsulot emas, mahsulotlar guruhi."),
                TextWrapping = TextWrapping.Wrap,
                Name = "ProductNoHistory",
            }, "BrushTextSoft"));
            if (_productId.Length > 0)
            {
                root.Children.Add(_serverPeriodPanel); // 2026-12-23 (аудит владельца №7, п. 10): продажи за период — с сервера
                root.Children.Add(ViewSwitcher());
                root.Children.Add(_summaryPanel);
                root.Children.Add(_batchesPanel);
            }
            return root;
        }

        var fromUtc = periodFrom.ToUniversalTime();
        var toUtc = periodTo.Date.AddDays(1).ToUniversalTime();
        var inPeriod = all.Where(l => l.SoldAt >= fromUtc && l.SoldAt < toUtc).ToList();

        var product = catalogMatch;
        // 2026-11-06 (удаление товара): товара уже нет в каталоге (удалён/в архиве), а продажи в истории остались — закупка из памяти об удалённых, иначе «нет закупочной цены» и прибыль пропадает.
        // Остаток и совет по заказу для такого товара не показываем (в каталоге его нет — «Остаток: нет в каталоге»).
        var removedPurchase = product is null ? RemovedProductMemory.FindByTitle(productName)?.PurchasePrice : null;

        var writeOffs = data.WriteOffs; // 2026-12-23 (аудит владельца №4, п. 7): по id товара; №5 — прочитано в фоне (LoadData)

        // 2026-12-21 (ревью денег В-4): товар «поштучно из упаковки» продают и целой упаковкой — строки истории приводятся к штукам по цене строки (см. PackSaleMath.PiecesOfLine)
        all = LinesInPieces(all, product, out _);
        inPeriod = LinesInPieces(inPeriod, product, out var unknownUnits);

        _productId = _productIdOverride.Length > 0 ? _productIdOverride : product?.Id ?? "";
        // 2026-12-23 (аудит владельца №3, п. 8): история этого компьютера начинается позже начала периода — плитки периода неполные, так и пишем.
        var historyStart = data.HistoryStart;
        if (_productId.Length > 0)
            root.Children.Add(_serverPeriodPanel); // 2026-12-23 (аудит владельца №8, п. 7): сначала — цифры сервера за период
        root.Children.Add(Ink(new ThemedText("NurFontCaption") { Text = SourceNote(all, periodFrom, historyStart), TextWrapping = TextWrapping.Wrap, Name = "ProductSourceNote" }, "BrushTextSoft"));
        root.Children.Add(ViewSwitcher());
        // 2026-12-20: «Общая сводка» — всё как раньше, прибыль по партиям подставится, когда они загрузятся; «По партиям» — отдельная таблица
        _summaryPanel.Children.Add(SummaryRow(inPeriod, product, periodFrom, periodTo, removedPurchase, unknownUnits));
        _summaryPanel.Children.Add(MonthCard(all));
        _summaryPanel.Children.Add(MovementCard(all, writeOffs, product));
        _summaryPanel.Children.Add(AdviceCard(all, inPeriod, product, periodFrom, periodTo));
        root.Children.Add(_summaryPanel);
        root.Children.Add(_batchesPanel);
        return root;
    }

    /// <summary>2026-12-21 (ревью денег В-4): строки истории товара «поштучно из упаковки» — в штуки (продажа целой упаковкой = штук в упаковке × количество, цена — за штуку,
    /// выручка строки та же). Единица определяется по цене строки (<see cref="Models.Pos.PackSaleMath.PiecesOfLine"/>); не определилась — строка остаётся как есть и считается в <paramref name="unknown"/>.</summary>
    internal static List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> LinesInPieces(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines,
        Models.Pos.CatalogProductTileVm? product,
        out int unknown)
    {
        unknown = 0;
        var perPack = Models.Pos.PackSaleMath.PerPack(product?.PieceOption);
        if (!(perPack > 1) || product is null)
            return lines;
        var result = new List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)>(lines.Count);
        foreach (var l in lines)
        {
            if (Models.Pos.PackSaleMath.PiecesOfLine(l.Quantity, l.UnitPrice, product.PriceValue, product.PieceOption!.PieceUnitPrice, perPack) is { } pieces)
                result.Add((l.ProductId, l.ProductName, pieces, pieces > 0 ? l.Quantity * l.UnitPrice / pieces : l.UnitPrice, l.SoldAt));
            else
            {
                unknown++;
                result.Add(l);
            }
        }
        return result;
    }

    /// <summary>2026-12-22 (повторный аудит 22.12, п. 7): откуда цифры разбора — история продаж ЭТОГО компьютера (у программы владельца — последние
    /// чеки, докачанные с сервера, до 640), а не отчёт сервера, по которому считается ABC; поэтому суммы могут не совпасть.</summary>
    internal static string SourceNote(IReadOnlyCollection<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines,
        DateTime? periodFrom = null, DateTime? historyStartUtc = null)
    {
        var since = lines.Count > 0 ? lines.Min(l => l.SoldAt).ToLocalTime().ToString("dd.MM.yyyy") : "—";
        // 2026-12-23 (аудит владельца №3, п. 8): история компьютера начинается позже начала периода — «период неполный».
        var partial = periodFrom is { } pf && historyStartUtc is { } hs && hs.ToLocalTime().Date > pf.Date
            ? " " + Tr.T($"История этого компьютера начинается с {hs.ToLocalTime():dd.MM.yyyy} — цифры за период НЕПОЛНЫЕ.", $"Бул компьютердин тарыхы {hs.ToLocalTime():dd.MM.yyyy} башталат — мезгилдин сандары ТОЛУК ЭМЕС.",
                $"This computer's history starts on {hs.ToLocalTime():dd.MM.yyyy} — figures for the period are INCOMPLETE.", $"Bu bilgisayarın geçmişi {hs.ToLocalTime():dd.MM.yyyy} tarihinde başlıyor — dönem rakamları EKSİK.",
                $"Bu kompyuter tarixi {hs.ToLocalTime():dd.MM.yyyy} dan boshlanadi — davr raqamlari TO'LIQ EMAS.")
            : "";
        return partial.Length > 0 ? SourceNoteBase(since) + partial : SourceNoteBase(since);
    }

    private static string SourceNoteBase(string since)
    {
        return Tr.T($"Источник — история продаж этого компьютера (с {since}; у программы владельца — последние чеки магазина, до 640). ABC считается по отчёту сервера за период, поэтому суммы могут отличаться.",
            $"Булагы — ушул компьютердин сатуу тарыхы ({since} баштап; ээсинин программасында — дүкөндүн акыркы чектери, 640 чейин). ABC мезгил үчүн сервердин отчёту боюнча эсептелет, ошондуктан суммалар айырмаланышы мүмкүн.",
            $"Source: this computer's sales history (since {since}; in the owner app — the shop's latest receipts, up to 640). ABC uses the server report for the period, so totals may differ.",
            $"Kaynak: bu bilgisayarın satış geçmişi ({since} itibarıyla; sahip programında — mağazanın son fişleri, en fazla 640). ABC dönem için sunucu raporuyla hesaplanır, bu yüzden toplamlar farklı olabilir.",
            $"Manba — shu kompyuterning sotuv tarixi ({since} dan; egasi dasturida — do'konning so'nggi cheklari, 640 tagacha). ABC davr uchun server hisoboti bo'yicha hisoblanadi, shuning uchun summalar farq qilishi mumkin.");
    }

    private static string UnknownUnitsText(int count) => Tr.T(
        $"(у {count} продаж единица не определена)",
        $"({count} сатууда бирдик аныкталган жок)",
        $"(unit not determined for {count} sales)",
        $"({count} satışta birim belirlenemedi)",
        $"({count} ta sotuvda birlik aniqlanmadi)");

    /// <summary>Итоги за выбранный период — те же цифры, по которым товар попал в свою группу
    /// ABC, чтобы не приходилось сверять с таблицей.</summary>
    private Control SummaryRow(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> lines,
        Models.Pos.CatalogProductTileVm? product,
        DateTime from,
        DateTime to,
        double? removedPurchase = null,
        int unknownUnits = 0)
    {
        var qty = lines.Sum(l => l.Quantity);
        // 2026-12-21 (проверка 2): выручка и прибыль плитки — decimal (раньше складывались в double: копейки «плыли» на больших суммах)
        var revenue = lines.Sum(l => (decimal)l.Quantity * (decimal)l.UnitPrice);
        var purchase = product?.PurchasePrice ?? removedPurchase ?? 0;
        // 2026-12-21 (приёмка 1.18.15, В-2): товар «поштучно из упаковки» — продажи в штуках, закупка в упаковках: закупка штуки = закупка упаковки / штук в упаковке
        var perPack = Models.Pos.PackSaleMath.PerPack(product?.PieceOption);
        // 2026-12-21 (ревью денег В-4): у части продаж единица (штука или упаковка) по цене не определена — прибыль не считаем, чтобы не исказить
        var profit = unknownUnits > 0 ? null : Models.Pos.PackSaleMath.Profit(revenue, qty, purchase, perPack);
        var days = Math.Max(1, (to.Date - from.Date).Days + 1);

        var panel = new WrapPanel();
        panel.Children.Add(Tile(
            Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"),
            MoneyText.Qty(qty) + (perPack > 1 ? " " + Models.Pos.PackStockText.PiecesWord : "") // 2026-12-21: запятая по языку кассы, как во всех окнах; у товара из упаковки — «шт»
            + (unknownUnits > 0 ? " " + UnknownUnitsText(unknownUnits) : "")));
        panel.Children.Add(Tile(
            Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"),
            Money(revenue)));
        // 2026-12-20: без партий прибыль — по ТЕКУЩЕЙ закупке (последний приход), так и подписано; с партиями — сумма по партиям (см. ApplyBatchProfit)
        var profitTile = Tile(
            Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"),
            unknownUnits > 0
                ? Tr.T("единица не определена", "бирдик аныкталган жок", "unit not determined", "birim belirlenemedi", "birlik aniqlanmadi")
                : profit is null
                ? Tr.T("нет закупочной цены", "сатып алуу баасы жок", "no purchase price",
                       "alış fiyatı yok", "xarid narxi yo'q")
                : Money(profit.Value));
        _profitCaption = (TextBlock)((StackPanel)profitTile.Child!).Children[0];
        _profitValue = (TextBlock)((StackPanel)profitTile.Child!).Children[1];
        _profitPanel = (StackPanel)profitTile.Child!;
        _tileRevenue = revenue;
        if (profit is not null)
            _profitCaption.Text += " " + ApproxCaption();
        panel.Children.Add(profitTile);
        panel.Children.Add(Tile(
            Tr.T("В среднем в день", "Күнүнө орточо", "Average per day", "Günlük ortalama", "Kuniga o'rtacha"),
            MoneyText.Weight(qty / days, "0.##") + (perPack > 1 ? " " + Models.Pos.PackStockText.PiecesWord : "")));
        panel.Children.Add(Tile(
            Tr.T("Остаток", "Калдык", "Stock", "Stok", "Qoldiq"),
            product is null
                ? Tr.T("нет в каталоге", "каталогдо жок", "not in the catalog", "katalogda yok", "katalogda yo'q")
                : Models.Pos.PackStockText.TryFormat(product.Quantity, product.PieceOption) ?? MoneyText.Qty(product.Quantity))); // 2026-12-21 (В-2): «5 уп. + 3 шт», а не «5,75»

        return panel;
    }

    /// <summary>Продажи по месяцам за всю историю: по ним видно, сезонный товар или ровный,
    /// и растёт он или затухает.</summary>
    private Control MonthCard(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> all)
    {
        var byMonth = new double[12];
        foreach (var line in all)
            byMonth[line.SoldAt.ToLocalTime().Month - 1] += line.Quantity * line.UnitPrice;

        var items = new List<(string Label, double Value, string ValueText)>();
        for (var m = 0; m < 12; m++)
            items.Add((MonthShort[m], byMonth[m], Money(byMonth[m])));

        var body = new StackPanel();
        // 2026-10-26, владелец: «РАЗНЫЕ ЦВЕТА в диаграммах» — месяцы это ВРЕМЕННОЙ ряд: полосы одного оттенка, лучший месяц — жёлтым, слабый — приглушённо,
        // текущий — контуром (раньше полосы шли «радугой» по порядку).
        BarChartRenderer.RenderTimeSeriesBars(body, items, DateTime.Today.Month - 1,
            Tr.T("Текущий месяц", "Азыркы ай", "Current month", "Bu ay", "Joriy oy"));
        return Card(Tr.T("Выручка по месяцам (вся история)", "Айлар боюнча түшүм (бүт тарых)",
                         "Revenue by month (all history)", "Aylara göre ciro (tüm geçmiş)",
                         "Oylar bo'yicha tushum (butun tarix)"), body);
    }

    /// <summary>Короткий вывод словами. Цифры выше уже есть — здесь то, ради чего на товар
    /// нажали: хватит ли остатка и когда его берут.</summary>
    private Control AdviceCard(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> all,
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> inPeriod,
        Models.Pos.CatalogProductTileVm? product,
        DateTime from,
        DateTime to)
    {
        var body = new StackPanel { Spacing = 6 };
        var days = Math.Max(1, (to.Date - from.Date).Days + 1);
        var perDay = inPeriod.Sum(l => l.Quantity) / days;
        // 2026-12-21 (приёмка 1.18.15, В-2): остаток товара из упаковки — в упаковках, продажи в день — в штуках; приводим остаток к штукам (иначе срок занижался в «штук в упаковке» раз)
        var perPack = Models.Pos.PackSaleMath.PerPack(product?.PieceOption);

        if (product is not null && perDay > 0)
        {
            var cover = product.Quantity * perPack / perDay;
            body.Children.Add(Line(
                Tr.T("Остатка хватит примерно на", "Калдык болжол менен",
                     "Stock will last about", "Mevcut satış hızıyla stok yaklaşık",
                     "Hozirgi sotuv sur'atida qoldiq taxminan")
                + " " + cover.ToString("0", CultureInfo.InvariantCulture) + " "
                + Tr.T("дн.", "күнгө жетет", "days", "gün", "kunga")
                + " " + Tr.T("при нынешнем темпе продаж.", "(азыркы сатуу ылдамдыгы боюнча).",
                             "at the current sales rate.", "yeter.",
                             "yetadi.")));
        }

        var first = all.Min(l => l.SoldAt).ToLocalTime();
        var last = all.Max(l => l.SoldAt).ToLocalTime();
        body.Children.Add(Line(
            Tr.T("Первая продажа", "Биринчи сатуу", "First sale", "İlk satış", "Birinchi sotuv")
            + ": " + first.ToString("dd.MM.yyyy") + ", "
            + Tr.T("последняя", "акыркысы", "last", "son", "oxirgi")
            + ": " + last.ToString("dd.MM.yyyy") + "."));

        var idle = (DateTime.Now - last).Days;
        if (idle >= 14)
        {
            body.Children.Add(Line(
                Tr.T("Не продавался", "Сатылбаганына", "Not sold for", "Son satıştan bu yana", "Oxirgi")
                + " " + idle.ToString(CultureInfo.InvariantCulture) + " "
                + Tr.T("дн. — проверьте, лежит ли он на месте и не пора ли уценить.",
                       "күн болду — ордунда жатабы, баасын түшүрүү убагы келдиби, текшериңиз.",
                       "days — check that it is still on the shelf and whether it is time to mark it down.",
                       "gün geçti — ürün rafta mı ve indirim zamanı gelmiş mi kontrol edin.",
                       "kun sotilmagan — tokchada borligini tekshiring, balki narxini tushirish kerak.")));
        }

        // «Что это значит» ни о чём не говорило: по заголовку непонятно, что внутри. В карточке
        // лежат две вещи — на сколько хватит остатка и когда товар продавался, — так и назовём.
        return Card(Tr.T("Остаток и сроки", "Калдык жана мөөнөттөр", "Stock and timing",
                         "Stok ve süreler", "Qoldiq va muddatlar"), body);
    }

    /// <summary>Движение остатка: каждая продажа и каждое списание как строка со знаком, а
    /// рядом — сколько товара оставалось после этого события.
    ///
    /// Остаток на каждый момент считается не «по документам», а назад от нынешнего: склад
    /// знает только текущее количество, и честно восстановить прошлое можно лишь обратным
    /// ходом по событиям. Если остаток правили вручную или был приход, строки выше правки
    /// будут смещены — поэтому колонка так и называется, «Остаток после», а не «Было/стало».
    ///
    /// Приходы в эту картину не попадают: локально касса их не хранит, они живут на сервере
    /// в складских документах.</summary>
    private Control MovementCard(
        List<(string ProductId, string ProductName, double Quantity, double UnitPrice, DateTime SoldAt)> sales,
        IReadOnlyList<(double Quantity, string Reason, DateTime CreatedAt)> writeOffs,
        Models.Pos.CatalogProductTileVm? product)
    {
        var events = new List<MovementVm>();
        // 2026-12-21 (приёмка 1.18.15, В-2): остаток товара из упаковки — в упаковках, продажи — в штуках, списания — в упаковках; события и «остаток после» ведём в упаковках, показываем «уп. + шт»
        var perPack = Models.Pos.PackSaleMath.PerPack(product?.PieceOption);
        var packed = perPack > 1;
        string Qty(double v) => packed ? Models.Pos.PackStockText.Format(v, perPack) : MoneyText.Qty(v);
        foreach (var sale in sales)
            events.Add(new MovementVm
            {
                When = sale.SoldAt.ToLocalTime(),
                Kind = Tr.T("Продажа", "Сатуу", "Sale", "Satış", "Sotuv"),
                Delta = -Models.Pos.PackSaleMath.PiecesToPacks(sale.Quantity, perPack),
                PriceText = Money(sale.UnitPrice),
                Note = Money((decimal)sale.Quantity * (decimal)sale.UnitPrice),
            });

        foreach (var writeOff in writeOffs)
            events.Add(new MovementVm
            {
                When = writeOff.CreatedAt.ToLocalTime(),
                Kind = Tr.T("Списание", "Эсептен чыгаруу", "Write-off", "Zayiat", "Hisobdan chiqarish"),
                Delta = -writeOff.Quantity,
                PriceText = "—",
                Note = writeOff.Reason,
            });

        events = events.OrderByDescending(e => e.When).ToList();

        // Идём сверху вниз, то есть от свежего к старому: для верхней строки остаток после
        // события — это то, что на складе сейчас.
        var running = product?.Quantity ?? 0;
        foreach (var item in events)
        {
            item.DeltaText = (item.Delta > 0 ? "+" : "") + Qty(item.Delta);
            item.WhenText = item.When.ToString("dd.MM.yyyy HH:mm");
            item.RestText = product is null ? "—" : Qty(running);
            running -= item.Delta;   // шаг назад во времени
        }

        var body = new StackPanel { Spacing = 6 };
        if (events.Count == 0)
        {
            body.Children.Add(Muted(Tr.T("Движения по этому товару нет.", "Бул товар боюнча кыймыл жок.",
                "No movements for this product.", "Bu ürün için hareket yok.",
                "Bu mahsulot bo'yicha harakat yo'q.")));
            return Card(MovementTitle(), body);
        }

        var soldTotal = Models.Pos.PackSaleMath.PiecesToPacks(sales.Sum(l => l.Quantity), perPack);
        var writtenOff = writeOffs.Sum(w => w.Quantity);
        body.Children.Add(Muted(
            Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi") + ": "
            + Qty(soldTotal)
            + "   ·   " + Tr.T("Списано", "Эсептен чыгарылды", "Written off", "Zayi edilen", "Hisobdan chiqarildi")
            + ": " + Qty(writtenOff)));

        body.Children.Add(Grid(events));
        return Card(MovementTitle(), body);
    }

    private static string MovementTitle() => Tr.T(
        "Движение товара", "Товардын кыймылы", "Product movement", "Ürün hareketi", "Mahsulot harakati");

    /// <summary>Движение остатка и история продаж одной таблицей.
    ///
    /// Сначала это были две карточки подряд, и на реальном товаре они показывали одни и те же
    /// строки: одна с остатком, другая с ценой. Две таблицы с одинаковыми датами читаются как
    /// ошибка — поэтому колонки сведены в одну.</summary>
    private DataGrid Grid(IReadOnlyList<MovementVm> rows)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            MaxHeight = 320,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            ItemsSource = rows,
        };

        void Add(string header, string path, double width, string? sortBy = null)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = header,
                Width = new DataGridLength(width),
                Binding = new Avalonia.Data.Binding(path),
                SortMemberPath = sortBy ?? path, // 2026-12-23 (аудит владельца №4): дата и количество сортируются по значению, а не по тексту
            });
        }

        Add(Tr.T("Когда", "Качан", "When", "Tarih", "Qachon"), nameof(MovementVm.WhenText), 140, nameof(MovementVm.When));
        Add(Tr.T("Событие", "Окуя", "Event", "Olay", "Hodisa"), nameof(MovementVm.Kind), 120);
        Add(Tr.T("Изменение", "Өзгөрүү", "Change", "Değişiklik", "O'zgarish"), nameof(MovementVm.DeltaText), 110, nameof(MovementVm.Delta));
        Add(Tr.T("Цена", "Баасы", "Price", "Fiyat", "Narx"), nameof(MovementVm.PriceText), 120);
        Add(Tr.T("Сумма", "Суммасы", "Amount", "Tutar", "Summa"), nameof(MovementVm.Note), 130);
        Add(Tr.T("Остаток после", "Андан кийинки калдык", "Stock after", "İşlem sonrası stok", "Qoldiq (keyin)"),
            nameof(MovementVm.RestText), 140);

        return grid;
    }

    private TextBlock Muted(string text) => Ink(new ThemedText("NurFontCaption")
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
    }, "BrushTextSoft");

    /// <summary>2026-12-21 (аудит): цвет подписи — живая привязка к кисти темы (меняется вместе с темой), а не разовая кисть.</summary>
    private static T Ink<T>(T block, string brushKey) where T : TextBlock
    {
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable(brushKey));
        return block;
    }

    private sealed class MovementVm
    {
        public DateTime When { get; init; }
        public string WhenText { get; set; } = "";
        public string Kind { get; init; } = "";
        public double Delta { get; init; }
        public string DeltaText { get; set; } = "";
        public string PriceText { get; init; } = "";
        public string RestText { get; set; } = "";
        public string Note { get; init; } = "";
    }

    // ───────────── 2026-12-20: «Общая сводка» / «По партиям» ─────────────

    private static string ApproxCaption() => Tr.T("(по текущей закупке)", "(азыркы сатып алуу боюнча)", "(at the current purchase price)", "(güncel alışa göre)", "(joriy xarid narxi bo'yicha)");

    private static string NoBatchesText() => Tr.T("Партии не ведутся", "Партиялар жүргүзүлбөйт", "Batches are not tracked", "Parti takibi yapılmıyor", "Partiyalar yuritilmaydi");

    /// <summary>Переключатель вида вверху окна — те же кнопки sec-primary / sec-outline, что и «Все / Открытые / Закрытые» в «Мясном отделе».</summary>
    private Control ViewSwitcher()
    {
        _viewSummary.Content = Tr.T("Общая сводка", "Жалпы жыйынтык", "Overall summary", "Genel özet", "Umumiy xulosa");
        _viewBatches.Content = Tr.T("По партиям", "Партиялар боюнча", "By batch", "Partilere göre", "Partiyalar bo'yicha");
        Ink(_viewHint, "BrushTextSoft");
        _viewSummary.Click += (_, _) => SetView(false);
        _viewBatches.Click += (_, _) => SetView(true);
        // пока партии не загрузились (или их нет) «По партиям» недоступно, а рядом — понятная подсказка
        var canTry = _batchesOn && _productId.Length > 0;
        _viewBatches.IsEnabled = false;
        _viewHint.Text = canTry
            ? Tr.T("Загружаем партии…", "Партиялар жүктөлүүдө…", "Loading batches…", "Partiler yükleniyor…", "Partiyalar yuklanmoqda…")
            : NoBatchesText();
        SetView(false, remember: false);
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        _viewSummary.Margin = new Avalonia.Thickness(0, 0, 8, 8);
        _viewBatches.Margin = new Avalonia.Thickness(0, 0, 12, 8);
        _viewHint.Margin = new Avalonia.Thickness(0, 0, 0, 8);
        row.Children.Add(_viewSummary);
        row.Children.Add(_viewBatches);
        row.Children.Add(_viewHint);
        return row;
    }

    private void SetView(bool batches, bool remember = true)
    {
        if (batches && !_viewBatches.IsEnabled)
            batches = false;
        _summaryPanel.IsVisible = !batches;
        _batchesPanel.IsVisible = batches;
        foreach (var (b, on) in new[] { (_viewSummary, !batches), (_viewBatches, batches) })
        {
            b.Classes.Set("sec-primary", on);
            b.Classes.Set("sec-outline", !on);
        }
        if (remember)
            s_lastViewBatches = batches;
    }

    /// <summary>2026-12-23 (аудит владельца №7, п. 10): в истории этого компьютера продаж товара нет (ПК владельца) — продано, выручка и валовая прибыль за период
    /// из серверного отчёта «Товары» (тот же, что ABC). Месяцы и движение по дням сервер по товару не отдаёт — так и написано; сервер не ответил — честная строка.</summary>
    private async Task LoadServerPeriodAsync(bool hasLocal = false)
    {
        _serverPeriodPanel.Children.Clear();
        _serverPeriodPanel.Children.Add(Ink(new ThemedText("NurFontCaption") { Text = Tr.T("Загружаю продажи за период с сервера…", "Мезгилдеги сатуулар серверден жүктөлүүдө…",
            "Loading the period's sales from the server…", "Dönem satışları sunucudan yükleniyor…", "Davr sotuvlari serverdan yuklanmoqda…"), TextWrapping = TextWrapping.Wrap }, "BrushTextSoft"));
        IReadOnlyList<OwnerProductSales.Line>? lines;
        try
        {
            lines = await _serverSales(_from, _to, _serverCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Разбор товара: продажи с сервера не получены ({ex.Message}).", "WARNING");
            lines = null;
        }
        if (_serverCts.IsCancellationRequested)
            return;
        _serverPeriodPanel.Children.Clear();
        _serverPeriodPanel.Children.Add(Ink(new ThemedText("NurFontCaption") { Text = ServerPeriodText(lines, _productId, _from, _to, _showCost, hasLocal), TextWrapping = TextWrapping.Wrap, Name = "ProductServerPeriodText" }, "BrushText"));
    }

    /// <summary>Текст блока «по данным сервера» (вынесен для проверки).</summary>
    internal static string ServerPeriodText(IReadOnlyList<OwnerProductSales.Line>? lines, string productId, DateTime from, DateTime to, bool showCost, bool hasLocal = false)
    {
        var period = from.Date == to.Date ? $"{from:dd.MM.yyyy}" : $"{from:dd.MM}–{to:dd.MM.yyyy}";
        if (lines is null && hasLocal) // 2026-12-23 (аудит владельца №8, п. 7): своя история есть — она ниже, но за период может быть неполной
            return Tr.T("Сервер не ответил — ниже цифры только по истории этого компьютера (могут быть неполными, скидка на весь чек в них не вычтена). Нажмите «Обновить» позже.",
                "Сервер жооп берген жок — төмөндө бул компьютердин тарыхы боюнча гана (толук эмес болушу мүмкүн, бүт чекке арзандатуу кемитилген эмес). Кийинчерээк «Жаңылоо» басыңыз.",
                "The server did not respond — below are figures from this computer's history only (they may be incomplete; the whole-receipt discount is not subtracted). Press “Refresh” later.",
                "Sunucu yanıt vermedi — aşağıdaki rakamlar yalnızca bu bilgisayarın geçmişinden (eksik olabilir, fişin tamamına indirim düşülmedi). Daha sonra «Yenile»ye basın.",
                "Server javob bermadi — quyida faqat shu kompyuter tarixi bo'yicha (to'liq bo'lmasligi mumkin, butun chekka chegirma ayirilmagan). Keyinroq «Yangilash» tugmasini bosing.");
        if (lines is null)
            return Tr.T("Сервер не ответил — продажи за период показать не из чего (своей истории продаж у этого компьютера нет). Нажмите «Обновить» позже.",
                "Сервер жооп берген жок — мезгилдеги сатууларды көрсөтүүгө маалымат жок (бул компьютердин өз сатуу тарыхы жок). Кийинчерээк «Жаңылоо» басыңыз.",
                "The server did not respond — there is nothing to show the period's sales from (this computer has no sales history of its own). Press “Refresh” later.",
                "Sunucu yanıt vermedi — dönem satışlarını gösterecek veri yok (bu bilgisayarın kendi satış geçmişi yok). Daha sonra «Yenile»ye basın.",
                "Server javob bermadi — davr sotuvlarini ko'rsatishga ma'lumot yo'q (bu kompyuterning o'z sotuv tarixi yo'q). Keyinroq «Yangilash»ni bosing.");
        var mine = lines.Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0)
            return Tr.T($"По данным сервера за {period} продаж этого товара нет.", $"Сервердин маалыматы боюнча {period} бул товардын сатуусу жок.",
                $"According to the server, this product had no sales in {period}.", $"Sunucuya göre {period} döneminde bu ürünün satışı yok.", $"Server ma'lumotiga ko'ra {period} davrida bu mahsulot sotilmagan.");
        var qty = mine.Sum(l => l.Quantity);
        var revenue = mine.Sum(l => l.Revenue); // 2026-12-24 (аудит №9): строка сервера уже в decimal
        var qtyText = qty.ToString("0.###", CultureInfo.CurrentCulture);
        var text = Tr.T($"По данным сервера за {period}: продано {qtyText}, выручка {MoneyText.Som(revenue)}",
            $"Сервердин маалыматы боюнча {period}: {qtyText} сатылды, түшүм {MoneyText.Som(revenue)}",
            $"According to the server for {period}: sold {qtyText}, revenue {MoneyText.Som(revenue)}",
            $"Sunucuya göre {period}: satılan {qtyText}, ciro {MoneyText.Som(revenue)}",
            $"Server ma'lumotiga ko'ra {period}: sotildi {qtyText}, tushum {MoneyText.Som(revenue)}");
        // себестоимость — только с правом видеть закупку и когда сервер её посчитал у КАЖДОЙ строки (cogs = 0 у проданного — «не посчитано», общее правило KnownCogs)
        var cogs = mine.Select(l => OwnerReportRules.KnownCogs(l.Cogs, l.Quantity)).ToList();
        if (showCost && cogs.All(c => c is not null))
            text += Tr.T($", валовая прибыль {MoneyText.Som(revenue - cogs.Sum(c => c!.Value))}", $", дүң пайда {MoneyText.Som(revenue - cogs.Sum(c => c!.Value))}",
                $", gross profit {MoneyText.Som(revenue - cogs.Sum(c => c!.Value))}", $", brüt kâr {MoneyText.Som(revenue - cogs.Sum(c => c!.Value))}", $", yalpi foyda {MoneyText.Som(revenue - cogs.Sum(c => c!.Value))}");
        if (hasLocal) // 2026-12-23 (аудит владельца №8, п. 7): главные цифры — эти; плитки ниже — история компьютера (дополнение)
            return text + Tr.T(". Это главные цифры за период (как в отчёте сервера и ABC). Ниже — история этого компьютера: по месяцам и движение товара; её выручка — по цене строки, без скидки на весь чек.",
                ". Бул мезгилдин негизги сандары (сервердин отчёту жана ABC сыяктуу). Төмөндө — бул компьютердин тарыхы: айлар боюнча жана товардын кыймылы; анын түшүмү — сап баасы боюнча, бүт чекке арзандатуусуз.",
                ". These are the main figures for the period (as in the server report and ABC). Below is this computer's history: by month and stock movement; its revenue is at line price, without the whole-receipt discount.",
                ". Bunlar dönemin ana rakamlarıdır (sunucu raporu ve ABC'deki gibi). Aşağıda bu bilgisayarın geçmişi: aylara göre ve ürün hareketi; cirosu satır fiyatıyla, fişin tamamına indirim olmadan.",
                ". Bu davrning asosiy raqamlari (server hisoboti va ABC dagidek). Quyida — shu kompyuter tarixi: oylar bo'yicha va mahsulot harakati; uning tushumi — qator narxida, butun chekka chegirmasiz.");
        return text + Tr.T(". По месяцам и дням сервер продажи товара не отдаёт — они видны только по истории кассы, где товар продавали.",
            ". Айлар жана күндөр боюнча сервер товардын сатуусун бербейт — алар товар сатылган кассанын тарыхында гана көрүнөт.",
            ". The server does not give the product's sales by month and day — they are visible only in the history of the till where it was sold.",
            ". Sunucu ürünün satışlarını ay ve güne göre vermez — yalnızca ürünün satıldığı kasanın geçmişinde görünür.",
            ". Oylar va kunlar bo'yicha server mahsulot sotuvlarini bermaydi — ular faqat mahsulot sotilgan kassa tarixida ko'rinadi.");
    }

    private async Task LoadBatchesAsync()
    {
        if (!_batchesOn || _productId.Length == 0) // 2026-12-23 (аудит владельца №4, п. 7): партии — и без локальной истории (у владельца её почти нет)
            return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var report = await _batchLoader(_productId, _from, _to.AddDays(1), cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
                return;
            ApplyBatchReport(report);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Разбор товара: партии не загружены ({ex.Message}).", "WARNING");
            _viewHint.Text = Tr.T("Партии не загрузились — проверьте связь", "Партиялар жүктөлгөн жок — байланышты текшериңиз", "Batches did not load — check the connection", "Partiler yüklenemedi — bağlantıyı kontrol edin", "Partiyalar yuklanmadi — aloqani tekshiring");
        }
    }

    /// <summary>Партии пришли: заполняем таблицу, включаем «По партиям», а плитку «Прибыль» считаем суммой по партиям.</summary>
    public void ApplyBatchReport(BatchProfitReport report)
    {
        if (report.AccessDenied)
        {
            // 2026-12-21: сервер ответил 403 — цифры скрыты намеренно, из чеков их не достаём
            _viewHint.Text = BatchProfitText.NoRightText();
            return;
        }
        if (report.Rows.Count == 0)
        {
            // 2026-12-21 (приёмка 1.18.15, Н-4): партии включены (окно дошло сюда по их признаку), просто за период по ним продаж нет — не «Партии не ведутся»
            _viewHint.Text = Tr.T("За период продаж по партиям нет", "Мезгил ичинде партиялар боюнча сатуу жок", "No sales by batch in this period", "Bu dönemde partilere göre satış yok", "Bu davrda partiyalar bo'yicha sotuv yo'q");
            return;
        }
        _viewHint.Text = "";
        _viewHint.IsVisible = false;
        _viewBatches.IsEnabled = true;
        FillBatches(report);
        // «Общая сводка»: прибыль по фактической себестоимости партий — но только когда итог по партиям полный (2026-12-20, проверка): нет строки «Без партии»,
        // нет неизвестной себестоимости, чеки не обрезаны и возвраты точные, а выручка отчёта совпадает с выручкой плитки (иначе партии покрывают не все продажи периода).
        if (_showCost && _profitValue is not null && _profitCaption is not null)
        {
            if (report.HasCostedBatches && report.IsComplete && report.TotalProfit is { } profit && Math.Abs(report.TotalRevenue - _tileRevenue) <= 0.01m)
            {
                _profitValue.Text = Money((double)profit);
                _profitCaption.Text = Tr.T("Прибыль (по партиям)", "Пайда (партиялар боюнча)", "Profit (by batch)", "Kâr (partilere göre)", "Foyda (partiyalar bo'yicha)");
            }
            else if (report.FromServer && report.TotalProfit is { } serverProfit && _profitPanel is not null)
            {
                // 2026-12-21: отчёт сервера не совпал с плиткой (в нём есть продажи в долг, нет комплектов и услуг) — плитка прежняя, под ней цифра по партиям
                _profitNote ??= NewTileNote();
                _profitNote.Text = Tr.T($"По партиям: {Money((double)serverProfit)}", $"Партиялар боюнча: {Money((double)serverProfit)}", $"By batch: {Money((double)serverProfit)}", $"Partilere göre: {Money((double)serverProfit)}", $"Partiyalar bo'yicha: {Money((double)serverProfit)}");
                if (!_profitPanel.Children.Contains(_profitNote))
                    _profitPanel.Children.Add(_profitNote);
            }
            else if (report.LinesTotal > 0 && _profitPanel is not null)
            {
                // плитка остаётся прежней (по текущей закупке) — под ней видно, какая часть продаж есть по партиям
                _profitNote ??= NewTileNote();
                _profitNote.Text = Tr.T($"По партиям: {report.LinesWithBatches} из {report.LinesTotal} продаж", $"Партиялар боюнча: {report.LinesWithBatches} / {report.LinesTotal} сатуу",
                    $"By batch: {report.LinesWithBatches} of {report.LinesTotal} sales", $"Partilere göre: {report.LinesTotal} satışın {report.LinesWithBatches} tanesi", $"Partiyalar bo'yicha: {report.LinesTotal} ta sotuvdan {report.LinesWithBatches} tasi");
                if (!_profitPanel.Children.Contains(_profitNote))
                    _profitPanel.Children.Add(_profitNote);
            }
        }
        if (s_lastViewBatches)
            SetView(true, remember: false);
    }

    private static TextBlock NewTileNote() => Ink(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, MaxWidth = 230 }, "BrushTextSoft");

    private sealed class BatchRowVm
    {
        public string DateText { get; init; } = "";
        public string SupplierText { get; init; } = "";
        public string UnitCostText { get; init; } = "";
        public string SoldText { get; init; } = "";
        public string RevenueText { get; init; } = "";
        public string CostText { get; init; } = "";
        public string ProfitText { get; init; } = "";
        public string MarginText { get; init; } = "";
        // 2026-12-23 (аудит владельца №4): числа для сортировки колонок по значению (текст «1 234,00 сом» сортировался как строка)
        public DateTime? Received { get; init; }
        public decimal Sold { get; init; }
        public decimal Revenue { get; init; }
        public decimal? Cost { get; init; }
        public decimal? Profit { get; init; }
        public decimal? Margin { get; init; }
    }

    private void FillBatches(BatchProfitReport report)
    {
        _batchesPanel.Children.Clear();
        var rows = report.Rows.Select(r => new BatchRowVm
        {
            DateText = r.Unassigned ? "—" : r.ReceivedAt is { } d ? d.ToString("dd.MM.yyyy") : "—",
            SupplierText = r.Unassigned
                ? Tr.T("Без партии (до учёта партий)", "Партиясыз (партия эсебине чейин)", "No batch (before batch tracking)", "Partisiz (parti takibinden önce)", "Partiyasiz (partiya hisobigacha)")
                : string.Join(" · ", new[] { r.Supplier, r.LotNo.Length > 0 ? "№ " + r.LotNo : "" }.Where(x => x.Length > 0)) is { Length: > 0 } sup ? sup : "—",
            UnitCostText = BatchProfitText.UnitCost(r, _showCost),
            SoldText = BatchProfitText.Sold(r),
            RevenueText = BatchProfitText.Revenue(r),
            CostText = BatchProfitText.Cost(r, _showCost),
            ProfitText = BatchProfitText.Profit(r, _showCost),
            MarginText = BatchProfitText.Margin(r, _showCost),
            Received = r.Unassigned ? null : r.ReceivedAt,
            Sold = r.QtySold,
            Revenue = r.Revenue,
            Cost = _showCost ? r.Cost : null,
            Profit = _showCost ? r.Profit : null,
            Margin = _showCost ? r.MarginPercent : null,
        }).Cast<object>().ToList();
        _batchRows = rows;

        _batchesPanel.Children.Add(Muted(Tr.T(
            "Себестоимость каждой продажи — по цене её партии. Приход новой партии с другой ценой старые продажи не меняет.",
            "Ар бир сатуунун өздүк баасы — өз партиясынын баасы боюнча. Башка баадагы жаңы партия эски сатууларды өзгөртпөйт.",
            "Each sale is costed at the price of its own batch. A new batch with a different price does not change old sales.",
            "Her satış kendi partisinin fiyatıyla hesaplanır. Farklı fiyatlı yeni parti eski satışları değiştirmez.",
            "Har bir sotuv o'z partiyasining narxi bo'yicha hisoblanadi. Boshqa narxdagi yangi partiya eski sotuvlarni o'zgartirmaydi.")));

        var totals = new WrapPanel();
        totals.Children.Add(Tile(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), MoneyText.Weight(report.TotalQty)));
        totals.Children.Add(Tile(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), report.RevenueUnknown ? "—" : Money((double)report.TotalRevenue)));
        totals.Children.Add(Tile(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"),
            _showCost && report.TotalProfit is { } p ? Money((double)p) : "—"));
        totals.Children.Add(Tile(Tr.T("Маржа", "Маржа", "Margin", "Marj", "Marja"),
            _showCost && report.TotalMarginPercent is { } m ? MoneyText.Weight(m, "0.#") + " %" : "—"));
        _batchesPanel.Children.Add(totals);

        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            MaxHeight = BatchGridMaxHeight(),
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            ItemsSource = rows,
        };
        _batchGrid = grid;
        // 2026-12-23 (аудит владельца №5, адаптивность): ширины — доли (прежние ширины) с нижним пределом: на 800 px сумма прежних 820 px не помещалась,
        // «Маржа» уходила за край таблицы; на широком окне колонки растягиваются как раньше
        void Add(string header, string path, double width, double min, string? sortBy = null)
            => grid.Columns.Add(new DataGridTextColumn { Header = header, Width = new DataGridLength(width, DataGridLengthUnitType.Star), MinWidth = min, Binding = new Avalonia.Data.Binding(path), SortMemberPath = sortBy ?? path });
        // 2026-12-23 (аудит владельца №4): деньги, количество и дата сортируются по значению
        Add(Tr.T("Приход", "Кирүү", "Received", "Giriş", "Kirim"), nameof(BatchRowVm.DateText), 90, 84, nameof(BatchRowVm.Received));
        Add(Tr.T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazuvchi"), nameof(BatchRowVm.SupplierText), 150, 90);
        Add(Tr.T("Закупка", "Сатып алуу", "Cost price", "Alış", "Xarid"), nameof(BatchRowVm.UnitCostText), 90, 84);
        Add(Tr.T("Продано", "Сатылды", "Sold", "Satılan", "Sotildi"), nameof(BatchRowVm.SoldText), 80, 70, nameof(BatchRowVm.Sold));
        Add(Tr.T("Выручка", "Түшүм", "Revenue", "Ciro", "Tushum"), nameof(BatchRowVm.RevenueText), 105, 100, nameof(BatchRowVm.Revenue));
        Add(Tr.T("Себестоимость", "Өздүк баа", "Cost", "Maliyet", "Tannarx"), nameof(BatchRowVm.CostText), 120, 112, nameof(BatchRowVm.Cost));
        Add(Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), nameof(BatchRowVm.ProfitText), 105, 100, nameof(BatchRowVm.Profit));
        Add(Tr.T("Маржа", "Маржа", "Margin", "Marj", "Marja"), nameof(BatchRowVm.MarginText), 80, 70, nameof(BatchRowVm.Margin));
        _batchesPanel.Children.Add(Card(Tr.T("Прибыль по каждой партии за период", "Мезгил ичинде ар бир партия боюнча пайда", "Profit by batch for the period", "Dönem için parti bazında kâr", "Davr uchun har bir partiya bo'yicha foyda"), grid));
        // 2026-12-23 (аудит владельца №6, п. 9): выгрузка таблицы партий в Excel (те же строки и «—», что на экране)
        _batchReport = report;
        var excel = new Button { Content = Tr.T("Выгрузить в Excel", "Excel'ге чыгаруу", "Export to Excel", "Excel'e aktar", "Excel'ga chiqarish"), Name = "BatchesExcel", MinHeight = 44, Padding = new Avalonia.Thickness(16, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
        excel.Click += async (_, _) => await SectionExcelSave.SaveAsync(this, () => _batchReport is { } br ? BatchProfitText.ExportTable(br, _productName, _from, _to, _showCost, _batchNotes) : null).ConfigureAwait(true);
        _batchesPanel.Children.Add(excel);

        // 2026-12-20: подписи под таблицей — обрезано / приблизительно / продажи в долг учтены
        // 2026-12-21 (аудит): под таблицей только то, что к делу. «Комплекты не входят» — если выручка партий меньше плитки, «долг учтён» — если больше (в плитке только оплаченные чеки);
        // остальное — короткая подсказка ⓘ со всплывающим текстом.
        var compare = _tileRevenue;
        _batchNotes = BatchProfitText.Notes(report, compare);
        foreach (var note in _batchNotes)
            _batchesPanel.Children.Add(Muted(note));
        _hintText = BatchProfitText.Hint(report, compare);
        if (_hintText is not null)
        {
            var mark = Ink(new ThemedText("NurFontBody") { Name = "BatchesHint", Text = BatchProfitText.HintMark, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), HorizontalAlignment = HorizontalAlignment.Left }, "BrushTextSoft");
            ToolTip.SetTip(mark, _hintText);
            _batchesPanel.Children.Add(mark);
        }
    }

    // 2026-12-23 (аудит владельца №5, дизайн): деньги — общим форматом MoneyText
    private static string Money(decimal value) => MoneyText.Som(value);

    private static string Money(double value) => MoneyText.Som(value);

    private TextBlock Line(string text) => Ink(new ThemedText("NurFontCaption")
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
    }, "BrushText");

    private Border Tile(string caption, string value)
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(Ink(new ThemedText("NurFontCaption") { Text = caption, TextWrapping = TextWrapping.Wrap, MaxWidth = 230 }, "BrushTextSoft"));
        panel.Children.Add(Ink(new ThemedText("NurFontSubtitle")
        {
            Text = value,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        }, "BrushText"));

        return new Border
        {
            Padding = new Avalonia.Thickness(12, 8),
            Margin = new Avalonia.Thickness(0, 0, 10, 10),
            MinWidth = 150,
            CornerRadius = new Avalonia.CornerRadius(8),
            Background = this.FindResource("BrushPanel") as IBrush ?? Brushes.WhiteSmoke,
            BorderBrush = this.FindResource("BrushBorder") as IBrush ?? Brushes.LightGray,
            BorderThickness = new Avalonia.Thickness(1),
            Child = panel,
        };
    }

    private Border Card(string title, Control body)
    {
        var panel = new StackPanel();
        panel.Children.Add(Ink(new ThemedText("NurFontCaption")
        {
            Text = title,
            FontWeight = FontWeight.SemiBold,
            Margin = new Avalonia.Thickness(0, 0, 0, 6),
        }, "BrushText"));
        panel.Children.Add(body);

        return new Border
        {
            Padding = new Avalonia.Thickness(12),
            CornerRadius = new Avalonia.CornerRadius(8),
            Background = this.FindResource("BrushPanel") as IBrush ?? Brushes.WhiteSmoke,
            BorderBrush = this.FindResource("BrushBorder") as IBrush ?? Brushes.LightGray,
            BorderThickness = new Avalonia.Thickness(1),
            Child = panel,
        };
    }

    /// <summary>2026-12-21 (аудит): предельная высота таблицы «По партиям» — от высоты окна (раньше зашито 360 px и на 1024×600 таблица упиралась в нижний край).
    /// Из окна вычитается всё, что над таблицей и под ней (заголовок, переключатель, плитки, подписи); не меньше 160, чтобы были видны хотя бы 3–4 строки.</summary>
    internal double BatchGridMaxHeight()
    {
        var h = ClientSize.Height > 0 ? ClientSize.Height : Height;
        return Math.Max(160, h - 330);
    }

    private DataGrid? _batchGrid;

    /// <summary>Высота таблицы партий (для проверки).</summary>
    public double BatchGridMaxHeightForTests => _batchGrid?.MaxHeight ?? 0;

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 2026-12-21: окно растянули или сжали — таблица партий подстраивается
        if (change.Property == ClientSizeProperty && _batchGrid is not null)
            _batchGrid.MaxHeight = BatchGridMaxHeight();
    }
}
