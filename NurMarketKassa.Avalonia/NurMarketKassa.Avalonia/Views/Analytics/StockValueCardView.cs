using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Analytics;

/// <summary>2026-12-21 (владелец: «в аналитике добавь себестоимость товара и стоимость с наценкой», «Стоимость остатков», как в мобилке): карточка раздела «Аналитика» программы владельца —
/// сколько денег лежит в остатках: по закупке (себестоимость), по цене продажи (с наценкой), разница = будущая прибыль и наценка %, и то же по категориям (топ-5 и «Все категории»).
/// Расчёт — не здесь, а в <see cref="StockAnalytics"/> (один на вкладку «Склад», выгрузку и эту карточку): в стоимость идут только остатки больше нуля, товар без закупки не входит
/// в закупку и прибыль, минусовые — отдельной строкой. Данные — из каталога кассы (CatalogCacheService.Products), без запроса, работает офлайн; большой каталог считается в фоне.
/// Без права видеть закупку (WarehouseWindow.RevisionShowPurchase) закупка и прибыль — «—». Разметка собрана в коде, как у WarehouseStockAnalyticsView: подписи пересобираются при каждом показе.</summary>
public sealed class StockValueCardView : UserControl
{
    /// <summary>Сколько категорий видно, пока не нажато «Все категории».</summary>
    public const int TopCategories = 5;

    /// <summary>Каталог больше этого — считаем в фоне, чтобы не держать UI-поток.</summary>
    private const int BackgroundThreshold = 3000;

    // 2026-12-22 (аудит, дизайн): размеры шрифта — из ресурсов темы (NurFontBody / NurFontCaption), а не числами; кнопки не ниже 44 (палец на сенсоре)
    private readonly TextBlock _title = ThemeFont(new() { FontWeight = FontWeight.Bold }, "NurFontBody");
    private readonly TextBlock _caption = ThemeFont(new() { TextWrapping = TextWrapping.Wrap }, "NurFontCaption");
    // 2026-12-22 (аудит программы владельца 22.12): «на момент …», откуда цифра и выгрузка в Excel — как в других отчётах
    private readonly TextBlock _asOf = ThemeFont(new() { TextWrapping = TextWrapping.Wrap, Name = "StockValueAsOf" }, "NurFontCaption");
    private readonly Button _export = new() { MinHeight = 44, Padding = new Thickness(12, 0), HorizontalAlignment = HorizontalAlignment.Left, Name = "StockValueExport" };
    private readonly KpiTileGrid _tiles = new() { MinTileWidth = 170, Spacing = 8 };
    private readonly StackPanel _notes = new() { Spacing = 4 };
    private readonly TextBlock _categoriesTitle = ThemeFont(new() { FontWeight = FontWeight.Bold }, "NurFontBody");
    private readonly Grid _categoryGrid = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _toggle = new() { MinHeight = 44, Padding = new Thickness(12, 0), HorizontalAlignment = HorizontalAlignment.Left, Name = "StockValueToggle" }; // 2026-12-22: имя — тест ищет именно эту кнопку, рядом есть «Excel» того же класса

    /// <summary>2026-12-22: кегль из ресурса темы (меняется вместе с темой и масштабом шрифта).</summary>
    private static TextBlock ThemeFont(TextBlock t, string key)
    {
        t.Bind(TextBlock.FontSizeProperty, t.GetResourceObservable(key));
        return t;
    }

    private StockAnalyticsReport? _report;
    private bool _expanded;
    private int _version;

    public StockValueCardView()
    {
        _title.Bind(TextBlock.ForegroundProperty, _title.GetResourceObservable("BrushText"));
        _categoriesTitle.Bind(TextBlock.ForegroundProperty, _categoriesTitle.GetResourceObservable("BrushText"));
        _caption.Bind(TextBlock.ForegroundProperty, _caption.GetResourceObservable("BrushTextSoft"));
        _toggle.Classes.Add("sec-outline");
        _asOf.Bind(TextBlock.ForegroundProperty, _asOf.GetResourceObservable("BrushTextSoft"));
        _export.Classes.Add("sec-outline");
        _export.Click += async (_, _) => await ExportAsync().ConfigureAwait(true);
        _toggle.Click += (_, _) =>
        {
            _expanded = !_expanded;
            if (_report is not null)
                Show(_report);
        };

        var categories = new StackPanel { Spacing = 8, Children = { _categoriesTitle, _categoryGrid, _toggle } };
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Child = categories };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BrushPanel"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("BrushBorder"));

        var root = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        root.Children.Add(_title);
        root.Children.Add(_caption);
        root.Children.Add(_asOf);
        root.Children.Add(_export);
        root.Children.Add(_tiles);
        root.Children.Add(_notes);
        root.Children.Add(card);

        Content = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 12),
        };
    }

    /// <summary>Пересчитать по каталогу кассы и показать. Малый каталог — сразу, большой — в фоне (устаревший результат отбрасывается).</summary>
    // 2026-12-21: без async void (FireAndForgetRatchetTests) — ошибки ловятся внутри RefreshAsync.
    public void Refresh() => _ = RefreshAsync();

    private async System.Threading.Tasks.Task RefreshAsync()
    {
        var all = CatalogCacheService.Products.ToArray();
        var showPurchase = WarehouseWindow.RevisionShowPurchase;
        var version = ++_version;
        try
        {
            var report = all.Length <= BackgroundThreshold
                ? StockAnalytics.Build(all, showPurchase)
                : await System.Threading.Tasks.Task.Run(() => StockAnalytics.Build(all, showPurchase)).ConfigureAwait(true);
            if (version == _version)
                Show(report, all.Length);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Стоимость остатков не посчитана: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Показать готовый расчёт (<paramref name="catalogTotal"/> — сколько товаров в каталоге, для подсказки про пустой каталог).</summary>
    public void Show(StockAnalyticsReport r, int? catalogTotal = null)
    {
        _report = r;
        var dash = "—";

        _title.Text = Tr.T("Стоимость остатков", "Калдыктардын наркы", "Stock value", "Stok değeri", "Qoldiq qiymati");
        _caption.Text = Tr.T(
            "Сколько денег лежит в товаре на складе: по закупке (себестоимость) и по цене продажи (с наценкой). Считаются остатки больше нуля.",
            "Кампадагы товарга канча акча жатат: сатып алуу (өздүк нарк) жана сатуу баасы (кошумча баа менен) боюнча. Нөлдөн чоң калдыктар эсептелет.",
            "How much money sits in the stock: at purchase price (cost) and at sale price (with markup). Only stock above zero is counted.",
            "Depodaki ürünlerde ne kadar para var: alış (maliyet) ve satış fiyatıyla (kâr marjı dahil). Sıfırdan büyük stoklar sayılır.",
            "Ombordagi tovarda qancha pul turibdi: xarid (tannarx) va sotuv narxi (ustama bilan) bo'yicha. Noldan katta qoldiqlar hisoblanadi.");

        _asOf.Text = AsOfText(r);
        _export.Content = Tr.T("Выгрузить в Excel", "Excel'ге жүктөө", "Export to Excel", "Excel'e aktar", "Excel'ga yuklash");
        Avalonia.Automation.AutomationProperties.SetName(_export, _export.Content as string ?? "");
        _export.IsEnabled = r.Positions > 0;

        _tiles.Children.Clear();
        _tiles.Children.Add(WarehouseStockAnalyticsView.Tile(
            Tr.T("По закупке (себестоимость)", "Сатып алуу боюнча (өздүк нарк)", "At purchase (cost)", "Alış (maliyet)", "Xarid bo'yicha (tannarx)"),
            r.PurchaseValue is { } buy ? MoneyText.Som(buy) : dash));
        _tiles.Children.Add(WarehouseStockAnalyticsView.Tile(
            Tr.T("По цене продажи (с наценкой)", "Сатуу баасы боюнча (кошумча баа менен)", "At sale price (with markup)", "Satış fiyatı (kâr marjlı)", "Sotuv narxi bo'yicha (ustama bilan)"),
            MoneyText.Som(r.SaleValue)));
        _tiles.Children.Add(WarehouseStockAnalyticsView.Tile(
            Tr.T("Будущая прибыль", "Келечектеги пайда", "Future profit", "Gelecek kâr", "Kelgusi foyda"),
            r.Markup is { } profit ? MoneyText.Som(profit) : dash,
            r.MarkupPercent is { } pct ? Tr.T("наценка ", "кошумча баа ", "markup ", "kâr marjı ", "ustama ") + (pct > 0 ? "+" : "") + MoneyText.Weight(pct, "0.#") + " %" : null)); // 2026-12-21 (приёмка Н-6): «+» только у положительной — было «+-5 %»

        _notes.Children.Clear();
        if (catalogTotal == 0)
            AddNote(Tr.T("Каталог пуст — товары появятся после загрузки каталога.", "Каталог бош — товарлар каталог жүктөлгөндөн кийин чыгат.", "The catalog is empty — products appear once the catalog loads.", "Katalog boş — ürünler katalog yüklenince görünür.", "Katalog bo'sh — mahsulotlar katalog yuklangach paydo bo'ladi."));
        if (!r.ShowPurchase)
            AddNote(Tr.T("Закупочные цены скрыты: нет права.", "Сатып алуу баалары жашырылган: уруксат жок.", "Purchase prices are hidden: no permission.", "Alış fiyatları gizli: yetki yok.", "Xarid narxlari yashirilgan: ruxsat yo'q."));
        if (r.NoPurchase > 0)
            AddNote(Tr.T($"У {r.NoPurchase} товаров закупка не указана — в закупку и прибыль они не входят.",
                $"{r.NoPurchase} товардын сатып алуу баасы көрсөтүлгөн эмес — алар сатып алууга жана пайдага кирбейт.",
                $"{r.NoPurchase} products have no purchase price — they are left out of cost and profit.",
                $"{r.NoPurchase} ürünün alış fiyatı yok — maliyet ve kâra dahil edilmedi.",
                $"{r.NoPurchase} ta tovarda xarid narxi ko'rsatilmagan — ular xarid va foydaga kirmaydi."));
        if (r.Negative > 0)
            AddNote(Tr.T($"Товаров в минусе: {r.Negative} — в сумму не входят.",
                $"Минуста турган товарлар: {r.Negative} — суммага кирбейт.",
                $"Products with negative stock: {r.Negative} — not included in the totals.",
                $"Eksi stoklu ürünler: {r.Negative} — toplama dahil değil.",
                $"Minusdagi tovarlar: {r.Negative} ta — summaga kirmaydi."));
        _notes.IsVisible = _notes.Children.Count > 0;

        ShowCategories(r);
    }

    /// <summary>2026-12-22 (аудит 22.12, п. 4 топа: «три стоимости остатков без пояснения»): на какой момент и откуда цифра. Здесь — каталог этой кассы по ТЕКУЩЕЙ закупке карточек;
    /// отчёт ТМЗ и «По категориям» берут стоимость с сервера (по партиям), поэтому суммы могут отличаться — так и написано.</summary>
    public static string AsOfText(StockAnalyticsReport r)
    {
        var at = r.BuiltAt.ToString("dd.MM.yyyy HH:mm");
        var synced = CatalogCacheService.LastSyncTime is { } s
            ? (s.Kind == DateTimeKind.Local ? s : DateTime.SpecifyKind(s, DateTimeKind.Utc).ToLocalTime()).ToString("dd.MM HH:mm")
            : null;
        var sync = synced is null ? "" : Tr.T($" (каталог обновлён {synced})", $" (каталог {synced} жаңыртылды)", $" (catalog updated {synced})", $" (katalog {synced} güncellendi)", $" (katalog {synced} yangilandi)");
        return Tr.T($"На момент {at}{sync}. Источник — каталог этой кассы, закупка — текущая цена карточки. Отчёт по ТМЗ и «По категориям» считают стоимость на сервере по партиям — суммы могут отличаться.",
            $"{at} абалы боюнча{sync}. Булагы — ушул кассанын каталогу, сатып алуу — карточканын учурдагы баасы. ТМЗ отчёту жана «Категориялар боюнча» наркты серверде партиялар боюнча эсептейт — суммалар айырмаланышы мүмкүн.",
            $"As of {at}{sync}. Source: this till's catalog, purchase = the card's current price. The inventory report and “By category” value stock on the server by batches — the totals may differ.",
            $"{at} itibarıyla{sync}. Kaynak: bu kasanın kataloğu, alış = kartın güncel fiyatı. Stok raporu ve «Kategorilere göre» değeri sunucuda partilere göre hesaplar — toplamlar farklı olabilir.",
            $"{at} holatiga{sync}. Manba — shu kassa katalogi, xarid — kartochkaning joriy narxi. TMZ hisoboti va «Kategoriyalar bo'yicha» qiymatni serverda partiyalar bo'yicha hisoblaydi — summalar farq qilishi mumkin.");
    }

    private async System.Threading.Tasks.Task ExportAsync()
    {
        if (_report is not { } report || report.Positions == 0)
            return;
        if (!TariffGate.CanUseAnalyticsExport)
        {
            AddNote(TariffGate.AnalyticsExportLockedMessage);
            _notes.IsVisible = true;
            return;
        }
        // 2026-12-22 (повторный аудит 22.12): право сотрудника «Выгрузка отчётов», как у остальных выгрузок
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(TopLevel.GetTopLevel(this) as Window, FuncRights.ExportReports))
            return;
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
                return;
            var shop = ReportShopName.Current;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить отчёт в Excel", "Отчётту Excel форматында сактоо", "Save the report to Excel", "Raporu Excel olarak kaydet", "Hisobotni Excel formatida saqlash"),
                SuggestedFileName = StockAnalyticsExport.SuggestFileName(shop),
                FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
            }).ConfigureAwait(true);
            if (file is null)
                return;
            var path = ExportFileBridge.PathFor(file);
            var note = AsOfText(report);
            await System.Threading.Tasks.Task.Run(() => StockAnalyticsExport.ExportToExcel(path!, report, shop, note)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            AddNote(Tr.T("Отчёт сохранён", "Отчёт сакталды", "Report saved", "Rapor kaydedildi", "Hisobot saqlandi") + $": {path}");
            _notes.IsVisible = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Стоимость остатков»: Excel не сохранён: {ex.Message}", "WARNING");
            AddNote(Tr.T("Не удалось сохранить: ", "Сактоо мүмкүн болгон жок: ", "Couldn't save: ", "Kaydedilemedi: ", "Saqlab bo'lmadi: ") + ServerOutageMonitor.FileFailureText(ex));
            _notes.IsVisible = true;
        }
    }

    private void AddNote(string text)
    {
        var t = ThemeFont(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "NurFontCaption");
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        _notes.Children.Add(t);
    }

    private void ShowCategories(StockAnalyticsReport r)
    {
        // Категории, где нет остатка больше нуля (стоимость 0), в списке не нужны.
        var all = r.Categories.Where(c => c.SaleValue > 0).ToList();
        _categoriesTitle.Text = Tr.T("По категориям", "Категориялар боюнча", "By category", "Kategorilere göre", "Kategoriyalar bo'yicha") + $" ({all.Count})";

        _categoryGrid.Children.Clear();
        _categoryGrid.ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto");
        _categoryGrid.RowDefinitions = new RowDefinitions();
        var shown = _expanded ? all : all.Take(TopCategories).ToList();
        AddRow(0, Tr.T("Категория", "Категория", "Category", "Kategori", "Kategoriya"), Tr.T("Закупка", "Сатып алуу", "Purchase", "Alış", "Xarid"),
            Tr.T("Продажа", "Сатуу", "Sale", "Satış", "Sotuv"), Tr.T("Прибыль", "Пайда", "Profit", "Kâr", "Foyda"), header: true);
        for (var i = 0; i < shown.Count; i++)
        {
            var c = shown[i];
            AddRow(i + 1, c.Name, c.PurchaseValue is { } p ? MoneyText.Som(p) : "—", MoneyText.Som(c.SaleValue), c.Profit is { } pr ? MoneyText.Som(pr) : "—", header: false);
        }

        _toggle.IsVisible = all.Count > TopCategories;
        _toggle.Content = _expanded
            ? Tr.T("Свернуть", "Жыйыштыруу", "Collapse", "Daralt", "Yig'ish")
            : Tr.T("Все категории", "Бардык категориялар", "All categories", "Tüm kategoriler", "Barcha kategoriyalar") + $" ({all.Count})";
        Avalonia.Automation.AutomationProperties.SetName(_toggle, _toggle.Content as string ?? "");
    }

    private void AddRow(int row, string name, string purchase, string sale, string profit, bool header)
    {
        _categoryGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var cells = new[] { name, purchase, sale, profit };
        for (var col = 0; col < cells.Length; col++)
        {
            var t = new TextBlock
            {
                Text = cells[col],
                Margin = new Thickness(col == 0 ? 0 : 16, 4, 0, 4),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
            };
            ThemeFont(t, header ? "NurFontCaption" : "NurFontBody");
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(header ? "BrushTextSoft" : "BrushText"));
            if (col == 0)
                ToolTip.SetTip(t, name);
            Grid.SetRow(t, row);
            Grid.SetColumn(t, col);
            _categoryGrid.Children.Add(t);
        }
    }
}
