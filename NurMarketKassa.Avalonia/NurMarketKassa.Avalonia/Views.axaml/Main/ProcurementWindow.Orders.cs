using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», п. 5.1, вкладка 1): «Что заказать» — карточки поставщиков, строки со значками и «Почему столько?», выбор по минимальной сумме,
/// «Создать черновик заказа», «Отправить заказ» (WhatsApp), «Заказ не привезли».</summary>
public sealed partial class ProcurementWindow
{
    // Колонки таблицы строк: товар | есть / в пути | хватит на | заказать | цена | сумма (цена и сумма — только с правом на закупку).
    private string Columns => _canSeePurchase() ? "*,96,100,108,88,100" : "*,96,100,108";

    private sealed class CardRefs
    {
        public required ProcurementSupplierSession Session;
        public required TextBlock Total;
        public required TextBlock Stat;
        public required Button Draft;
        public required Button Send;
        public TextBlock? ShortText;
        public ProgressBar? Bar;
        public TextBlock Result = null!;
        public readonly Dictionary<ProcurementRow, TextBlock> Sums = new();
    }

    private readonly List<CardRefs> _cards = [];
    private TextBlock _summary = new ThemedText("NurFontBody");

    private void RenderOrders()
    {
        var snap = _snapshot!;
        _cards.Clear();
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var collect = SectionCards.Secondary(T("Собрать заказы", "Заказдарды чогултуу", "Collect orders", "Siparişleri topla", "Buyurtmalarni yig'ish"));
        collect.Margin = new Thickness(0, 0, 12, 0);
        collect.VerticalAlignment = VerticalAlignment.Center;
        collect.Click += async (_, _) => await LoadAsync(true).ConfigureAwait(true);
        AutomationProperties.SetName(collect, T("Пересчитать план закупки заново", "Сатып алуу планын кайра эсептөө", "Recalculate the purchase plan", "Satın alma planını yeniden hesapla", "Xarid rejasini qayta hisoblash"));
        top.Children.Add(collect);
        _summary = Strong(new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_summary, 1);
        top.Children.Add(_summary);
        _content.Children.Add(top);
        foreach (var note in snap.Notes)
            _content.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = note, TextWrapping = TextWrapping.Wrap }));

        RenderOverdue(snap);

        if (_sentNotice)
            _content.Children.Add(Colored(new ThemedText("NurFontBody") { Text = _status.Text, TextWrapping = TextWrapping.Wrap }, "BrushSuccess"));
        if (_sessions.Count == 0)
        {
            _content.Children.Add(SectionCards.Empty(this, T("Заказывать сейчас нечего: остатков хватает на срок поставки и до следующего заказа. Срок поставки и «заказываю раз в X дней» задаются во вкладке «Настройки».",
                "Азыр заказ берүүчү эч нерсе жок: калдык жеткирүү мөөнөтүнө жана кийинки заказга чейин жетет. Жеткирүү мөөнөтү жана «X күндө бир заказ беребиз» «Жөндөөлөр» өтмөгүндө коюлат.",
                "Nothing to order now: the stock lasts through the delivery time and until the next order. Delivery time and “I order every X days” are set in the “Settings” tab.",
                "Şu an sipariş edilecek bir şey yok: stok teslimat süresi ve sonraki siparişe kadar yeter. Teslimat süresi ve «X günde bir sipariş veriyorum» «Ayarlar» sekmesinde belirlenir.",
                "Hozir buyurtma qilinadigan narsa yo'q: qoldiq yetkazish muddati va keyingi buyurtmagacha yetadi. Yetkazish muddati va «X kunda bir buyurtma beraman» «Sozlamalar» yorlig'ida belgilanadi.")));
            UpdateSummary();
            return;
        }
        foreach (var s in _sessions)
            _content.Children.Add(SupplierCard(s));
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var active = _sessions.Where(s => s.Positions > 0).ToList();
        var crit = active.Sum(s => s.CriticalCount);
        var total = active.Sum(s => s.Total);
        var money = _canSeePurchase() ? " " + T($"на {MoneyText.Som(total)}", $"{MoneyText.Som(total)} суммасына", $"for {MoneyText.Som(total)}", $"{MoneyText.Som(total)} tutarında", $"{MoneyText.Som(total)} summasiga") : "";
        _summary.Text = active.Count == 0
            ? T("Пока всё в порядке — заказывать нечего.", "Азырынча баары тартипте — заказ берүүчү эч нерсе жок.", "All fine for now — nothing to order.", "Şimdilik her şey yolunda — sipariş edilecek bir şey yok.", "Hozircha hammasi joyida — buyurtma qilinadigan narsa yo'q.")
            : T($"Пора заказать у {active.Count} поставщиков{money}", $"{active.Count} жеткирүүчүдөн заказ берүү убактысы{money}", $"Time to order from {active.Count} suppliers{money}", $"{active.Count} tedarikçiden sipariş zamanı{money}", $"{active.Count} yetkazib beruvchidan buyurtma vaqti{money}")
              + (crit > 0 ? T($" · критичных позиций: {crit}", $" · критикалык позиция: {crit}", $" · critical items: {crit}", $" · kritik kalem: {crit}", $" · kritik pozitsiya: {crit}") : "");
    }

    // ------------------------------------------------------------------ «Заказ не привезли»

    private void RenderOverdue(ProcurementSnapshot snap)
    {
        var overdue = ProcurementWorkflow.NotDelivered(PurchasesStore.Orders(), id => snap.Terms.TryGetValue(id, out var t) ? t.LeadDays : 0, snap.NowLocal.Date);
        foreach (var item in overdue.Take(8))
        {
            var order = item.Order;
            var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10) };
            box.Bind(Border.BackgroundProperty, box.GetResourceObservable("BrushWarningSoft"));
            box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("BrushWarning"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = Colored(new ThemedText("NurFontBody")
            {
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold,
                Text = T($"Заказ {order.Number} от «{order.SupplierName}» не принят (ждали {item.ExpectedDate:dd.MM})", $"«{order.SupplierName}» жеткирүүчүсүнөн {order.Number} заказы кабыл алынган жок ({item.ExpectedDate:dd.MM} күтүлгөн)",
                    $"Order {order.Number} from “{order.SupplierName}” was not received (expected {item.ExpectedDate:dd.MM})", $"«{order.SupplierName}» firmasının {order.Number} siparişi teslim alınmadı ({item.ExpectedDate:dd.MM} bekleniyordu)",
                    $"«{order.SupplierName}» ning {order.Number} buyurtmasi qabul qilinmadi ({item.ExpectedDate:dd.MM} kutilgan edi)"),
            }, "BrushText");
            grid.Children.Add(text);
            var buttons = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var ask = SectionCards.Secondary("WhatsApp");
            ask.Margin = new Thickness(8, 0, 0, 0);
            ask.Click += (_, _) => _openWhatsApp(order.SupplierPhone, T($"Здравствуйте! Подскажите, где наш заказ {order.Number} от {order.CreatedAt:dd.MM.yyyy}? Ждали {item.ExpectedDate:dd.MM}.",
                $"Саламатсызбы! {order.CreatedAt:dd.MM.yyyy} күнкү {order.Number} заказыбыз кайда? {item.ExpectedDate:dd.MM} күтүп жаттык.", $"Hello! Where is our order {order.Number} of {order.CreatedAt:dd.MM.yyyy}? We expected it on {item.ExpectedDate:dd.MM}.",
                $"Merhaba! {order.CreatedAt:dd.MM.yyyy} tarihli {order.Number} siparişimiz nerede? {item.ExpectedDate:dd.MM} tarihini bekliyorduk.", $"Assalomu alaykum! {order.CreatedAt:dd.MM.yyyy} dagi {order.Number} buyurtmamiz qayerda? {item.ExpectedDate:dd.MM} ni kutgan edik."));
            var cancel = SectionCards.Secondary(T("Отменить заказ", "Заказды жокко чыгаруу", "Cancel order", "Siparişi iptal et", "Buyurtmani bekor qilish"));
            cancel.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += async (_, _) =>
            {
                if (!await _confirm(T("Отменить заказ?", "Заказды жокко чыгарабызбы?", "Cancel the order?", "Sipariş iptal edilsin mi?", "Buyurtma bekor qilinsinmi?"),
                        T($"Заказ {order.Number} будет отмечен «Отменён», товар из него перестанет считаться «в пути».", $"{order.Number} заказы «Жокко чыгарылды» деп белгиленет, андагы товар «жолдо» болуп саналбайт.",
                            $"Order {order.Number} will be marked “Cancelled” and its goods will no longer count as “in transit”.", $"{order.Number} siparişi «İptal edildi» olarak işaretlenir, içindeki ürünler «yolda» sayılmaz.", $"{order.Number} buyurtma «Bekor qilindi» deb belgilanadi, undagi mahsulot «yo'lda» hisoblanmaydi.")).ConfigureAwait(true))
                    return;
                PurchasesStore.SetOrderStatus(order.Id, "cancelled");
                ProcurementDataLoader.Invalidate();
                Render();
            };
            buttons.Children.Add(ask);
            buttons.Children.Add(cancel);
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            box.Child = grid;
            _content.Children.Add(box);
        }
    }

    // ------------------------------------------------------------------ карточка поставщика

    private Control SupplierCard(ProcurementSupplierSession s)
    {
        var sup = s.Supplier;
        var card = new StackPanel();
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(14, 10, 14, 8) };
        var who = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
        who.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = sup.Name, TextWrapping = TextWrapping.Wrap }));
        var stat = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap });
        who.Children.Add(stat);
        head.Children.Add(who);
        var total = Strong(new ThemedText("NurFontSubtitle") { TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap });
        total.Classes.Add("num");
        Grid.SetColumn(total, 1);
        head.Children.Add(total);
        var headBox = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = head };
        headBox.Bind(Border.BackgroundProperty, headBox.GetResourceObservable("BrushPanelSoft"));
        headBox.Bind(Border.BorderBrushProperty, headBox.GetResourceObservable("BrushBorder"));
        card.Children.Add(headBox);

        var refs = new CardRefs
        {
            Session = s, Total = total, Stat = stat,
            Draft = SectionCards.Primary(T("Создать черновик заказа", "Заказдын долбоорун түзүү", "Create draft order", "Taslak sipariş oluştur", "Buyurtma qoralamasini yaratish")),
            Send = SectionCards.Secondary(T("Отправить заказ", "Заказды жөнөтүү", "Send order", "Siparişi gönder", "Buyurtmani yuborish")),
        };
        _cards.Add(refs);

        if (sup.MinOrderSum > 0)
            card.Children.Add(MinSumBlock(refs));

        // Заголовки таблицы
        var heads = new List<string>
        {
            T("Товар", "Товар", "Product", "Ürün", "Mahsulot"),
            T("Есть / в пути", "Бар / жолдо", "Stock / on the way", "Var / yolda", "Bor / yo'lda"),
            T("Хватит на", "Жетет", "Lasts", "Yeter", "Yetadi"),
            T("Заказать", "Заказ", "Order", "Sipariş", "Buyurtma"),
        };
        if (_canSeePurchase())
        {
            heads.Add(T("Цена", "Баасы", "Price", "Fiyat", "Narx"));
            heads.Add(T("Сумма", "Сумма", "Sum", "Tutar", "Summa"));
        }
        var headRow = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(14, 8, 10, 2) };
        for (var i = 0; i < heads.Count; i++)
        {
            var h = Soft(new ThemedText("NurFontCaption") { Text = heads[i], FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0), TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right });
            Grid.SetColumn(h, i);
            headRow.Children.Add(h);
        }
        card.Children.Add(headRow);
        foreach (var row in s.Rows)
            card.Children.Add(RowView(refs, row));

        refs.Result = Colored(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(14, 6, 14, 0) }, "BrushSuccess");
        card.Children.Add(refs.Result);
        var footer = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 8, 6, 10) };
        refs.Draft.Margin = new Thickness(0, 0, 8, 4);
        refs.Send.Margin = new Thickness(0, 0, 8, 4);
        refs.Draft.Click += (_, _) => SaveDraft(refs);
        refs.Send.Click += async (_, _) => await SendAsync(refs).ConfigureAwait(true);
        AutomationProperties.SetName(refs.Draft, T("Создать черновик заказа поставщику", "Жеткирүүчүгө заказдын долбоорун түзүү", "Create a draft order for the supplier", "Tedarikçi için taslak sipariş oluştur", "Yetkazib beruvchi uchun buyurtma qoralamasini yaratish") + " " + sup.Name);
        AutomationProperties.SetName(refs.Send, T("Отправить заказ поставщику", "Жеткирүүчүгө заказды жөнөтүү", "Send the order to the supplier", "Siparişi tedarikçiye gönder", "Buyurtmani yetkazib beruvchiga yuborish") + " " + sup.Name);
        footer.Children.Add(refs.Draft);
        footer.Children.Add(refs.Send);
        card.Children.Add(footer);

        RefreshCard(refs);
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = card };
        PanelLook(frame);
        return frame;
    }

    private void RefreshCard(CardRefs r)
    {
        var s = r.Session;
        var sup = s.Supplier;
        var lead = T($"везёт {sup.LeadDays} дн.", $"{sup.LeadDays} күндө жеткирет", $"delivers in {sup.LeadDays} d", $"{sup.LeadDays} günde getirir", $"{sup.LeadDays} kunda yetkazadi");
        var every = T($"заказываю раз в {sup.OrderEveryDays} дн.", $"{sup.OrderEveryDays} күндө бир заказ", $"order every {sup.OrderEveryDays} d", $"{sup.OrderEveryDays} günde bir sipariş", $"{sup.OrderEveryDays} kunda bir buyurtma");
        var crit = s.CriticalCount > 0 ? " · " + T($"критичных: {s.CriticalCount}", $"критикалык: {s.CriticalCount}", $"critical: {s.CriticalCount}", $"kritik: {s.CriticalCount}", $"kritik: {s.CriticalCount}") : "";
        var existing = s.ExistingDraftNumber is { Length: > 0 } n ? " · " + T($"есть черновик {n}", $"{n} долбоору бар", $"draft {n} exists", $"{n} taslağı var", $"{n} qoralama bor") : "";
        r.Stat.Text = T($"{s.Positions} поз. · {lead} · {every}{crit}{existing}", $"{s.Positions} позиция · {lead} · {every}{crit}{existing}", $"{s.Positions} items · {lead} · {every}{crit}{existing}", $"{s.Positions} kalem · {lead} · {every}{crit}{existing}", $"{s.Positions} pozitsiya · {lead} · {every}{crit}{existing}");
        r.Total.Text = _canSeePurchase() ? MoneyText.Som(s.Total) : "";
        r.Total.IsVisible = _canSeePurchase();
        r.Draft.IsEnabled = s.Positions > 0;
        r.Send.IsEnabled = s.Positions > 0;
        if (r.Bar is { } bar && sup.MinOrderSum > 0)
        {
            bar.Maximum = sup.MinOrderSum;
            bar.Value = Math.Min(sup.MinOrderSum, s.Total);
        }
        if (r.ShortText is { } st)
            st.Text = s.Shortfall > 0
                ? T($"До минимальной суммы не хватает {MoneyText.Som(s.Shortfall)} (минимум {MoneyText.Som(sup.MinOrderSum)})", $"Минималдуу сумманы толтурууга {MoneyText.Som(s.Shortfall)} жетишпейт (минимум {MoneyText.Som(sup.MinOrderSum)})",
                    $"{MoneyText.Som(s.Shortfall)} short of the minimum order sum (minimum {MoneyText.Som(sup.MinOrderSum)})", $"Asgari tutara {MoneyText.Som(s.Shortfall)} eksik (asgari {MoneyText.Som(sup.MinOrderSum)})", $"Minimal summagacha {MoneyText.Som(s.Shortfall)} yetmaydi (minimum {MoneyText.Som(sup.MinOrderSum)})")
                : T($"Минимальная сумма заказа набрана ({MoneyText.Som(sup.MinOrderSum)})", $"Заказдын минималдуу суммасы жыйналды ({MoneyText.Som(sup.MinOrderSum)})",
                    $"The minimum order sum is reached ({MoneyText.Som(sup.MinOrderSum)})", $"Asgari sipariş tutarına ulaşıldı ({MoneyText.Som(sup.MinOrderSum)})", $"Minimal buyurtma summasi yig'ildi ({MoneyText.Som(sup.MinOrderSum)})");
        foreach (var (row, text) in r.Sums)
            text.Text = row.Qty > 0 && row.Price > 0 ? MoneyText.Som(row.Sum) : "—";
    }

    private void OnQtyChanged(CardRefs r)
    {
        RefreshCard(r);
        UpdateSummary();
    }

    // ------------------------------------------------------------------ минимальная сумма (п. 2.10)

    private Control MinSumBlock(CardRefs r)
    {
        var s = r.Session;
        var offer = s.Plan.MinSum;
        var box = new StackPanel { Spacing = 6, Margin = new Thickness(14, 8, 14, 4) };
        if (offer.Kind != ProcurementMinSumKind.None)
        {
            var hint = offer.Kind switch
            {
                ProcurementMinSumKind.Fill => T($"Не хватает до минимальной суммы. Можно добавить {offer.AddLines.Count} товаров, которые скоро кончатся, — тогда заказ выйдет на {MoneyText.Som(offer.TotalWithFill)}.",
                    $"Минималдуу сумма жетишпейт. Жакында бүтө турган {offer.AddLines.Count} товарды кошсо болот — заказ {MoneyText.Som(offer.TotalWithFill)} болот.",
                    $"The minimum order sum is not reached. You can add {offer.AddLines.Count} items that will run out soon — the order becomes {MoneyText.Som(offer.TotalWithFill)}.",
                    $"Asgari tutara ulaşılamadı. Yakında bitecek {offer.AddLines.Count} ürün eklenebilir — sipariş {MoneyText.Som(offer.TotalWithFill)} olur.",
                    $"Minimal summa yetmaydi. Tez orada tugaydigan {offer.AddLines.Count} ta tovarni qo'shish mumkin — buyurtma {MoneyText.Som(offer.TotalWithFill)} bo'ladi."),
                ProcurementMinSumKind.Wait => T($"Добавить нечего. Можно подождать: ближайший товар кончится через {offer.WaitDays} дн.{(offer.NextCheckDate is { } d ? $" (проверим {d:dd.MM})" : "")}.",
                    $"Кошууга эч нерсе жок. Күтсө болот: жакынкы товар {offer.WaitDays} күндөн кийин бүтөт{(offer.NextCheckDate is { } d2 ? $" ({d2:dd.MM} текшерилет)" : "")}.",
                    $"Nothing to add. You can wait: the nearest item runs out in {offer.WaitDays} d{(offer.NextCheckDate is { } d3 ? $" (we will check on {d3:dd.MM})" : "")}.",
                    $"Eklenecek bir şey yok. Beklenebilir: en yakın ürün {offer.WaitDays} günde biter{(offer.NextCheckDate is { } d4 ? $" ({d4:dd.MM} tarihinde kontrol edilir)" : "")}.",
                    $"Qo'shadigan narsa yo'q. Kutish mumkin: eng yaqin tovar {offer.WaitDays} kunda tugaydi{(offer.NextCheckDate is { } d5 ? $" ({d5:dd.MM} da tekshiramiz)" : "")}."),
                _ => T("Есть товары, которые кончатся раньше, чем приедет заказ, а добавить нечего. Можно заказать как есть.", "Заказ келгенче бүтө турган товарлар бар, кошууга эч нерсе жок. Ошол боюнча заказ берсе болот.",
                    "Some items run out before the order arrives and there is nothing to add. You can order as is.", "Sipariş gelmeden biten ürünler var ve eklenecek bir şey yok. Olduğu gibi sipariş verilebilir.", "Buyurtma kelguncha tugaydigan tovarlar bor, qo'shadigan narsa yo'q. Shundayligicha buyurtma berish mumkin."),
            };
            box.Children.Add(Colored(new ThemedText("NurFontBody") { Text = hint, TextWrapping = TextWrapping.Wrap }, "BrushText"));
        }
        r.Bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, s.Supplier.MinOrderSum), Height = 8, MinHeight = 8 };
        box.Children.Add(r.Bar);
        r.ShortText = Soft(new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap });
        box.Children.Add(r.ShortText);
        if (offer.Kind != ProcurementMinSumKind.None)
        {
            var group = "minsum-" + s.Supplier.Id;
            var options = new WrapPanel { Orientation = Orientation.Horizontal };
            void Option(ProcurementMinSumChoice choice, string text)
            {
                var rb = new RadioButton { Content = text, GroupName = group, IsChecked = s.Choice == choice, MinHeight = 44, Margin = new Thickness(0, 0, 14, 0), VerticalContentAlignment = VerticalAlignment.Center };
                rb.IsCheckedChanged += (_, _) =>
                {
                    if (rb.IsChecked != true || s.Choice == choice)
                        return;
                    s.SetChoice(choice);
                    if (_snapshot is not null)
                        _snapshot.Decorate(s);
                    KeepScroll(Render);
                };
                options.Children.Add(rb);
            }
            if (offer.AddLines.Count > 0)
                Option(ProcurementMinSumChoice.Fill, T($"Добавить товары (+{offer.AddLines.Count})", $"Товар кошуу (+{offer.AddLines.Count})", $"Add items (+{offer.AddLines.Count})", $"Ürün ekle (+{offer.AddLines.Count})", $"Tovar qo'shish (+{offer.AddLines.Count})"));
            Option(ProcurementMinSumChoice.Wait, T("Подождать", "Күтүү", "Wait", "Beklemek", "Kutish"));
            Option(ProcurementMinSumChoice.AsIs, T("Заказать как есть", "Ошол боюнча заказ берүү", "Order as is", "Olduğu gibi sipariş ver", "Shundayligicha buyurtma berish"));
            box.Children.Add(options);
        }
        return box;
    }

    /// <summary>Перерисовать вкладку, не сбрасывая прокрутку (иначе после выбора «Добавить товары» окно прыгало бы наверх).</summary>
    private void KeepScroll(Action render)
    {
        var offset = _scroll.Offset;
        render();
        Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ строка заказа

    private Control RowView(CardRefs r, ProcurementRow row)
    {
        var money = _canSeePurchase();
        var line = row.Line;
        var box = new StackPanel();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(14, 6, 10, 2), MinHeight = 52 };
        var who = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        who.Children.Add(Strong(new ThemedText("NurFontBody") { Text = row.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis }));
        var unit = row.Unit.Length > 0 ? row.Unit : T("шт", "даана", "pcs", "adet", "dona");
        if (line is not null)
            who.Children.Add(Soft(new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = T($"Продаётся {Q(Math.Round(line.PerDay, 2))} {unit}/день", $"Күнүнө {Q(Math.Round(line.PerDay, 2))} {unit} сатылат", $"Sells {Q(Math.Round(line.PerDay, 2))} {unit}/day", $"Günde {Q(Math.Round(line.PerDay, 2))} {unit} satılıyor", $"Kuniga {Q(Math.Round(line.PerDay, 2))} {unit} sotiladi"),
            }));
        grid.Children.Add(who);

        var stockText = line is null ? "—" : $"{Q(line.Product.Stock)} / {Q(line.InTransit)}";
        var stock = Colored(new ThemedText("NurFontBody") { Text = stockText, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), TextWrapping = TextWrapping.Wrap }, "BrushText");
        stock.Classes.Add("num");
        Grid.SetColumn(stock, 1);
        grid.Children.Add(stock);

        var cover = Colored(new ThemedText("NurFontCaption") { Text = Coverage(line), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), TextWrapping = TextWrapping.Wrap }, line?.IsCritical == true ? "BrushDanger" : "BrushText");
        Grid.SetColumn(cover, 2);
        grid.Children.Add(cover);

        var qty = new TextBox
        {
            Text = Q(row.Qty), Watermark = "0", Height = 40, MinHeight = 40, HorizontalContentAlignment = HorizontalAlignment.Right, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        qty.Classes.Add("num");
        AutomationProperties.SetName(qty, T("Заказать", "Заказ", "Order", "Sipariş", "Buyurtma") + " " + row.Name);
        qty.TextChanged += (_, _) =>
        {
            var t = (qty.Text ?? "").Trim().Replace(" ", "").Replace(',', '.');
            if (t.Length == 0)
                r.Session.SetQty(row.ProductId, 0);
            else if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 1e9)
                r.Session.SetQty(row.ProductId, v);
            else
                return;
            OnQtyChanged(r);
        };
        qty.GotFocus += (_, _) => qty.SelectAll();
        Grid.SetColumn(qty, 3);
        grid.Children.Add(qty);

        if (money)
        {
            var price = Colored(new ThemedText("NurFontBody") { Text = row.Price > 0 ? MoneyText.Som(row.Price) : T("нет цены", "баасы жок", "no price", "fiyat yok", "narx yo'q"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap }, row.Price > 0 ? "BrushText" : "BrushWarning");
            price.Classes.Add("num");
            Grid.SetColumn(price, 4);
            grid.Children.Add(price);
            var sum = Colored(new ThemedText("NurFontBody") { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold }, "BrushText");
            sum.Classes.Add("num");
            Grid.SetColumn(sum, 5);
            grid.Children.Add(sum);
            r.Sums[row] = sum;
        }
        box.Children.Add(grid);

        // Значки и «Почему столько?»
        var badges = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 10, 4) };
        foreach (var (text, bg, fg) in Badges(row))
            badges.Children.Add(Pill(text, bg, fg));
        TextBlock? why = null;
        if (line is not null)
        {
            why = Soft(new ThemedText("NurFontCaption") { Text = line.Explanation.Text, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(14, 0, 10, 6) });
            var toggle = SectionCards.Ghost(T("Почему столько?", "Эмне үчүн ушунча?", "Why this much?", "Neden bu kadar?", "Nega shuncha?"));
            toggle.MinHeight = 32;
            toggle.Margin = new Thickness(0, 0, 6, 2);
            toggle.Click += (_, _) => why.IsVisible = !why.IsVisible;
            AutomationProperties.SetName(toggle, T("Почему столько?", "Эмне үчүн ушунча?", "Why this much?", "Neden bu kadar?", "Nega shuncha?") + " " + row.Name);
            badges.Children.Add(toggle);
        }
        if (badges.Children.Count > 0)
            box.Children.Add(badges);
        if (why is not null)
            box.Children.Add(why);
        var frame = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = box };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("BrushBorder"));
        return frame;
    }

    private static string Coverage(ProcurementLine? l)
    {
        if (l?.DaysLeft is not { } d)
            return "—";
        if (d < 1)
            return T("Кончится сегодня", "Бүгүн бүтөт", "Runs out today", "Bugün biter", "Bugun tugaydi");
        if (d < 2)
            return T("Кончится завтра", "Эртең бүтөт", "Runs out tomorrow", "Yarın biter", "Ertaga tugaydi");
        var n = (int)Math.Floor(d);
        return T($"Хватит на {n} дн.", $"{n} күнгө жетет", $"Lasts {n} d", $"{n} gün yeter", $"{n} kunga yetadi");
    }

    private static List<(string Text, string Bg, string Fg)> Badges(ProcurementRow row)
    {
        var list = new List<(string, string, string)>();
        const string Warn = "BrushWarningSoft", WarnFg = "BrushWarning", Soft0 = "BrushPanelSoft", SoftFg = "BrushTextSoft";
        if (row.Line is { IsCritical: true })
            list.Add((T("Критично: кончится до поставки", "Критикалык: жеткирүүгө чейин бүтөт", "Critical: runs out before delivery", "Kritik: teslimattan önce biter", "Kritik: yetkazishdan oldin tugaydi"), "BrushDangerSoft", "BrushDangerOnSoft"));
        var n = row.Notes;
        if ((n & ProcurementNotes.Perishable) != 0)
            list.Add((T("Скоропорт", "Тез бузулат", "Perishable", "Çabuk bozulur", "Tez buziladi"), Warn, WarnFg));
        if ((n & ProcurementNotes.ShelfCapped) != 0)
            list.Add((T("Заказ урезан по сроку годности", "Заказ жарактуулук мөөнөтү боюнча кыскартылды", "Order cut by shelf life", "Sipariş raf ömrüne göre kısıldı", "Buyurtma yaroqlilik muddati bo'yicha qisqartirildi"), Warn, WarnFg));
        if ((n & ProcurementNotes.ShelfLifeEstimate) != 0)
            list.Add((T("Срок годности — оценка", "Жарактуулук мөөнөтү — баалоо", "Shelf life is an estimate", "Raf ömrü tahmini", "Yaroqlilik muddati — taxmin"), Soft0, SoftFg));
        if ((n & ProcurementNotes.PackRoundedDown) != 0)
            list.Add((T("Упаковка: округлили вниз", "Таңгак: төмөн тегеректелди", "Pack: rounded down", "Paket: aşağı yuvarlandı", "Qadoq: pastga yaxlitlandi"), Soft0, SoftFg));
        if ((n & ProcurementNotes.NoPrice) != 0)
            list.Add((T("Нет цены закупки", "Сатып алуу баасы жок", "No purchase price", "Alış fiyatı yok", "Xarid narxi yo'q"), Warn, WarnFg));
        if ((n & ProcurementNotes.FromServerRate) != 0)
            list.Add((T("Скорость — по данным сервера", "Ылдамдык — сервер боюнча", "Rate from the server", "Hız sunucudan", "Tezlik serverdan"), Soft0, SoftFg));
        if ((n & ProcurementNotes.Rare) != 0)
            list.Add((T("Редкий товар", "Сейрек товар", "Rarely sold", "Nadir ürün", "Kam sotiladigan"), Soft0, SoftFg));
        if ((n & ProcurementNotes.Seasonal) != 0)
            list.Add((T("Сезонность", "Сезондуулук", "Seasonal", "Mevsimsel", "Mavsumiy"), Soft0, SoftFg));
        if ((n & ProcurementNotes.MinCard) != 0)
            list.Add((T("До минимума карточки", "Карточканын минимумуна чейин", "Up to the card minimum", "Kart asgarisine kadar", "Karta minimumigacha"), Soft0, SoftFg));
        if ((n & ProcurementNotes.AddedForMinSum) != 0)
            list.Add((T("Добавлено до мин. суммы", "Мин. сумма үчүн кошулду", "Added for the minimum sum", "Asgari tutar için eklendi", "Minimal summa uchun qo'shildi"), Soft0, SoftFg));
        if (row.Rise is { } rise)
            list.Add((rise.ShortText, Warn, WarnFg));
        if (row.Advice is { } advice)
            list.Add((advice.Text, advice.Kind == PriceAdviceKind.Move ? "BrushSuccessSoft" : Soft0, advice.Kind == PriceAdviceKind.Move ? "BrushSuccess" : SoftFg));
        if (row.Moved)
            list.Add((T("Перенесено от другого поставщика", "Башка жеткирүүчүдөн которулду", "Moved from another supplier", "Başka tedarikçiden taşındı", "Boshqa yetkazib beruvchidan ko'chirildi"), Soft0, SoftFg));
        if (row.Edited && row.Line is not null)
            list.Add((T("Изменено вами", "Сиз өзгөрттүңүз", "Changed by you", "Sizin değiştirdiğiniz", "Siz o'zgartirdingiz"), Soft0, SoftFg));
        return list;
    }

    // ------------------------------------------------------------------ черновик и отправка

    private PurchaseOrder? SaveDraft(CardRefs r)
    {
        PurchaseOrder? order;
        try
        {
            order = r.Session.SaveDraft(new ProcurementDraftLedger(), PosApp.CurrentUserDisplayName ?? "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-закупщик: черновик не сохранён ({ex}).", "WARNING");
            ShowResult(r, T("Черновик не сохранён: ", "Долбоор сакталган жок: ", "The draft was not saved: ", "Taslak kaydedilemedi: ", "Qoralama saqlanmadi: ") + ServerOutageMonitor.UserText(ex), true); // 2026-12-20: сырой ex.Message кассиру не показываем
            return null;
        }
        if (order is null)
        {
            ShowResult(r, T("В заказе нет строк с количеством.", "Заказда саны бар сап жок.", "The order has no lines with a quantity.", "Siparişte miktarlı satır yok.", "Buyurtmada miqdorli qator yo'q."), true);
            return null;
        }
        ProcurementDataLoader.Invalidate();
        PosLogger.Log($"ИИ-закупщик: черновик {order.Number} «{order.SupplierName}» сохранён ({order.Lines.Count} поз., {order.Total:0.00}).", "INFO");
        ShowResult(r, T($"Черновик {order.Number} сохранён ({order.Lines.Count} поз.) — «Закупки → Заказы поставщикам». Ничего не отправлено.", $"{order.Number} долбоору сакталды ({order.Lines.Count} позиция) — «Сатып алуулар → Жеткирүүчүлөргө буйрутмалар». Эч нерсе жөнөтүлгөн жок.",
            $"Draft {order.Number} saved ({order.Lines.Count} items) — “Purchases → Supplier orders”. Nothing has been sent.", $"{order.Number} taslağı kaydedildi ({order.Lines.Count} kalem) — «Satın alma → Tedarikçi siparişleri». Hiçbir şey gönderilmedi.",
            $"{order.Number} qoralama saqlandi ({order.Lines.Count} pozitsiya) — «Xaridlar → Buyurtmalar». Hech narsa yuborilmadi."), false);
        return order;
    }

    private static void ShowResult(CardRefs r, string text, bool problem)
    {
        r.Result.Text = text;
        r.Result.IsVisible = text.Length > 0;
        r.Result.Bind(TextBlock.ForegroundProperty, r.Result.GetResourceObservable(problem ? "BrushDanger" : "BrushSuccess"));
    }

    /// <summary>«Отправить заказ»: подтверждение → черновик сохраняется → WhatsApp открывается с готовым текстом (отправляет сам владелец) → заказ «Отправлен», товар считается «в пути».
    /// Без права на закупку в тексте нет цен и сумм.</summary>
    private async Task SendAsync(CardRefs r)
    {
        var s = r.Session;
        var sum = _canSeePurchase() ? MoneyText.Som(s.Total) : T($"{s.Positions} поз.", $"{s.Positions} позиция", $"{s.Positions} items", $"{s.Positions} kalem", $"{s.Positions} pozitsiya");
        var question = T($"Отправить заказ на {sum} поставщику «{s.Supplier.Name}»?", $"«{s.Supplier.Name}» жеткирүүчүсүнө {sum} заказ жөнөтөбүзбү?", $"Send an order for {sum} to the supplier “{s.Supplier.Name}”?",
            $"«{s.Supplier.Name}» tedarikçisine {sum} tutarında sipariş gönderilsin mi?", $"«{s.Supplier.Name}» yetkazib beruvchisiga {sum} lik buyurtma yuborilsinmi?");
        var hint = T("Откроется WhatsApp с готовым текстом — отправляете вы сами. Заказ отметится «Отправлен», а товар из него будет считаться «в пути».", "WhatsApp даяр текст менен ачылат — жөнөтүүнү өзүңүз жасайсыз. Заказ «Жөнөтүлдү» деп белгиленет, андагы товар «жолдо» деп эсептелет.",
            "WhatsApp opens with a ready text — you send it yourself. The order is marked “Sent” and its goods count as “in transit”.", "WhatsApp hazır metinle açılır — göndermeyi siz yaparsınız. Sipariş «Gönderildi» olur, ürünler «yolda» sayılır.", "WhatsApp tayyor matn bilan ochiladi — yuborishni o'zingiz qilasiz. Buyurtma «Yuborildi» deb belgilanadi, undagi mahsulot «yo'lda» hisoblanadi.");
        if (!await _confirm(T("Отправить заказ?", "Заказды жөнөтөбүзбү?", "Send the order?", "Sipariş gönderilsin mi?", "Buyurtma yuborilsinmi?"), question + "\n\n" + hint).ConfigureAwait(true))
            return;
        if (SaveDraft(r) is not { } order)
            return;
        var showPrices = _canSeePurchase();
        var docLines = order.Lines.Select(l => new PurchaseDocs.DocLine(l.Name, l.Unit, l.Qty, showPrices ? l.Price : 0)).ToList();
        var phone = order.SupplierPhone.Length > 0 ? order.SupplierPhone : s.Supplier.Phone;
        _openWhatsApp(phone, PurchaseDocs.OrderText(s.Supplier.Name, order.Number, order.CreatedAt, docLines, order.Note));
        ProcurementWorkflow.MarkSent(order.Id);
        ProcurementDataLoader.Invalidate();
        var expected = ProcurementWorkflow.ExpectedDate(PurchasesStore.Order(order.Id) ?? order, s.Supplier.LeadDays);
        var noPhone = phone.Trim().Length == 0 ? " " + T("У поставщика нет телефона — выберите чат в WhatsApp сами.", "Жеткирүүчүнүн телефону жок — WhatsAppта чатты өзүңүз тандаңыз.", "The supplier has no phone — pick the chat in WhatsApp yourself.", "Tedarikçinin telefonu yok — WhatsApp'ta sohbeti kendiniz seçin.", "Yetkazib beruvchining telefoni yo'q — WhatsAppda chatni o'zingiz tanlang.") : "";
        _sessions.Remove(s);
        _sentNotice = true;
        SetStatus(T($"Заказ {order.Number} «{s.Supplier.Name}» открыт в WhatsApp, отмечен «Отправлен». Ждём {expected:dd.MM.yyyy}.{noPhone}", $"{order.Number} заказы «{s.Supplier.Name}» WhatsAppта ачылды, «Жөнөтүлдү» деп белгиленди. {expected:dd.MM.yyyy} күтөбүз.{noPhone}",
            $"Order {order.Number} for “{s.Supplier.Name}” opened in WhatsApp and marked “Sent”. Expected {expected:dd.MM.yyyy}.{noPhone}", $"«{s.Supplier.Name}» için {order.Number} siparişi WhatsApp'ta açıldı, «Gönderildi» olarak işaretlendi. Beklenen tarih {expected:dd.MM.yyyy}.{noPhone}",
            $"«{s.Supplier.Name}» uchun {order.Number} buyurtma WhatsApp'da ochildi, «Yuborildi» deb belgilandi. Kutilayotgan sana {expected:dd.MM.yyyy}.{noPhone}"));
        _status.IsVisible = false; // уведомление показывает вкладка (зелёным), сверху оно не дублируется
        Render();
    }
}
