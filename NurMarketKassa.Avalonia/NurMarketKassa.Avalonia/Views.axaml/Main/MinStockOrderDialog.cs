using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 2): «Ниже минимума — заказать». Товары с остатком ниже «Минимального остатка» карточки, сгруппированные
/// по поставщику; количество — до минимума (можно править); «Создать заказы» — по одному черновику заказа на отмеченного поставщика (вкладка «Закупки →
/// Заказы поставщикам»), «WhatsApp» и «PDF» — у каждого поставщика. У товаров без поставщика (в карточке не указан, в списках поставщиков не найден) —
/// выбор поставщика вручную. Заказ хранится в журнале закупок этого ПК (PurchasesStore); серверный purchase-orders/ пока не используется.</summary>
public sealed class MinStockOrderDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private const int MaxShownLines = 400;

    private sealed class GroupState
    {
        public MinStockGroup Group = null!;
        public SupplierInfo? Chosen;
        public bool Checked = true;
        public readonly Dictionary<string, double> Qty = new(StringComparer.OrdinalIgnoreCase);
        public PurchaseOrder? Saved;
        public TextBlock Total = null!;
        public TextBlock Status = null!;
        public CheckBox Check = null!;
        public Button WhatsApp = null!;
        public Button Pdf = null!;
    }

    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly TextBlock _note = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _summary = new() { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _create;
    private readonly List<GroupState> _groups = new();
    private List<SupplierInfo> _suppliers = new();
    private bool _loaded;

    /// <summary>Сколько заказов создано/обновлено кнопкой «Создать заказы» (для проверок).</summary>
    public int CreatedOrders { get; private set; }

    public MinStockOrderDialog()
    {
        Title = T("Ниже минимума — заказать", "Минимумдан төмөн — буйрутма берүү", "Below minimum — order", "Minimum altı — sipariş ver", "Minimumdan past — buyurtma berish");
        SectionCards.AsModal(this, 900);
        Use(_note, TextBlock.ForegroundProperty, "BrushTextSoft");
        Use(_summary, TextBlock.ForegroundProperty, "BrushText");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_note);
        panel.Children.Add(_list);
        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Click += (_, _) => Close();
        _create = SectionCards.Primary(T("Создать заказы", "Буйрутмаларды түзүү", "Create orders", "Siparişleri oluştur", "Buyurtmalarni yaratish"));
        _create.Click += (_, _) => CreateOrders();
        Content = SectionCards.Shell(Title, T("Товары, у которых остаток ниже «Минимального остатка» карточки. Количество — сколько не хватает до минимума; его можно поменять.",
                "Калдыгы карточкадагы «Минималдуу калдыктан» төмөн товарлар. Саны — минимумга чейин канча жетишпейт; аны өзгөртүүгө болот.",
                "Products whose stock is below the card's “Minimum stock”. The quantity is what is missing up to the minimum; you can change it.",
                "Stoğu kartın «Asgari stok»unun altında olan ürünler. Miktar — asgariye kadar eksik olan; değiştirebilirsiniz.",
                "Qoldig'i kartadagi «Minimal qoldiq»dan past mahsulotlar. Miqdor — minimumgacha yetishmaydigan; uni o'zgartirish mumkin."),
            panel, SectionCards.Buttons(close, _create), _summary);
        _create.IsEnabled = false;
        ShowText(T("Считаю по остаткам каталога…", "Каталогдун калдыктары боюнча эсептелүүдө…", "Calculating from the catalog stock…", "Katalog stoğundan hesaplanıyor…", "Katalog qoldig'i bo'yicha hisoblanmoqda…"));
    }

    /// <summary>Открыть окно: данные (каталог кассы, поставщики сервера) собираются после показа.</summary>
    public static async Task OpenAsync(Window owner)
    {
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(owner, NurMarketKassa.Services.FuncRights.PurchaseOrders))
            return;
        var dialog = new MinStockOrderDialog();
        dialog.Opened += async (_, _) => await dialog.LoadAsync().ConfigureAwait(true);
        await dialog.ShowDialog(owner).ConfigureAwait(true);
    }

    private async Task LoadAsync()
    {
        if (_loaded)
            return;
        _loaded = true;
        var suppliers = new List<SupplierInfo>();
        SupplierApiService? svc = null;
        try
        {
            svc = new SupplierApiService(App.GetRequiredService<NurMarketApiClient>());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            suppliers = await svc.ListAsync(cts.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"Заказ по минимуму: список поставщиков не получен ({ex.Message}) — товары без поставщика из карточки.", "WARNING");
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Заказ по минимуму: список поставщиков не получен вовремя.", "WARNING");
        }
        var tiles = CatalogCacheService.Products.ToList();
        var low = MinStockOrder.FromTiles(tiles, suppliers);
        IReadOnlyDictionary<string, SupplierInfo>? byProduct = null;
        if (svc is not null && suppliers.Count > 0 && low.Any(p => p.SupplierId.Length == 0))
            byProduct = await SupplierByProductAsync(svc, suppliers, low.Where(p => p.SupplierId.Length == 0).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)).ConfigureAwait(true);
        var data = ShopAutomationSettings.Current;
        var rules = data.PlanPackRules ? PlannerV2Math.RulesFrom(data) : null;
        var groups = MinStockOrder.Build(MinStockOrder.FromTiles(tiles, suppliers, byProduct), rules);
        PosLogger.Log($"Заказ по минимуму: товаров ниже минимума {low.Count}, поставщиков в заказе {groups.Count(g => g.HasSupplier)}, без поставщика {groups.Where(g => !g.HasSupplier).Sum(g => g.Lines.Count)}.", "STOCK");
        SetData(groups, suppliers);
    }

    /// <summary>Поставщик товара для тех, у кого он не указан в карточке: 2026-12-07 — по последнему приходу (products/last-suppliers/, один запрос);
    /// сервер этого не умеет — по спискам товаров поставщиков (suppliers/{id}/products/): не больше 40 поставщиков, по 4 запроса сразу, всё не дольше 25 с;
    /// не ответил — товар остаётся «Без поставщика».</summary>
    internal static async Task<Dictionary<string, SupplierInfo>> SupplierByProductAsync(SupplierApiService svc, IReadOnlyList<SupplierInfo> suppliers, HashSet<string> wanted)
    {
        var map = new Dictionary<string, SupplierInfo>(StringComparer.OrdinalIgnoreCase);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            if (await svc.GetLastSuppliersAsync(wanted, cts.Token).ConfigureAwait(true) is { } last)
            {
                foreach (var (product, supplierId) in last)
                    if (suppliers.FirstOrDefault(s => string.Equals(s.Id, supplierId, StringComparison.OrdinalIgnoreCase)) is { } found)
                        map[product] = found;
                return map;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Заказ по минимуму: последний поставщик не получен ({ex.GetType().Name}).", "WARNING");
        }
        using var gate = new SemaphoreSlim(4);
        var tasks = suppliers.Take(40).Select(async supplier =>
        {
            await gate.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                var products = await svc.GetProductsAsync(supplier.Id, cts.Token).ConfigureAwait(false);
                return (supplier, products);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Заказ по минимуму: товары поставщика «{supplier.Name}» не получены ({ex.GetType().Name}).", "WARNING");
                return (supplier, new List<SupplierProduct>());
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        try
        {
            foreach (var (supplier, products) in await Task.WhenAll(tasks).ConfigureAwait(true))
                foreach (var p in products.Where(p => wanted.Contains(p.Id)))
                    map.TryAdd(p.Id, supplier);
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Заказ по минимуму: списки товаров поставщиков не получены вовремя.", "WARNING");
        }
        return map;
    }

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) => target.Bind(property, (target is Control own ? own : this).GetResourceObservable(key));

    private void ShowText(string text)
    {
        _list.Children.Clear();
        _list.Children.Add(SectionCards.Empty(this, text));
    }

    private void Note(string text)
    {
        _note.Text = text;
        _note.IsVisible = text.Length > 0;
    }

    // ------------------------------------------------------------------ данные и список

    /// <summary>Показать готовые группы (и поставщиков для ручного выбора). Вызывается после загрузки; тесты вызывают сами.</summary>
    public void SetData(IReadOnlyList<MinStockGroup> groups, IReadOnlyList<SupplierInfo> suppliers)
    {
        _suppliers = suppliers.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _groups.Clear();
        foreach (var g in groups)
        {
            var state = new GroupState { Group = g };
            if (g.SupplierId.Length > 0)
                state.Chosen = _suppliers.FirstOrDefault(s => s.Id == g.SupplierId) ?? new SupplierInfo(g.SupplierId, g.SupplierName, "", "", "", "", "", "", "", "", null);
            foreach (var l in g.Lines)
                state.Qty[l.Product.Id] = l.Qty;
            _groups.Add(state);
        }
        Render();
    }

    public int GroupCount => _groups.Count;

    private void Render()
    {
        _list.Children.Clear();
        if (_groups.Count == 0)
        {
            _summary.Text = "";
            _create.IsEnabled = false;
            ShowText(T("Товаров ниже минимального остатка нет. Минимум задаётся в карточке товара («Минимальный остаток»).",
                "Минималдуу калдыктан төмөн товар жок. Минимум товардын карточкасында коюлат («Минималдуу калдык»).",
                "No products below the minimum stock. The minimum is set in the product card (“Minimum stock”).",
                "Asgari stoğun altında ürün yok. Asgari değer ürün kartında ayarlanır («Asgari stok»).",
                "Minimal qoldiqdan past mahsulot yo'q. Minimum mahsulot kartasida belgilanadi («Minimal qoldiq»)."));
            return;
        }
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(4, 0, 0, 0) };
        var heads = new[]
        {
            T("Товар", "Товар", "Product", "Ürün", "Mahsulot"), T("Остаток / минимум", "Калдык / минимум", "Stock / minimum", "Stok / asgari", "Qoldiq / minimum"),
            T("Цена закупки", "Сатып алуу баасы", "Purchase price", "Alış fiyatı", "Xarid narxi"), T("Заказать", "Буйрутма", "Order", "Sipariş", "Buyurtma"),
        };
        for (var i = 0; i < heads.Length; i++)
        {
            var t = new TextBlock { Text = heads[i], FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0), TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right };
            Use(t, TextBlock.ForegroundProperty, "BrushTextSoft");
            Grid.SetColumn(t, i);
            head.Children.Add(t);
        }
        _list.Children.Add(head);
        var shown = 0;
        foreach (var gs in _groups)
            _list.Children.Add(GroupCard(gs, ref shown));
        if (_groups.Sum(g => g.Group.Lines.Count) > shown)
        {
            var all = _groups.Sum(g => g.Group.Lines.Count);
            var more = SectionCards.Empty(this, T($"Показано {shown} товаров из {all}. Остальные смотрите в «Склад → Заканчивается».",
                $"{all} товардун {shown} көрсөтүлдү. Калгандарын «Кампа → Түгөнүп баратат» бөлүмүнөн караңыз.",
                $"Showing {shown} of {all} products. See the rest in “Warehouse → Running low”.",
                $"{all} üründen {shown} gösteriliyor. Kalanları «Depo → Tükenmek üzere» bölümünde görün.",
                $"{all} mahsulotdan {shown} ko'rsatildi. Qolganlarini «Ombor → Tugab bormoqda» bo'limida ko'ring."));
            _list.Children.Add(more);
        }
        UpdateSummary();
    }

    private static string Columns => "*,130,110,110";

    private Control GroupCard(GroupState gs, ref int shown)
    {
        var g = gs.Group;
        var card = new StackPanel();
        // Шапка: галочка, название (у «Без поставщика» — выбор), «WhatsApp», «PDF».
        gs.Check = new CheckBox { IsChecked = gs.Checked, MinHeight = 44, MinWidth = 44, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(gs.Check, T("Создать заказ этому поставщику", "Бул жеткирүүчүгө буйрутма түзүү", "Create an order for this supplier", "Bu tedarikçiye sipariş oluştur", "Shu yetkazib beruvchiga buyurtma yaratish"));
        gs.Check.IsCheckedChanged += (_, _) =>
        {
            gs.Checked = gs.Check.IsChecked == true;
            UpdateSummary();
        };
        var who = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
        var name = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        Use(name, TextBlock.ForegroundProperty, "BrushText");
        who.Children.Add(name);
        gs.Total = new ThemedText("NurFontCaption") { TextTrimming = TextTrimming.CharacterEllipsis };
        Use(gs.Total, TextBlock.ForegroundProperty, "BrushTextSoft");
        who.Children.Add(gs.Total);
        gs.Status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Use(gs.Status, TextBlock.ForegroundProperty, "BrushSuccess");
        who.Children.Add(gs.Status);
        if (g.SupplierId.Length == 0)
        {
            name.Text = g.SupplierName.Length > 0
                ? T($"«{g.SupplierName}» — нет в списке поставщиков", $"«{g.SupplierName}» — жеткирүүчүлөр тизмесинде жок", $"“{g.SupplierName}” — not in the supplier list", $"«{g.SupplierName}» — tedarikçi listesinde yok", $"«{g.SupplierName}» — yetkazib beruvchilar ro'yxatida yo'q")
                : T("Без поставщика", "Жеткирүүчүсүз", "No supplier", "Tedarikçisiz", "Yetkazib beruvchisiz");
            var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44, PlaceholderText = T("Выберите поставщика", "Жеткирүүчүнү тандаңыз", "Choose a supplier", "Tedarikçi seçin", "Yetkazib beruvchini tanlang") };
            Avalonia.Automation.AutomationProperties.SetName(pick, T("Поставщик для этих товаров", "Бул товарлар үчүн жеткирүүчү", "Supplier for these products", "Bu ürünler için tedarikçi", "Shu mahsulotlar uchun yetkazib beruvchi"));
            pick.ItemsSource = _suppliers.Select(s => s.Name).ToList();
            pick.SelectionChanged += (_, _) =>
            {
                gs.Chosen = pick.SelectedIndex >= 0 && pick.SelectedIndex < _suppliers.Count ? _suppliers[pick.SelectedIndex] : null;
                UpdateGroup(gs);
                UpdateSummary();
            };
            who.Children.Add(pick);
        }
        else
            name.Text = g.SupplierName.Length > 0 ? g.SupplierName : gs.Chosen?.Name ?? "";
        gs.WhatsApp = SectionCards.Secondary("WhatsApp");
        gs.WhatsApp.Margin = new Thickness(0, 0, 8, 0);
        gs.WhatsApp.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(gs.WhatsApp, T("Сохранить заказ и отправить поставщику в WhatsApp", "Буйрутманы сактап, жеткирүүчүгө WhatsApp аркылуу жөнөтүү", "Save the order and send it to the supplier via WhatsApp", "Siparişi kaydedip tedarikçiye WhatsApp ile gönder", "Buyurtmani saqlab, yetkazib beruvchiga WhatsApp orqali yuborish"));
        gs.WhatsApp.Click += (_, _) => Act(gs, "whatsapp");
        gs.Pdf = SectionCards.Secondary("PDF");
        gs.Pdf.VerticalAlignment = VerticalAlignment.Center;
        Avalonia.Automation.AutomationProperties.SetName(gs.Pdf, T("Сохранить заказ и выгрузить в PDF", "Буйрутманы сактап, PDFке чыгаруу", "Save the order and export it to PDF", "Siparişi kaydedip PDF'e aktar", "Buyurtmani saqlab, PDFga chiqarish"));
        gs.Pdf.Click += (_, _) => Act(gs, "pdf");
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(8, 6, 8, 6) };
        header.Children.Add(gs.Check);
        Grid.SetColumn(who, 1);
        header.Children.Add(who);
        Grid.SetColumn(gs.WhatsApp, 2);
        header.Children.Add(gs.WhatsApp);
        Grid.SetColumn(gs.Pdf, 3);
        header.Children.Add(gs.Pdf);
        var headBox = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        Use(headBox, Border.BackgroundProperty, "BrushPanelSoft");
        Use(headBox, Border.BorderBrushProperty, "BrushBorder");
        card.Children.Add(headBox);

        foreach (var line in g.Lines)
        {
            if (shown >= MaxShownLines)
                break;
            shown++;
            card.Children.Add(Row(gs, line));
        }
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = card };
        Use(frame, Border.BackgroundProperty, "BrushPanel");
        Use(frame, Border.BorderBrushProperty, "BrushBorder");
        UpdateGroup(gs);
        return frame;
    }

    private Control Row(GroupState gs, MinStockLine line)
    {
        var p = line.Product;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 4, 8, 4), MinHeight = 52 };
        var who = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var title = new ThemedText("NurFontBody") { Text = p.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        Use(title, TextBlock.ForegroundProperty, "BrushText");
        who.Children.Add(title);
        var code = string.Join(" · ", new[] { p.Barcode, p.Code }.Where(x => x.Length > 0));
        if (code.Length > 0)
        {
            var c = new TextBlock { Text = code, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            Use(c, TextBlock.ForegroundProperty, "BrushTextSoft");
            who.Children.Add(c);
        }
        grid.Children.Add(who);
        var unit = p.Unit.Length > 0 ? p.Unit : "шт";
        var stock = new TextBlock { Text = $"{Q(p.Stock)} / {Q(p.MinQuantity)} {unit}", FontSize = 13.5, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), TextWrapping = TextWrapping.Wrap };
        Use(stock, TextBlock.ForegroundProperty, p.Stock <= 0 ? "BrushDanger" : "BrushText");
        Grid.SetColumn(stock, 1);
        grid.Children.Add(stock);
        var price = new TextBlock { Text = p.PurchasePrice > 0 ? MoneyText.Som(p.PurchasePrice) : "—", FontSize = 13.5, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), TextWrapping = TextWrapping.Wrap };
        Use(price, TextBlock.ForegroundProperty, "BrushText");
        Grid.SetColumn(price, 2);
        grid.Children.Add(price);
        var box = new TextBox
        {
            Text = Q(gs.Qty.GetValueOrDefault(p.Id)), Watermark = "0", Height = 40, MinHeight = 40, FontSize = 14, HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        box.Classes.Add("num");
        Avalonia.Automation.AutomationProperties.SetName(box, T("Заказать", "Буйрутма", "Order", "Sipariş", "Buyurtma") + " " + p.Name);
        box.TextChanged += (_, _) =>
        {
            var t = (box.Text ?? "").Trim().Replace(" ", "").Replace(',', '.');
            if (t.Length == 0)
                gs.Qty[p.Id] = 0;
            else if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 1e9)
                gs.Qty[p.Id] = MinStockOrder.NormalizeQty(v);
            else
                return;
            UpdateGroup(gs);
            UpdateSummary();
        };
        box.GotFocus += (_, _) => box.SelectAll();
        Grid.SetColumn(box, 3);
        grid.Children.Add(box);
        var row = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = grid };
        Use(row, Border.BorderBrushProperty, "BrushBorder");
        return row;
    }

    private static string Q(double v) => v.ToString("0.###", PurchasesWindow.Ru);

    // ------------------------------------------------------------------ итоги

    private static double GroupTotal(GroupState gs) => MinStockOrder.Total(gs.Group, gs.Qty);

    private static int GroupPositions(GroupState gs) => MinStockOrder.Positions(gs.Group, gs.Qty);

    /// <summary>Группа готова к заказу: поставщик известен и есть хотя бы одна строка с количеством.</summary>
    private bool Ready(GroupState gs) => gs.Chosen is not null && GroupPositions(gs) > 0;

    private void UpdateGroup(GroupState gs)
    {
        if (gs.Total is null)
            return;
        gs.Total.Text = T($"{GroupPositions(gs)} поз. · {MoneyText.Som(GroupTotal(gs))}", $"{GroupPositions(gs)} поз. · {MoneyText.Som(GroupTotal(gs))}", $"{GroupPositions(gs)} items · {MoneyText.Som(GroupTotal(gs))}",
            $"{GroupPositions(gs)} kalem · {MoneyText.Som(GroupTotal(gs))}", $"{GroupPositions(gs)} pozitsiya · {MoneyText.Som(GroupTotal(gs))}");
        gs.WhatsApp.IsEnabled = Ready(gs);
        gs.Pdf.IsEnabled = Ready(gs);
    }

    private void UpdateSummary()
    {
        var ready = _groups.Where(g => g.Checked && Ready(g)).ToList();
        var total = ready.Sum(GroupTotal);
        _summary.Text = T($"К заказу: {ready.Count} из {_groups.Count} поставщиков · {ready.Sum(GroupPositions)} поз. · {MoneyText.Som(total)}",
            $"Буйрутмага: {ready.Count} / {_groups.Count} жеткирүүчү · {ready.Sum(GroupPositions)} поз. · {MoneyText.Som(total)}",
            $"To order: {ready.Count} of {_groups.Count} suppliers · {ready.Sum(GroupPositions)} items · {MoneyText.Som(total)}",
            $"Siparişe: {ready.Count} / {_groups.Count} tedarikçi · {ready.Sum(GroupPositions)} kalem · {MoneyText.Som(total)}",
            $"Buyurtmaga: {ready.Count} / {_groups.Count} yetkazib beruvchi · {ready.Sum(GroupPositions)} pozitsiya · {MoneyText.Som(total)}");
        _create.IsEnabled = ready.Count > 0;
    }

    // ------------------------------------------------------------------ заказы

    /// <summary>Сохранить заказ группы (повторное нажатие обновляет тот же заказ, а не создаёт второй).</summary>
    private PurchaseOrder? SaveGroup(GroupState gs)
    {
        if (!Ready(gs))
        {
            Note(T("Выберите поставщика и впишите количество хотя бы у одного товара.", "Жеткирүүчүнү тандап, жок дегенде бир товардын санын жазыңыз.",
                "Choose a supplier and enter a quantity for at least one product.", "Tedarikçi seçin ve en az bir ürünün miktarını girin.", "Yetkazib beruvchini tanlang va kamida bitta mahsulot miqdorini kiriting."));
            return null;
        }
        var draft = MinStockOrder.ToOrder(gs.Group, gs.Chosen, gs.Qty, PosApp.CurrentUserDisplayName ?? "");
        PurchaseOrder order;
        if (gs.Saved is { } saved)
        {
            saved.Lines = draft.Lines;
            order = saved;
        }
        else
            order = draft;
        order = PurchasesStore.SaveOrder(order);
        gs.Saved = order;
        gs.Status.Text = T($"Заказ {order.Number} сохранён — «Закупки → Заказы поставщикам»", $"{order.Number} буйрутмасы сакталды — «Сатып алуулар → Жеткирүүчүлөргө буйрутмалар»",
            $"Order {order.Number} saved — “Purchases → Supplier orders”", $"{order.Number} siparişi kaydedildi — «Satın alma → Tedarikçi siparişleri»", $"{order.Number} buyurtma saqlandi — «Xaridlar → Buyurtmalar»");
        gs.Status.IsVisible = true;
        PosLogger.Log($"Заказ по минимуму: заказ {order.Number} «{order.SupplierName}» сохранён ({order.Lines.Count} поз., {order.Total:0.00}).", "INFO");
        return order;
    }

    /// <summary>«Создать заказы»: по одному черновику на каждого отмеченного поставщика с известным поставщиком и количеством.</summary>
    private void CreateOrders()
    {
        var made = 0;
        foreach (var gs in _groups.Where(g => g.Checked && Ready(g)))
            if (SaveGroup(gs) is not null)
                made++;
        CreatedOrders += made;
        var skipped = _groups.Count(g => g.Checked && !Ready(g));
        Note(T($"Создано заказов: {made}. Они во вкладке «Закупки → Заказы поставщикам» — проверьте и отправьте.", $"Түзүлгөн буйрутмалар: {made}. Алар «Сатып алуулар → Жеткирүүчүлөргө буйрутмалар» өтмөгүндө — текшерип жөнөтүңүз.",
                $"Orders created: {made}. They are in “Purchases → Supplier orders” — review and send.", $"Oluşturulan sipariş: {made}. «Satın alma → Tedarikçi siparişleri» sekmesinde — kontrol edip gönderin.",
                $"Yaratilgan buyurtmalar: {made}. Ular «Xaridlar → Buyurtmalar» bo'limida — tekshirib yuboring.")
            + (skipped > 0 ? " " + T($"Пропущено без поставщика или количества: {skipped}.", $"Жеткирүүчүсүз же санысыз өткөрүлдү: {skipped}.", $"Skipped without a supplier or quantity: {skipped}.", $"Tedarikçisiz veya miktarsız atlandı: {skipped}.", $"Yetkazib beruvchisiz yoki miqdorsiz o'tkazib yuborildi: {skipped}.") : ""));
    }

    private async void Act(GroupState gs, string then)
    {
        if (SaveGroup(gs) is not { } order || gs.Chosen is not { } supplier)
            return;
        var docLines = order.Lines.Select(l => new PurchaseDocs.DocLine(l.Name, l.Unit, l.Qty, l.Price)).ToList();
        if (then == "whatsapp")
        {
            PurchaseDocs.OpenWhatsApp(supplier.Phone, PurchaseDocs.OrderText(supplier.Name, order.Number, order.CreatedAt, docLines, order.Note));
            PurchasesStore.SetOrderStatus(order.Id, "sent");
            Note(T($"Заказ {order.Number} сохранён и открыт в WhatsApp — отметили «Отправлен».", $"{order.Number} буйрутмасы сакталып, WhatsApp'та ачылды — «Жөнөтүлдү» деп белгиленди.",
                $"Order {order.Number} saved and opened in WhatsApp — marked “Sent”.", $"{order.Number} siparişi kaydedildi ve WhatsApp'ta açıldı — «Gönderildi».", $"{order.Number} buyurtma saqlandi va WhatsApp'da ochildi — «Yuborildi»."));
        }
        else
        {
            var (path, error) = await PurchaseDocs.SavePdfAsync(PurchaseDocs.Build(this, "order", new PurchaseDocs.Party(supplier.Name, supplier.Phone, supplier.Inn, supplier.Address),
                order.Number, order.CreatedAt, docLines, order.Note), PurchaseDocs.FileName("order", supplier.Name, order.Number, order.CreatedAt)).ConfigureAwait(true);
            Note(path is not null
                ? T($"Заказ {order.Number} сохранён, PDF: {path}", $"{order.Number} буйрутмасы сакталды, PDF: {path}", $"Order {order.Number} saved, PDF: {path}", $"{order.Number} kaydedildi, PDF: {path}", $"{order.Number} saqlandi, PDF: {path}")
                : T("PDF не сохранён: ", "PDF сакталган жок: ", "PDF not saved: ", "PDF kaydedilemedi: ", "PDF saqlanmadi: ") + error);
        }
    }

    // ------------------------------------------------------------------ наружу для проверок

    public string SummaryText => _summary.Text ?? "";
    public string NoteText => _note.Text ?? "";
    public bool CanCreate => _create.IsEnabled;
    public void CreateOrdersForTests() => CreateOrders();
    public void ChooseSupplierForTests(int group, SupplierInfo supplier)
    {
        _groups[group].Chosen = supplier;
        UpdateGroup(_groups[group]);
        UpdateSummary();
    }
    public void SetQtyForTests(int group, string productId, double qty)
    {
        _groups[group].Qty[productId] = qty;
        UpdateGroup(_groups[group]);
        UpdateSummary();
    }
}
