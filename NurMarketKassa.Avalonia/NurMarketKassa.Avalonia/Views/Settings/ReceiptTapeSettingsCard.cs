using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>2026-12-01 (владелец: «QR-код невозможно настроить», «очень большой отступ сверху и снизу чека»; кнопки на странице «Печать» «гуляли»):
/// карточка «Отступы и QR чека» — отступы сверху/снизу (мм), размер, положение и подпись QR, предпросмотр («бумага» в масштабе 1:2) и «Пробная печать QR».
/// Построена в коде, ВСЕ строки — один столбец и фиксированные по высоте элементы (44), поэтому ничего не смещается при смене размера окна и масштаба.</summary>
public sealed class ReceiptTapeSettingsCard : Border
{
    private readonly NumericUpDown _top = new() { Minimum = 0, Maximum = ReceiptMargins.MaxMm, Increment = 1, FormatString = "0", Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly NumericUpDown _bottom = new() { Minimum = 0, Maximum = ReceiptMargins.MaxMm, Increment = 1, FormatString = "0", Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _size = new() { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _align = new() { Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _caption = new() { Height = 44, MaxLength = 40 };
    // 2026-12-04 (компактный чек по примеру владельца): вид чека продажи.
    private readonly ComboBox _style = new() { Name = "ReceiptStyleCombo", Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Border _paper = new() { Width = PaperPx, Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _paperBody = new() { Orientation = Orientation.Vertical };
    private bool _loading;

    /// <summary>Ширина «бумаги» предпросмотра: ровно половина 576 точек ленты 80 мм (масштаб 1:2, 1 мм = 4 px).</summary>
    public const int PaperPx = 288;

    public Button TestButton { get; } = new() { Height = 44, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 6) };

    public ReceiptTapeSettingsCard()
    {
        Classes.Add("SettingsCard");
        Padding = new Thickness(16);
        _paper.Child = _paperBody;
        TestButton.Classes.Add("PrintGoldButton");
        TestButton.Content = Tr.T("Пробная печать QR", "QR сынак басуу", "Test print QR", "QR deneme baskısı", "QR sinov chop etish");

        foreach (var s in new[]
                 {
                     Tr.T("Маленький", "Кичине", "Small", "Küçük", "Kichik"),
                     Tr.T("Средний", "Орточо", "Medium", "Orta", "O'rtacha"),
                     Tr.T("Большой", "Чоң", "Large", "Büyük", "Katta"),
                 })
            _size.Items.Add(new ComboBoxItem { Content = s });
        foreach (var s in new[]
                 {
                     Tr.T("По левому краю", "Сол жакта", "Left", "Sola", "Chapda"),
                     Tr.T("По центру", "Ортодо", "Center", "Ortaya", "Markazda"),
                     Tr.T("По правому краю", "Оң жакта", "Right", "Sağa", "O'ngda"),
                 })
            _align.Items.Add(new ComboBoxItem { Content = s });
        _caption.Watermark = Tr.T("Без подписи", "Жазуусуз", "No caption", "Yazısız", "Yozuvsiz");
        _style.Items.Add(new ComboBoxItem { Content = Tr.T("Обычный", "Кадимки", "Standard", "Standart", "Oddiy") });
        _style.Items.Add(new ComboBoxItem { Content = Tr.T("Компактный", "Ыкчам", "Compact", "Kompakt", "Ixcham") });

        var root = new StackPanel { Spacing = 12 };
        root.Children.Add(new ThemedText("NurFontBody") { Text = Tr.T("Отступы и QR чека", "Чектин отступтары жана QR", "Receipt margins and QR", "Fiş boşlukları ve QR", "Chek chetlari va QR"), Classes = { "SettingsCardTitle" } });
        root.Children.Add(Hint(Tr.T(
            "Если лента выходит с большим пустым местом — уменьшите отступы. Нижний отступ должен быть достаточным, чтобы нож не задевал последнюю строку: у многих принтеров нужно не меньше 6–8 мм.",
            "Лента чоң бош жер менен чыкса — отступтарды кичирейтиңиз. Төмөнкү отступ бычак акыркы сапка тийбегендей жетиштүү болушу керек: көптөгөн принтерлерде 6–8 мм кем эмес.",
            "If the tape comes out with a large blank space, reduce the margins. The bottom margin must be enough for the cutter not to touch the last line: many printers need at least 6–8 mm.",
            "Şerit büyük boşlukla çıkıyorsa boşlukları azaltın. Alt boşluk, bıçağın son satıra değmeyeceği kadar olmalı: birçok yazıcı için en az 6–8 mm gerekir.",
            "Lenta katta bo'sh joy bilan chiqsa — chetlarni kamaytiring. Pastki chet pichoq oxirgi qatorga tegmasligi uchun yetarli bo'lishi kerak: ko'p printerlarda kamida 6–8 mm kerak.")));
        root.Children.Add(Field(Tr.T("Вид чека продажи", "Сатуу чегинин көрүнүшү", "Sales receipt layout", "Satış fişi görünümü", "Savdo cheki ko'rinishi"), _style));
        root.Children.Add(Hint(StyleHint));
        root.Children.Add(Field(Tr.T("Отступ сверху (мм)", "Жогорку отступ (мм)", "Top margin (mm)", "Üst boşluk (mm)", "Yuqori chet (mm)"), _top));
        root.Children.Add(Field(Tr.T("Отступ снизу перед отрезкой (мм)", "Кесүүдөн мурунку төмөнкү отступ (мм)", "Bottom margin before cut (mm)", "Kesmeden önce alt boşluk (mm)", "Kesishdan oldin pastki chet (mm)"), _bottom));
        root.Children.Add(Field(Tr.T("Размер QR", "QR өлчөмү", "QR size", "QR boyutu", "QR o'lchami"), _size));
        root.Children.Add(Field(Tr.T("Положение QR", "QR орду", "QR position", "QR konumu", "QR joylashuvi"), _align));
        root.Children.Add(Field(Tr.T("Подпись над QR (пусто — без подписи)", "QR үстүндөгү жазуу (бош — жазуусуз)", "Caption above QR (empty — none)", "QR üstündeki yazı (boş — yazısız)", "QR ustidagi yozuv (bo'sh — yozuvsiz)"), _caption));
        root.Children.Add(new TextBlock { Text = Tr.T("Предпросмотр", "Алдын ала көрүү", "Preview", "Önizleme", "Oldindan ko'rish"), Classes = { "FieldLabel" } });
        root.Children.Add(_paper);
        root.Children.Add(Hint(Tr.T(
            "Графический чек: размер и положение QR действуют так же, подпись печатается только в текстовом режиме.",
            "Графикалык чек: QR өлчөмү жана орду ошондой эле иштейт, жазуу тексттик режимде гана басылат.",
            "Graphic receipt: QR size and position apply the same way; the caption is printed in text mode only.",
            "Grafik fiş: QR boyutu ve konumu aynı şekilde geçerlidir, yazı yalnızca metin modunda basılır.",
            "Grafik chek: QR o'lchami va joylashuvi xuddi shunday ishlaydi, yozuv faqat matn rejimida chop etiladi.")));
        root.Children.Add(TestButton);
        Child = root;

        _top.ValueChanged += (_, _) => Refresh();
        _bottom.ValueChanged += (_, _) => Refresh();
        _size.SelectionChanged += (_, _) => Refresh();
        _align.SelectionChanged += (_, _) => Refresh();
        _caption.TextChanged += (_, _) => Refresh();
        Load(UserPreferences.Instance);
    }

    /// <summary>2026-12-04: пояснение к виду чека — общее для карточки и редактора чека.</summary>
    internal static string StyleHint => Tr.T(
        "Компактный: товар в две строки, внизу QR слева и реквизиты справа; размер шрифта чека из настроек на него не действует. Фискальный чек eKassa — тоже компактный, если сервер прислал все данные; иначе текст сервера.",
        "Ыкчам: товар эки сапта, астында солдо QR жана оңдо реквизиттер; жөндөөлөрдөгү чек шрифтинин өлчөмү ага таасир этпейт. eKassa фискалдык чеги да ыкчам, эгер сервер бардык маалыматты жиберсе; болбосо сервердин тексти.",
        "Compact: each item in two lines, QR on the left and details on the right at the bottom; the receipt font size setting does not apply to it. An eKassa fiscal receipt is compact too when the server sends all its data; otherwise the server text.",
        "Kompakt: her ürün iki satır, altta solda QR, sağda bilgiler; ayarlardaki fiş yazı boyutu ona uygulanmaz. eKassa mali fişi de sunucu tüm bilgileri gönderirse kompakt; aksi halde sunucu metni.",
        "Ixcham: har bir tovar ikki qatorda, pastda chapda QR, o'ngda rekvizitlar; sozlamalardagi chek shrifti o'lchami unga ta'sir qilmaydi. eKassa fiskal cheki ham server barcha ma'lumotni yuborsa ixcham; aks holda server matni.");

    /// <summary>2026-12-04: выбран «Компактный» чек (ещё не сохранённое значение поля).</summary>
    public bool Compact { get => _style.SelectedIndex == 1; set => _style.SelectedIndex = value ? 1 : 0; }

    private static TextBlock Hint(string text) => new() { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Classes = { "FieldLabel" } };

    private static StackPanel Field(string label, Control c)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(new TextBlock { Text = label, Classes = { "FieldLabel" }, TextWrapping = TextWrapping.Wrap });
        p.Children.Add(c);
        return p;
    }

    public int SizeIndex => Math.Clamp(_size.SelectedIndex, 0, 2);
    public int AlignIndex => ReceiptQrSizes.Align(_align.SelectedIndex);
    public int TopMm => ReceiptMargins.ClampMm((int)Math.Round((double)(_top.Value ?? ReceiptMargins.DefaultTopMm)));
    public int BottomMm => ReceiptMargins.ClampMm((int)Math.Round((double)(_bottom.Value ?? ReceiptMargins.DefaultBottomMm)));

    /// <summary>Подпись: текст как в стандартной подписи — null (стандартная, следует языку); пустая строка в поле = «без подписи».</summary>
    public string? CaptionValue
    {
        get
        {
            var t = (_caption.Text ?? "").Trim();
            return string.Equals(t, ReceiptQrSizes.Caption(null), StringComparison.Ordinal) ? null : t;
        }
    }

    /// <summary>2026-12-02: текущие значения полей (в т. ч. ещё не сохранённые) — «Редактор чека» открывается с ними.</summary>
    public ReceiptTapeLook Look => new(TopMm, BottomMm, SizeIndex, AlignIndex, CaptionValue);

    /// <summary>2026-12-02: «Редактор чека» сохранил отступы и QR — карточка показывает то же (иначе «Сохранить» страницы записало бы старые значения поверх).</summary>
    public void SetLook(ReceiptTapeLook look)
    {
        var p = new UserPreferences { ReceiptCompact = Compact }; // 2026-12-04: вид чека этим не меняется
        look.ApplyTo(p);
        Load(p);
    }

    public void Load(UserPreferences p)
    {
        _loading = true;
        _top.Value = p.ReceiptTopMarginMm;
        _bottom.Value = p.ReceiptBottomMarginMm;
        _size.SelectedIndex = Math.Clamp(p.ReceiptQrSize, 0, 2);
        _align.SelectedIndex = ReceiptQrSizes.Align(p.ReceiptQrAlign);
        _caption.Text = ReceiptQrSizes.Caption(p.ReceiptQrCaption);
        Compact = p.ReceiptCompact;
        _loading = false;
        Refresh();
    }

    public void Apply(UserPreferences p)
    {
        p.ReceiptTopMarginMm = TopMm;
        p.ReceiptBottomMarginMm = BottomMm;
        p.ReceiptQrSize = SizeIndex;
        p.ReceiptQrAlign = AlignIndex;
        p.ReceiptQrCaption = CaptionValue;
        p.ReceiptCompact = Compact;
    }

    /// <summary>Предпросмотр «бумаги» 1:2 (1 мм = 4 px, 1 точка принтера = 0,5 px): верхний отступ, подпись, QR по раскладке печати, нижний отступ и линия отреза.</summary>
    private void Refresh()
    {
        if (_loading)
            return;
        _paperBody.Children.Clear();
        _paperBody.Children.Add(new Border { Height = TopMm * 4 });
        var caption = (_caption.Text ?? "").Trim();
        var align = AlignIndex;
        var qr = new ReceiptQrView { Data = ReceiptQrSizes.TestUrl, Dark = Brushes.Black, Light = Brushes.White };
        var modules = qr.Modules > 0 ? qr.Modules : 41;
        var (scale, left, size) = ReceiptQrSizes.Layout(modules, ReceiptQrSizes.ModuleDots(SizeIndex), align, 576);
        if (caption.Length > 0)
            _paperBody.Children.Add(new TextBlock
            {
                Text = caption.ToUpperInvariant(), Foreground = Brushes.Black, FontSize = 12, FontWeight = FontWeight.SemiBold, // 2026-12-05: кегль не меньше 12
                HorizontalAlignment = align == 0 ? HorizontalAlignment.Left : align == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                Margin = new Thickness(4, 4, 4, 0),
            });
        if (scale >= 3)
        {
            qr.Size = size / 2.0;
            qr.HorizontalAlignment = HorizontalAlignment.Left;
            qr.Margin = new Thickness(left / 2.0, 0, 0, 0);
            _paperBody.Children.Add(qr);
        }
        _paperBody.Children.Add(new Border { Height = BottomMm * 4 });
        _paperBody.Children.Add(new Border { Height = 1, Background = Brushes.Gray, Opacity = 0.6 });
    }
}
