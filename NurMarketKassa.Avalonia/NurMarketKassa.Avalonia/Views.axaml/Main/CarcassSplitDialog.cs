using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Общие кирпичики окон «Туши»: подписи и поля (≥ 44 px), цвета — только ресурсы темы, надписи — Tr.T на 5 языках.</summary>
internal static class CarcassUi
{
    public static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static TextBlock Caption(string text)
    {
        // 4 px до поля: проверка «подпись вплотную» требует зазор больше 2
        // 2026-12-13 (аудит, шрифты на тему): размер подписи — из шкалы темы (NurFontCaption = 12.5), а не зашитым числом
        var t = new ThemedText("NurFontCaption") { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 0, 0, 4), TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return t;
    }

    public static TextBox Box(string name, string automationId, double width = double.NaN, bool right = true)
    {
        var t = new TextBox { Height = 44, MinHeight = 44, Padding = new Thickness(12, 0), VerticalContentAlignment = VerticalAlignment.Center };
        t.Bind(TextBox.CornerRadiusProperty, t.GetResourceObservable("NurRadiusControl")); // 2026-12-23 (аудит №3, Д-1): радиус из темы
        if (!double.IsNaN(width))
            t.Width = width;
        t.Bind(TextBox.FontSizeProperty, t.GetResourceObservable("NurFontSubtitle")); // 2026-12-13: 15 → шкала темы (16)
        if (right)
        {
            t.HorizontalContentAlignment = HorizontalAlignment.Right;
            t.Classes.Add("num");
        }
        AutomationProperties.SetName(t, name);
        AutomationProperties.SetAutomationId(t, automationId);
        return t;
    }

    /// <summary>Подпись над полем одним блоком (ширина — по полю; в WrapPanel переносится целиком).</summary>
    public static StackPanel Labeled(string caption, Control field, double width)
    {
        var host = new StackPanel { Width = width, Margin = new Thickness(0, 0, 10, 8) };
        host.Children.Add(Caption(caption));
        host.Children.Add(field);
        return host;
    }

    public static TextBlock Text(double size = 13.5, bool bold = false, string brush = "BrushText")
    {
        // 2026-12-13 (аудит, шрифты на тему): число из вызова — только «класс» размера; сам размер берётся из шкалы темы (подпись 12.5 / текст 14 / подзаголовок 16)
        var t = new ThemedText(size <= 12.5 ? "NurFontCaption" : size <= 14.5 ? "NurFontBody" : "NurFontSubtitle") { TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(brush));
        return t;
    }

    public static decimal? Parse(string? text) => CarcassYield.TryParseNumber(text, out var v) ? v : null;
}

/// <summary>2026-12-18 (ТЗ владельца «Вид животного, название, дата поступления»): общие поля окна разделения и карточки туши. Вид — список (бык, корова, телёнок, як, лошадь, баран, коза, «Другое» + свой текст),
/// название — до <see cref="CarcassKinds.NameMax"/> знаков, дата поступления — календарь. Поля переносятся строками (WrapPanel), подписи над полями, высота ≥ 44 — не налезают и не режутся на 1024 px.</summary>
internal sealed class CarcassInfoFields
{
    /// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 1): свой вид владельца в списке (создан один раз через «Другое», потом просто выбирается). Для сервера — «Другое» с этим текстом.</summary>
    private sealed record OwnKind(string Text);

    public ComboBox Kind { get; }
    public TextBox KindText { get; }
    public TextBox Name { get; }
    public CalendarDatePicker Date { get; }
    public WrapPanel Panel { get; } = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _kindTextHost;

    // 2026-12-20: nameRequired — окно «Новая туша» (сервер): название обязательно (ТЗ владельца), подпись без «(необязательно)»
    public CarcassInfoFields(string idPrefix, bool nameRequired = false)
    {
        Kind = SectionCards.Field(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
        Kind.Items.Add(new ComboBoxItem { Tag = "", Content = CarcassUi.T("Не указан", "Белгисиз", "Not set", "Belirsiz", "Noma'lum") });
        foreach (var code in CarcassKinds.Codes)
        {
            if (code == CarcassKinds.Other)
                foreach (var own in MeatCounterSettings.CarcassKinds) // 2026-12-22: свои виды — перед «Другое»
                    Kind.Items.Add(new ComboBoxItem { Tag = new OwnKind(own), Content = own });
            Kind.Items.Add(new ComboBoxItem { Tag = code, Content = CarcassTexts.KindLabel(code) });
        }
        Kind.SelectedIndex = 0;
        AutomationProperties.SetName(Kind, CarcassUi.T("Вид животного", "Жаныбардын түрү", "Animal kind", "Hayvan türü", "Hayvon turi"));
        AutomationProperties.SetAutomationId(Kind, idPrefix + "-kind");
        KindText = SectionCards.Field(CarcassUi.Box(CarcassUi.T("Свой вид животного", "Жаныбардын өз түрү", "Own animal kind", "Kendi hayvan türü", "Hayvonning o'z turi"), idPrefix + "-kind-text", right: false));
        KindText.MaxLength = CarcassKinds.NameMax;
        Name = SectionCards.Field(CarcassUi.Box(CarcassUi.T("Название туши", "Союштун аталышы", "Carcass name", "Karkas adı", "Tusha nomi"), idPrefix + "-name", right: false));
        Name.MaxLength = CarcassKinds.NameMax;
        Date = SectionCards.Field(new CalendarDatePicker { HorizontalAlignment = HorizontalAlignment.Stretch, SelectedDateFormat = CalendarDatePickerFormat.Short });
        AutomationProperties.SetName(Date, CarcassUi.T("Дата поступления", "Келген күнү", "Arrival date", "Geliş tarihi", "Kelgan sana"));
        AutomationProperties.SetAutomationId(Date, idPrefix + "-date");

        Panel.Children.Add(CarcassUi.Labeled(CarcassUi.T("Вид животного", "Жаныбардын түрү", "Animal kind", "Hayvan türü", "Hayvon turi"), Kind, 210));
        _kindTextHost = CarcassUi.Labeled(CarcassUi.T("Свой вид", "Өз түрү", "Own kind", "Kendi türü", "O'z turi"), KindText, 220);
        _kindTextHost.IsVisible = false;
        Panel.Children.Add(_kindTextHost);
        Panel.Children.Add(CarcassUi.Labeled(nameRequired
            ? CarcassUi.T("Название туши", "Союштун аталышы", "Carcass name", "Karkas adı", "Tusha nomi")
            : CarcassUi.T("Название туши (необязательно)", "Союштун аталышы (милдеттүү эмес)", "Carcass name (optional)", "Karkas adı (isteğe bağlı)", "Tusha nomi (ixtiyoriy)"), Name, 280));
        Panel.Children.Add(CarcassUi.Labeled(CarcassUi.T("Дата поступления", "Келген күнү", "Arrival date", "Geliş tarihi", "Kelgan sana"), Date, 190));
        Kind.SelectionChanged += (_, _) => _kindTextHost.IsVisible = Code == CarcassKinds.Other && Own is null;
    }

    private OwnKind? Own => (Kind.SelectedItem as ComboBoxItem)?.Tag as OwnKind;

    public string Code => (Kind.SelectedItem as ComboBoxItem)?.Tag switch
    {
        string s => s,
        OwnKind => CarcassKinds.Other,
        _ => "",
    };

    public void Set(string kind, string kindText, string name, DateTime? date)
    {
        // 2026-12-22: поиск по метке пункта, а не по номеру в Codes — перед «Другое» стоят свои виды владельца; «Другое» со своим текстом из списка выбирает этот вид
        var index = 0; // «Не указан»; неизвестный код (из будущего) тоже показывается как «Не указан»
        for (var i = 0; i < Kind.Items.Count; i++)
        {
            var tag = (Kind.Items[i] as ComboBoxItem)?.Tag;
            if (kind == CarcassKinds.Other && tag is OwnKind own && string.Equals(own.Text, (kindText ?? "").Trim(), StringComparison.CurrentCultureIgnoreCase))
            {
                index = i;
                break;
            }
            if (tag is string code && code.Length > 0 && code == kind && index == 0)
                index = i;
        }
        Kind.SelectedIndex = index;
        KindText.Text = kindText;
        Name.Text = name;
        Date.SelectedDate = date?.Date;
    }

    /// <summary>Что вписано: код вида, свой текст (только у «Другое»), название и дата поступления.</summary>
    public (string Kind, string KindText, string Name, DateTime? Arrived) Read() =>
        (Code, Own is { } own ? own.Text : CarcassKinds.CleanKindText(Code, KindText.Text), CarcassKinds.CleanName(Name.Text), Date.SelectedDate?.Date);
}

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса», п. 1–2): «Туша → разделить на категории» в «Склад → Приёмка». Категории — это обычные весовые (или штучные с весом штуки) товары, уже добавленные в приёмку
/// (сканом, поиском, «＋ Новый товар»): в окне отмечаются строки приёмки, у каждой — её вес в туше (кг); у штучного товара — ещё вес одной штуки (в схеме базы такого поля нет, он хранится в журнале туши).
/// Шапка: вес туши, цена закупки за кг (сумма = вес × цена). Себестоимость всех категорий равная — цена туши за кг. Куплено 250, разделено 210 — разница «отходы / кости» показывается отдельной строкой.
/// «Применить» ставит строкам количество = вес категории и закупку = себестоимость и помечает их тушей; один документ прихода на тушу — сумма проходит обычным путём приёмки (оплачено сразу / в долг), а запись
/// в журнале туш создаётся, когда приход проведён. Расчёт — CarcassCalc (Infrastructure); здесь только поля и подписи.</summary>
public sealed class CarcassSplitDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed class Row
    {
        public required ReceivingLineVm Line;
        public required CheckBox Pick;
        public required TextBox Weight;
        public required TextBox Piece;
        public required StackPanel PieceHost;
        public required StackPanel WeightHost;
    }

    private readonly List<Row> _rows = new();
    private readonly TextBox _gross = CarcassUi.Box(T("Вес туши, кг", "Союштун салмагы, кг", "Carcass weight, kg", "Karkas ağırlığı, kg", "Tusha vazni, kg"), "carcass-split-gross", right: true);
    private readonly TextBox _price = CarcassUi.Box(T("Цена закупки за кг, сом", "1 кг сатып алуу баасы, сом", "Purchase price per kg, som", "Kilo alış fiyatı, som", "1 kg xarid narxi, so'm"), "carcass-split-price", right: true);
    private readonly CarcassInfoFields _info = new("carcass-split"); // 2026-12-18: вид, название, дата поступления
    private readonly TextBlock _total = CarcassUi.Text(16, bold: true);
    private readonly CheckBox _wasteInPrice = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _balance = CarcassUi.Text(14, bold: true);
    private readonly TextBlock _receipt = CarcassUi.Text();
    private readonly TextBlock _note = CarcassUi.Text(12.5, brush: "BrushTextSoft");
    private readonly TextBlock _error = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _apply;
    private readonly Button _clear;
    private readonly string _carcassId;
    private readonly int _number;
    private readonly bool _hasSupplier;
    private bool _tagged;
    private bool _applyTried; // 2026-12-13: «Применить» уже нажимали — тогда показываем и ошибки про вес туши и цену

    /// <summary>Применено к строкам приёмки.</summary>
    public bool Applied { get; private set; }

    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";
    public string BalanceText => _balance.Text ?? "";
    public string ReceiptText => _receipt.Text ?? "";

    public CarcassSplitDialog(IReadOnlyList<ReceivingLineVm> lines, bool hasSupplier)
    {
        _hasSupplier = hasSupplier;
        var existing = lines.Select(l => l.CarcassSplit).FirstOrDefault(t => t is not null);
        _tagged = existing is not null;
        // 2026-12-13: номер без дефисов без короткого формата Guid — «храповик» числовых форматов (NumberFormatRatchetTests) принимает его за формат числа
        _carcassId = existing?.CarcassId ?? Guid.NewGuid().ToString().Replace("-", "");
        _number = existing?.Number ?? Math.Max(CarcassJournal.Store.NextNumber(), lines.Select(l => l.CarcassSplit?.Number ?? 0).DefaultIfEmpty(0).Max() + 1);
        var title = CarcassTexts.Title(_number);
        Title = T("Туша → разделить на категории", "Союш → категорияларга бөлүү", "Carcass → split into categories", "Karkas → kategorilere böl", "Tusha → kategoriyalarga bo'lish");
        SectionCards.AsModal(this, 760);

        var panel = new StackPanel { Spacing = 8 };
        // 2026-12-13 (аудит Д-1): «Туша №N» в теле окна убрана — номер уже в заголовке («Туша №N → разделить на категории»), раньше стояла дважды.

        var fields = new WrapPanel { Orientation = Orientation.Horizontal };
        fields.Children.Add(CarcassUi.Labeled(T("Вес туши, кг", "Союштун салмагы, кг", "Carcass weight, kg", "Karkas ağırlığı, kg", "Tusha vazni, kg"), _gross, 200));
        fields.Children.Add(CarcassUi.Labeled(T("Цена закупки за кг, сом", "1 кг сатып алуу баасы, сом", "Purchase price per kg, som", "Kilo alış fiyatı, som", "1 kg xarid narxi, so'm"), _price, 220));
        var totalHost = new StackPanel { Margin = new Thickness(0, 0, 10, 8), MinWidth = 200 };
        totalHost.Children.Add(CarcassUi.Caption(T("Сумма закупки туши", "Союштун сатып алуу суммасы", "Carcass purchase total", "Karkas alış tutarı", "Tusha xarid summasi")));
        _total.VerticalAlignment = VerticalAlignment.Center;
        _total.Height = 44;
        _total.Padding = new Thickness(0, 12, 0, 0);
        AutomationProperties.SetAutomationId(_total, "carcass-split-total");
        totalHost.Children.Add(_total);
        fields.Children.Add(totalHost);
        panel.Children.Add(fields);
        panel.Children.Add(_info.Panel);

        _wasteInPrice.Content = CarcassUi.Text(13.5);
        ((TextBlock)_wasteInPrice.Content).Text = T("Отходы входят в цену категорий (приход ровно на сумму закупки)", "Калдык категориялардын баасына кирет (кирүү так сатып алуу суммасына)",
            "Waste is included in the category price (the delivery equals the purchase total)", "Fire kategori fiyatına dahil (giriş tam alış tutarı kadar)", "Chiqindi kategoriya narxiga kiradi (kirim aynan xarid summasiga teng)");
        AutomationProperties.SetName(_wasteInPrice, ((TextBlock)_wasteInPrice.Content).Text);
        AutomationProperties.SetAutomationId(_wasteInPrice, "carcass-split-waste-in-price");
        ToolTip.SetTip(_wasteInPrice, T("Включено (по умолчанию): приход ровно на сумму закупки туши — поставщику уходит вся сумма, а цена отходов распределена по категориям. Выключите, чтобы себестоимость категорий была равна цене туши за кг (тогда в приход пойдёт только вес категорий).",
            "Күйүк (демейки): кирүү союштун сатып алуу суммасына так барабар — жеткирүүчүгө бүт сумма кетет, калдыктын баасы категорияларга бөлүнөт. Категориялардын өздүк баасы союштун 1 кг баасына барабар болушу үчүн өчүрүңүз (анда кирүүгө категориялардын салмагы гана кирет).",
            "On (default): the delivery equals the carcass purchase total — the supplier gets the whole amount and the waste cost is spread over the categories. Turn off to keep every category's cost equal to the carcass price per kg (then only the categories' weight is received).",
            "Açık (varsayılan): giriş karkas alış tutarına tam eşittir — tedarikçiye tüm tutar gider, fire maliyeti kategorilere dağıtılır. Kategori maliyetinin karkasın kilo fiyatına eşit olması için kapatın (o zaman girişe yalnızca kategorilerin ağırlığı girer).",
            "Yoqilgan (odatiy): kirim tusha xarid summasiga aynan teng — yetkazib beruvchiga butun summa ketadi, chiqindi narxi kategoriyalarga taqsimlanadi. Kategoriyalar tannarxi tushaning 1 kg narxiga teng bo'lishi uchun o'chiring (unda kirimga faqat kategoriyalar vazni kiradi)."));
        panel.Children.Add(_wasteInPrice);

        var rowsCaption = CarcassUi.Text(13, bold: true, brush: "BrushTextSoft");
        rowsCaption.Text = T("Категории — строки приёмки (отметьте и впишите вес из туши)", "Категориялар — кабыл алуу саптары (белгилеп, союштан салмагын жазыңыз)",
            "Categories — receiving rows (tick them and enter the weight from the carcass)", "Kategoriler — mal kabul satırları (işaretleyin ve karkastan ağırlığı yazın)", "Kategoriyalar — qabul qatorlari (belgilang va tushadan vaznni yozing)");
        panel.Children.Add(rowsCaption);
        var list = new StackPanel { Spacing = 6 };
        AutomationProperties.SetAutomationId(list, "carcass-split-rows");
        var eligible = lines.Where(l => !l.PackMode).ToList();
        if (eligible.Count == 0)
        {
            var empty = CarcassUi.Text(13.5, brush: "BrushTextSoft");
            empty.Text = T("В приёмке пока нет товаров. Добавьте категории туши (вырезка, рёбра, мякоть…) сканом, поиском или «＋ Новый товар», затем вернитесь сюда.",
                "Кабыл алууда азырынча товар жок. Союштун категорияларын (бөйрөк эт, кабырга, жумшак эт…) скандоо, издөө же «＋ Жаңы товар» менен кошуп, кайра келиңиз.",
                "There are no products in receiving yet. Add the carcass categories (tenderloin, ribs, pulp…) by scan, search or “＋ New product”, then come back.",
                "Mal kabulde henüz ürün yok. Karkas kategorilerini (fileto, kaburga, kuşbaşı…) tarama, arama veya «＋ Yeni ürün» ile ekleyin, sonra buraya dönün.",
                "Qabulda hali tovar yo'q. Tusha kategoriyalarini (file, qovurg'a, go'sht…) skan, qidiruv yoki «＋ Yangi tovar» bilan qo'shing, keyin shu yerga qayting.");
            AutomationProperties.SetAutomationId(empty, "carcass-split-empty");
            list.Children.Add(empty);
        }
        var index = 0;
        foreach (var line in eligible)
            list.Children.Add(BuildRow(line, index++, existing is not null));
        panel.Children.Add(list);

        panel.Children.Add(_balance);
        panel.Children.Add(_receipt);
        panel.Children.Add(_note);
        AutomationProperties.SetAutomationId(_balance, "carcass-split-balance");
        AutomationProperties.SetAutomationId(_receipt, "carcass-split-receipt");
        AutomationProperties.SetAutomationId(_note, "carcass-split-note");
        AutomationProperties.SetAutomationId(_error, "carcass-split-error");
        var errorBox = SectionCards.ErrorBox(this, _error);
        errorBox.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(errorBox);

        var cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.Click += (_, _) => Close();
        _clear = SectionCards.Secondary(T("Снять разделение", "Бөлүүнү алуу", "Remove the split", "Bölmeyi kaldır", "Bo'lishni olib tashlash"));
        AutomationProperties.SetAutomationId(_clear, "carcass-split-clear");
        _clear.IsVisible = _tagged;
        _clear.Click += (_, _) => ClearTags();
        _apply = SectionCards.Primary(T("Применить к приёмке", "Кабыл алууга колдонуу", "Apply to receiving", "Mal kabule uygula", "Qabulga qo'llash"), isDefault: true);
        AutomationProperties.SetAutomationId(_apply, "carcass-split-apply");
        _apply.Click += (_, _) => Apply();

        // «Туши» — список туш и аналитика (по ТЗ отдельный раздел): в панели приёмки одна короткая кнопка «Туша», чтобы панель на малом экране не росла, поэтому список открывается отсюда
        var carcassList = SectionCards.Secondary(T("Туши", "Союштар", "Carcasses", "Karkaslar", "Tushalar"));
        AutomationProperties.SetName(carcassList, T("Туши — список и аналитика", "Союштар — тизме жана аналитика", "Carcasses — list and analytics", "Karkaslar — liste ve analiz", "Tushalar — ro'yxat va tahlil"));
        AutomationProperties.SetAutomationId(carcassList, "carcass-split-list");
        carcassList.Click += async (_, _) => await CarcassesWindow.OpenAsync(this).ConfigureAwait(true);
        // 2026-12-13 (аудит Д-1): заголовок «Туша №1 → разделить на категории» (раньше «Туша №1 · Туша → …» — слово «Туша» дважды)
        var shellTitle = title + " → " + T("разделить на категории", "категорияларга бөлүү", "split into categories", "kategorilere böl", "kategoriyalarga bo'lish");
        Content = SectionCards.Shell(shellTitle, T("Один документ прихода на тушу: количество категории = её вес, закупка = цена туши за кг. Сумма идёт обычным путём приёмки — «Оплачено сразу» или «В долг» у поставщика. Продажа категории списывает её остаток (и остаток туши).",
                "Бир туша — бир кирүү документи: категориянын саны = анын салмагы, сатып алуу = союштун 1 кг баасы. Сумма кабыл алуунун кадимки жолу менен өтөт — жеткирүүчүдө «Дароо төлөнгөн» же «Карызга». Категорияны сатуу анын калдыгын (жана союштун калдыгын) эсептен чыгарат.",
                "One delivery document per carcass: a category's quantity = its weight, purchase = the carcass price per kg. The amount goes the usual receiving way — “Paid now” or “On credit” at the supplier. Selling a category writes off its stock (and the carcass stock).",
                "Karkas başına tek giriş belgesi: kategorinin miktarı = ağırlığı, alış = karkasın kilo fiyatı. Tutar olağan mal kabul yoluyla gider — tedarikçide «Hemen ödendi» veya «Veresiye». Kategori satışı stoğunu (ve karkas stoğunu) düşer.",
                "Tusha uchun bitta kirim hujjati: kategoriya miqdori = uning vazni, xarid = tushaning 1 kg narxi. Summa qabulning odatiy yo'li bilan o'tadi — yetkazib beruvchida «Darhol to'langan» yoki «Qarzga». Kategoriya sotuvi uning qoldig'ini (va tusha qoldig'ini) yozib tashlaydi."),
            panel, SectionCards.Buttons(cancel, _clear, _apply), hint: carcassList);

        if (existing is { } tag)
        {
            _gross.Text = CarcassYield.FormatNumber(tag.Gross, 3);
            _price.Text = CarcassYield.FormatNumber(tag.PricePerKg, 4);
            _wasteInPrice.IsChecked = tag.WasteInPrice;
            _info.Set(tag.Kind, tag.KindText, tag.Name, tag.ArrivedAt ?? DateTime.Today);
        }
        else
        {
            _info.Set("", "", "", DateTime.Today); // 2026-12-18: дата поступления по умолчанию — день прихода (сегодня), правится
            _wasteInPrice.IsChecked = true; // 2026-12-13, решение владельца: по умолчанию приход = вся сумма закупки туши (долг поставщику верный), себестоимость категорий включает отходы
        }
        _gross.TextChanged += (_, _) => Update();
        _price.TextChanged += (_, _) => Update();
        _wasteInPrice.IsCheckedChanged += (_, _) => Update();
        Update();
    }

    private Control BuildRow(ReceivingLineVm line, int index, bool anyTagged)
    {
        var tag = line.CarcassSplit;
        var weightUnit = CarcassCalc.IsWeightUnit(line.Unit);
        var unitText = string.IsNullOrWhiteSpace(line.Unit) ? T("кг", "кг", "kg", "kg", "kg") : UnitCatalog.Display(line.Unit); // 2026-12-13 (аудит Д-1): запасная единица переведена
        var pick = new CheckBox { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, IsChecked = tag is not null || (!anyTagged && weightUnit) };
        var name = CarcassUi.Text(14, bold: true);
        name.Text = string.IsNullOrWhiteSpace(line.ProductName) ? T("(без названия)", "(аталышсыз)", "(no name)", "(adsız)", "(nomsiz)") : line.ProductName + " · " + unitText;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        pick.Content = name;
        AutomationProperties.SetName(pick, name.Text);
        AutomationProperties.SetAutomationId(pick, "carcass-split-pick-" + index);

        var weight = CarcassUi.Box(T("Вес категории, кг", "Категориянын салмагы, кг", "Category weight, kg", "Kategori ağırlığı, kg", "Kategoriya vazni, kg"), "carcass-split-weight-" + index, right: true);
        var piece = CarcassUi.Box(T("Вес 1 шт, кг", "1 даананын салмагы, кг", "Weight of 1 pc, kg", "1 adet ağırlığı, kg", "1 dona vazni, kg"), "carcass-split-piece-" + index, right: true);
        if (tag is not null)
        {
            var kg = CarcassCalc.KgPerUnit(line.Unit, tag.PieceWeight);
            weight.Text = CarcassYield.FormatNumber((decimal)line.Quantity * kg, 3);
            if (!weightUnit)
                piece.Text = CarcassYield.FormatNumber(tag.PieceWeight, 3);
        }
        else if (weightUnit && line.Quantity > 0)
            weight.Text = CarcassYield.FormatNumber((decimal)line.Quantity / (UnitCatalog.Normalize(line.Unit) == "г" ? 1000m : 1m), 3);
        var weightHost = CarcassUi.Labeled(T("Вес категории, кг", "Категориянын салмагы, кг", "Category weight, kg", "Kategori ağırlığı, kg", "Kategoriya vazni, kg"), weight, 180);
        var pieceHost = CarcassUi.Labeled(T("Вес 1 шт, кг", "1 даананын салмагы, кг", "Weight of 1 pc, kg", "1 adet ağırlığı, kg", "1 dona vazni, kg"), piece, 180);
        pieceHost.IsVisible = !weightUnit;
        var fields = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(32, 0, 0, 0) };
        fields.Children.Add(weightHost);
        fields.Children.Add(pieceHost);

        var stack = new StackPanel();
        stack.Children.Add(pick);
        stack.Children.Add(fields);
        var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 0), Child = stack };
        card.Bind(Border.CornerRadiusProperty, card.GetResourceObservable("NurRadiusControl")); // 2026-12-23 (аудит №3, Д-1): радиус из темы
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("BrushBorder"));
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BrushPanel"));
        var row = new Row { Line = line, Pick = pick, Weight = weight, Piece = piece, PieceHost = pieceHost, WeightHost = weightHost };
        _rows.Add(row);
        pick.IsCheckedChanged += (_, _) =>
        {
            fields.IsVisible = pick.IsChecked == true;
            Update();
        };
        fields.IsVisible = pick.IsChecked == true;
        weight.TextChanged += (_, _) => Update();
        piece.TextChanged += (_, _) => Update();
        return card;
    }

    private CarcassSplitResult? Compute(out CarcassProblem problem, out string? badKey, out List<Row> picked, out bool anyInput)
    {
        picked = _rows.Where(r => r.Pick.IsChecked == true).ToList();
        var gross = CarcassUi.Parse(_gross.Text);
        var price = CarcassUi.Parse(_price.Text);
        anyInput = gross is not null || price is not null || picked.Any(r => !string.IsNullOrWhiteSpace(r.Weight.Text));
        var inputs = picked.Select((r, i) => new CarcassSplitLineInput(i.ToString(), r.Line.Unit, CarcassUi.Parse(r.Weight.Text) ?? 0m, CarcassUi.Parse(r.Piece.Text) ?? 0m)).ToList();
        var result = CarcassCalc.Split(gross ?? 0m, price ?? 0m, _wasteInPrice.IsChecked == true, inputs, out problem, out badKey);
        if (result is null && problem == CarcassProblem.NoGross && !string.IsNullOrWhiteSpace(_gross.Text) && gross is null)
            problem = CarcassProblem.GrossPrecision;
        return result;
    }

    private void Update()
    {
        var result = Compute(out var problem, out var badKey, out var picked, out var anyInput);
        var gross = CarcassUi.Parse(_gross.Text);
        var price = CarcassUi.Parse(_price.Text);
        _total.Text = gross is { } g && price is { } p && g > 0 && p > 0 ? MoneyText.Som(CarcassCalc.PurchaseTotal(g, p)) : "—";
        if (result is null)
        {
            _balance.Text = "";
            _receipt.Text = "";
            _note.Text = "";
            // ошибку показываем, когда уже что-то вписано (пока поля пустые — спокойный экран); 2026-12-13 (аудит Д-1): про вес туши и цену — только после первой попытки «Применить»
            // (раньше «Укажите вес туши» висела сразу при открытии, если вес категории подставился из строки приёмки)
            var text = anyInput && (_applyTried || problem is not (CarcassProblem.NoGross or CarcassProblem.NoPrice)) && !(problem == CarcassProblem.NoLines && _rows.Count == 0) ? CarcassTexts.Problem(problem) : "";
            SectionCards.ShowError(_error, text);
            return;
        }
        SectionCards.ShowError(_error, null);
        _balance.Text = CarcassTexts.Balance(result.Gross, result.Divided, result.Waste, result.WastePercent);
        _receipt.Text = CarcassCalc.IsPlainCost(result)
            ? T($"Приход на склад: {MoneyText.Som(result.ReceiptTotal)} ({MoneyText.Weight(result.Divided)} кг × {MoneyText.Amount(result.CostPerKg)} сом/кг)",
                $"Кампага кирүү: {MoneyText.Som(result.ReceiptTotal)} ({MoneyText.Weight(result.Divided)} кг × {MoneyText.Amount(result.CostPerKg)} сом/кг)",
                $"Delivery to stock: {MoneyText.Som(result.ReceiptTotal)} ({MoneyText.Weight(result.Divided)} kg × {MoneyText.Amount(result.CostPerKg)} som/kg)",
                $"Depoya giriş: {MoneyText.Som(result.ReceiptTotal)} ({MoneyText.Weight(result.Divided)} kg × {MoneyText.Amount(result.CostPerKg)} som/kg)",
                $"Omborga kirim: {MoneyText.Som(result.ReceiptTotal)} ({MoneyText.Weight(result.Divided)} kg × {MoneyText.Amount(result.CostPerKg)} so'm/kg)")
            : T($"Приход на склад: {MoneyText.Som(result.ReceiptTotal)} · себестоимость категорий {MoneyText.Amount(result.CostPerKg)} сом/кг (с отходами)",
                $"Кампага кирүү: {MoneyText.Som(result.ReceiptTotal)} · категориялардын өздүк баасы {MoneyText.Amount(result.CostPerKg)} сом/кг (калдык менен)",
                $"Delivery to stock: {MoneyText.Som(result.ReceiptTotal)} · category cost {MoneyText.Amount(result.CostPerKg)} som/kg (with waste)",
                $"Depoya giriş: {MoneyText.Som(result.ReceiptTotal)} · kategori maliyeti {MoneyText.Amount(result.CostPerKg)} som/kg (fire dahil)",
                $"Omborga kirim: {MoneyText.Som(result.ReceiptTotal)} · kategoriya tannarxi {MoneyText.Amount(result.CostPerKg)} so'm/kg (chiqindi bilan)");
        var diff = result.Total - result.ReceiptTotal;
        _note.Text = diff > 0.5m
            ? T($"Сумма закупки туши {MoneyText.Som(result.Total)} больше прихода на {MoneyText.Som(diff)} — это цена отходов ({MoneyText.Weight(result.Waste)} кг). В аналитике туши она учтена в закупке; поставщику через приход уйдёт только сумма прихода (включите «Отходы входят в цену», чтобы заплатить всю сумму).",
                $"Союштун сатып алуу суммасы кирүүдөн {MoneyText.Som(diff)} көп — бул калдыктын баасы ({MoneyText.Weight(result.Waste)} кг). Союштун аналитикасында ал сатып алууга киргизилген; жеткирүүчүгө кирүү аркылуу кирүүнүн суммасы гана кетет (бүт сумманы төлөө үчүн «Калдык баага кирет» күйгүзүңүз).",
                $"The carcass purchase total {MoneyText.Som(result.Total)} is {MoneyText.Som(diff)} more than the delivery — this is the price of the waste ({MoneyText.Weight(result.Waste)} kg). The carcass analytics counts it in the purchase; only the delivery amount goes to the supplier through the delivery (turn on “Waste is included in the price” to pay the whole amount).",
                $"Karkas alış tutarı girişten {MoneyText.Som(diff)} fazla — bu firenin fiyatı ({MoneyText.Weight(result.Waste)} kg). Karkas analizinde alışa dahildir; tedarikçiye giriş üzerinden yalnızca giriş tutarı gider (tüm tutarı ödemek için «Fire fiyata dahil» seçeneğini açın).",
                $"Tusha xarid summasi kirimdan {MoneyText.Som(diff)} ko'p — bu chiqindi narxi ({MoneyText.Weight(result.Waste)} kg). Tusha tahlilida u xaridga kiritilgan; yetkazib beruvchiga kirim orqali faqat kirim summasi ketadi (butun summani to'lash uchun «Chiqindi narxga kiradi» ni yoqing).")
            : "";
        // 2026-12-13 (аудит Т-3): остаток, который цена в 4 знака убрать уже не может (обычно у граммов), — показываем числом, а не прячем
        var rounding = result.RoundingDelta;
        if (Math.Abs(rounding) >= 0.01m)
            _note.Text = (string.IsNullOrEmpty(_note.Text) ? "" : _note.Text + "\n") + T($"Расхождение округления цены: {MoneyText.Som(rounding)} (цена за единицу хранится до 4 знаков).",
                $"Баанын тегеректөө айырмасы: {MoneyText.Som(rounding)} (бирдиктин баасы 4 белгиге чейин сакталат).",
                $"Price rounding difference: {MoneyText.Som(rounding)} (the unit price is stored to 4 decimals).",
                $"Fiyat yuvarlama farkı: {MoneyText.Som(rounding)} (birim fiyatı 4 basamağa kadar saklanır).",
                $"Narx yaxlitlash farqi: {MoneyText.Som(rounding)} (birlik narxi 4 xonagacha saqlanadi).");
    }

    private void Apply()
    {
        _applyTried = true;
        var result = Compute(out var problem, out var badKey, out var picked, out _);
        if (result is null)
        {
            SectionCards.ShowError(_error, CarcassTexts.Problem(problem), problem is CarcassProblem.NoGross or CarcassProblem.GrossPrecision or CarcassProblem.TooBig ? _gross : problem == CarcassProblem.NoPrice ? _price : null);
            return;
        }
        if (!_hasSupplier)
        {
            SectionCards.ShowError(_error, T("Выберите поставщика в приёмке: без него приход не создаётся, и туша не попадёт в журнал.",
                "Кабыл алууда жеткирүүчүнү тандаңыз: ансыз кирүү түзүлбөйт, союш журналга түшпөйт.",
                "Choose the supplier in receiving: without one no delivery is created and the carcass does not reach the journal.",
                "Mal kabulde tedarikçiyi seçin: onsuz giriş oluşmaz ve karkas deftere düşmez.",
                "Qabulda yetkazib beruvchini tanlang: busiz kirim yaratilmaydi va tusha jurnalga tushmaydi."));
            return;
        }
        var info = _info.Read();
        for (var i = 0; i < picked.Count; i++)
        {
            var row = picked[i];
            var part = result.Lines[i];
            var pieceWeight = CarcassCalc.IsWeightUnit(row.Line.Unit) ? 0m : CarcassUi.Parse(row.Piece.Text) ?? 0m;
            if (row.Line.CarcassOn)
                row.Line.SetCarcass(false); // «Выход мяса» и «Туша» у одной строки не совмещаются
            row.Line.CarcassSplit = new CarcassSplitTag(_carcassId, _number, result.Gross, result.PricePerKg, _wasteInPrice.IsChecked == true, result.CostPerKg, pieceWeight)
            {
                Kind = info.Kind, KindText = info.KindText, Name = info.Name, ArrivedAt = info.Arrived, // 2026-12-18: вид, название и дата поступления идут в метку каждой строки
            };
            row.Line.Quantity = (double)part.Qty;
            row.Line.PurchasePrice = (double)part.PurchasePerUnit;
            row.Line.LockPurchase(); // цену посчитали из туши — смена поставщика её не подменяет
        }
        foreach (var row in _rows.Where(r => r.Pick.IsChecked != true && r.Line.CarcassSplit is not null))
            row.Line.CarcassSplit = null; // строку сняли с туши — остаётся обычной строкой приёмки
        Applied = true;
        Close();
    }

    private void ClearTags()
    {
        foreach (var row in _rows.Where(r => r.Line.CarcassSplit is not null))
            row.Line.CarcassSplit = null;
        _tagged = false;
        Applied = true;
        Close();
    }

    /// <summary>Открыть окно над приёмкой. true — разделение применено (строки изменены).</summary>
    public static async Task<bool> OpenAsync(Window owner, IReadOnlyList<ReceivingLineVm> lines, bool hasSupplier)
    {
        var dialog = new CarcassSplitDialog(lines, hasSupplier);
        dialog.Opened += (_, _) =>
        {
            var first = string.IsNullOrWhiteSpace(dialog._gross.Text) ? dialog._gross : dialog._price;
            first.Focus();
            first.SelectAll();
        };
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return dialog.Applied;
    }
}
