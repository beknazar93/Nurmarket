using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-10 (просьба владельца «скидочный купон: печать на чековом принтере, именной или на предъявителя, 7/12/24/31 применений, статус клиента по посещаемости»): раздел «Скидочные
/// купоны» программы владельца (и «Доп. функции» кассы на «Старте», «Мини», «Своё»). Две вкладки: «Выдать» (кому, скидка % или суммой, число применений, срок, минимальный чек, тексты на купоне,
/// логотип, копии; живой предпросмотр ленты; «Выдать и напечатать») и «Выданные» (осталось применений, срок, «Заблокировать», «Напечатать ещё раз»). Выдают и блокируют только владелец и
/// администратор; в реестре компании — только хэши кодов (<see cref="CouponRegistry"/>), коды выданных купонов хранятся зашифрованно на этом ПК (<see cref="CouponCodeVault"/>).
/// ВАЖНО (сказано в окне): счётчик применений пока локальный — у каждой кассы свой, общий счётчик появится после ответа сервера. Принтер наклеек — позже.</summary>
public sealed partial class CouponsWindow : Window, IOwnerSection
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>Роль «владелец или администратор» — пункт меню и окно доступны только им (как «Акции»).</summary>
    public static bool CanOffer()
    {
        try
        {
            if (App.GetRequiredService<NurMarketKassa.Core.Contracts.IAutonomousAuthService>().IsCurrentSessionAutonomous)
                return false;
            return PermissionService.IsOwnerOrAdmin(App.GetRequiredService<IAuthApiService>().UserPayload);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    // Подмены для проверок (окно выбора клиента, файл логотипа и «настройки магазина загружены» в тестах не нужны); в программе — null.
    public static Func<Window, Task<ClientOption?>>? PickClientOverride;
    public static Func<Window, Task<string?>>? PickLogoOverride;
    public static bool? CanWriteOverride;

    private enum Tab { Issue, Issued }

    private static readonly int[] UsesPresets = [7, 12, 24, 31];
    private static readonly (int Days, Func<string> Text)[] Validities =
    [
        (7, () => T("7 дней", "7 күн", "7 days", "7 gün", "7 kun")),
        (14, () => T("14 дней", "14 күн", "14 days", "14 gün", "14 kun")),
        (30, () => T("30 дней", "30 күн", "30 days", "30 gün", "30 kun")),
        (60, () => T("60 дней", "60 күн", "60 days", "60 gün", "60 kun")),
        (90, () => T("90 дней", "90 күн", "90 days", "90 gün", "90 kun")),
        (365, () => T("1 год", "1 жыл", "1 year", "1 yıl", "1 yil")),
        (0, () => T("Без срока", "Мөөнөтсүз", "No expiry", "Süresiz", "Muddatsiz")),
    ];

    private readonly Grid _root;
    private readonly Grid _issueView;
    private readonly Grid _issuedView;
    private readonly Dictionary<Tab, Button> _tabButtons = new();
    private Tab _tab = Tab.Issue;

    // ── форма выдачи ──
    private bool _personal;
    private bool _percent = true;
    private int _uses = 7;
    private bool _customUses;
    private ClientOption? _client;
    private int? _clientReceipts;
    private VisitLevel _clientLevel;
    private CancellationTokenSource? _statusCts;
    private readonly Button _bearerButton, _personalButton, _percentButton, _sumButton;
    private readonly Button[] _usesButtons;
    private readonly Button _customUsesButton;
    private readonly TextBox _valueBox, _customUsesBox, _minBox, _titleBox, _textBox, _termsBox;
    private readonly TextBlock _unitText;
    private readonly ComboBox _validity, _copies, _statusMark;
    private readonly StackPanel _clientPanel;
    private readonly Button _pickClient;
    private readonly TextBlock _clientText, _statusText;
    private readonly CheckBox _logoCheck, _statusCheck;
    private readonly Button _logoButton;
    private readonly TextBlock _logoText;
    private string? _logoPath;
    private readonly TextBlock _error;
    private readonly TextBlock _notice;
    private readonly Button _issueAndPrint, _issueOnly;
    private readonly TextBlock _previewTop, _previewBottom;
    private readonly ReceiptQrView _previewQr = new() { Size = 130, Dark = Brushes.Black, Light = Brushes.White };
    private bool _building = true;

    public CouponsWindow()
    {
        Title = T("Скидочные купоны", "Арзандатуу купондору", "Discount coupons", "İndirim kuponları", "Chegirma kuponlari");
        Width = 1100;
        Height = 760;
        Use(this, BackgroundProperty, "BrushWindowBackdrop");

        var template = CouponTemplate.Load();
        _logoPath = template.LogoPath;

        // ── шапка ──
        var intro = new ThemedText("NurFontCaption") {
            Text = T("Купон на скидку: печатается на чековую ленту с QR, кассир сканирует его в чеке — касса сама ставит скидку. Выдают и блокируют только владелец и администратор.",
                "Арзандатуу купону: чек тилкесине QR менен басылат, кассир аны чекте сканерлейт — касса арзандатууну өзү коёт. Купонду ээси жана администратор гана берет жана бөгөттөйт.",
                "A discount coupon is printed on the receipt tape with a QR; the cashier scans it in the receipt and the till applies the discount itself. Only the owner and administrators issue and block coupons.",
                "İndirim kuponu fiş rulosuna QR ile yazdırılır; kasiyer fişte okutur, kasa indirimi kendisi uygular. Kuponları yalnızca sahip ve yönetici verir ve engeller.",
                "Chegirma kuponi chek lentasiga QR bilan chop etiladi; kassir uni chekda skanerlaydi — kassa chegirmani o'zi qo'yadi. Kuponlarni faqat egasi va administrator beradi va bloklaydi."),
            TextWrapping = TextWrapping.Wrap,
        };
        Use(intro, TextBlock.ForegroundProperty, "BrushTextSoft");
        var honest = new ThemedText("NurFontCaption") {
            Text = T("Пока сервер не считает применения, у каждой кассы свой счётчик: на двух кассах купон на 7 применений может сработать до 14 раз.",
                "Сервер колдонууларды эсептебегиче, ар бир кассанын өз эсептегичи бар: эки кассада 7 колдонуулуу купон 14 жолуга чейин иштеши мүмкүн.",
                "Until the server counts uses, every till has its own counter: on two tills a coupon with 7 uses can work up to 14 times.",
                "Sunucu kullanımları saymadığı sürece her kasanın kendi sayacı var: iki kasada 7 kullanımlık bir kupon 14 kereye kadar çalışabilir.",
                "Server qo'llanishlarni sanamaguncha har bir kassaning o'z hisoblagichi bor: ikki kassada 7 ta qo'llanishli kupon 14 martagacha ishlashi mumkin."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        };
        Use(honest, TextBlock.ForegroundProperty, "BrushWarning");
        honest.Name = "CouponCounterNote";
        honest.IsVisible = !CouponsApi.ServerMode; // 2026-12-10: купоны на сервере — счётчик общий; плашка нужна только при запасном (локальном) пути

        var tabsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var tab in new[] { Tab.Issue, Tab.Issued })
        {
            var t = tab;
            var b = UiKit.Seg(t == Tab.Issue ? T("Выдать", "Берүү", "Issue", "Ver", "Berish") : T("Выданные", "Берилгендер", "Issued", "Verilenler", "Berilganlar"), t == _tab);
            b.Name = t == Tab.Issue ? "CouponTabIssue" : "CouponTabIssued";
            b.Click += (_, _) => ShowTab(t);
            _tabButtons[t] = b;
            tabsPanel.Children.Add(b);
        }
        var tabs = UiKit.Segment(tabsPanel);
        tabs.HorizontalAlignment = HorizontalAlignment.Left;
        tabs.Margin = new Thickness(0, 10, 0, 10);

        // ── форма: кому ──
        _bearerButton = UiKit.Seg(T("На предъявителя", "Алып келгенге", "To bearer", "Hamiline", "Taqdim etuvchiga"), true);
        _personalButton = UiKit.Seg(T("Именной", "Жеке", "Personal", "Kişisel", "Shaxsiy"), false);
        _bearerButton.Name = "CouponBearer";
        _personalButton.Name = "CouponPersonal";
        _bearerButton.Click += (_, _) => SetPersonal(false);
        _personalButton.Click += (_, _) => SetPersonal(true);
        _pickClient = UiKit.Ghost(this, T("Выбрать клиента…", "Кардарды тандоо…", "Choose a customer…", "Müşteri seç…", "Mijozni tanlash…"));
        _pickClient.Name = "CouponPickClient";
        _pickClient.Click += async (_, _) => await PickClientAsync().ConfigureAwait(true);
        _clientText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Name = "CouponClientText" };
        _statusText = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, Name = "CouponClientStatus" };
        Use(_statusText, TextBlock.ForegroundProperty, "BrushTextSoft");
        _statusMark = new ComboBox { MinHeight = 44, MinWidth = 220, Name = "CouponStatusMark" };
        foreach (var text in new[]
                 {
                     T("Статус: по чекам (авто)", "Статус: чектер боюнча (авто)", "Status: by receipts (auto)", "Durum: fişlere göre (otomatik)", "Maqom: cheklar bo'yicha (avto)"),
                     ClientVisitStatus.Name(VisitLevel.Casual), ClientVisitStatus.Name(VisitLevel.Regular), ClientVisitStatus.Name(VisitLevel.Vip),
                 })
            _statusMark.Items.Add(text);
        _statusMark.SelectedIndex = 0;
        AutomationProperties.SetName(_statusMark, T("Отметка статуса клиента", "Кардардын статус белгиси", "Customer status mark", "Müşteri durum işareti", "Mijoz maqomi belgisi"));
        _statusMark.SelectionChanged += (_, _) => OnStatusMarkChanged();
        var pickRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pickClient, _clientText } };
        _clientPanel = new StackPanel { Spacing = 6, IsVisible = false, Children = { pickRow, _statusText, _statusMark } };

        // ── скидка ──
        _percentButton = UiKit.Seg(T("Процент", "Пайыз", "Percent", "Yüzde", "Foiz"), true);
        _sumButton = UiKit.Seg(T("Сумма", "Сумма", "Amount", "Tutar", "Summa"), false);
        _percentButton.Name = "CouponKindPercent";
        _sumButton.Name = "CouponKindSum";
        _percentButton.Click += (_, _) => SetPercent(true);
        _sumButton.Click += (_, _) => SetPercent(false);
        _valueBox = SectionCards.Field(UiKit.Input(this, "10", 44));
        _valueBox.Width = 120;
        _valueBox.Text = "10";
        _valueBox.Name = "CouponValue";
        AutomationProperties.SetName(_valueBox, T("Размер скидки", "Арзандатуу өлчөмү", "Discount size", "İndirim miktarı", "Chegirma miqdori"));
        _valueBox.TextChanged += (_, _) => RefreshPreview();
        _unitText = new ThemedText("NurFontSubtitle") { Text = "%", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

        // ── применения ──
        _usesButtons = UsesPresets.Select(n => UiKit.Chip(this, n.ToString(CultureInfo.InvariantCulture), n == 7)).ToArray();
        for (var i = 0; i < _usesButtons.Length; i++)
        {
            var n = UsesPresets[i];
            _usesButtons[i].Name = "CouponUses" + n;
            _usesButtons[i].Click += (_, _) => SetUses(n, custom: false);
        }
        _customUsesButton = UiKit.Chip(this, T("Своё…", "Өзүңүз…", "Custom…", "Özel…", "O'zingiz…"), false);
        _customUsesButton.Name = "CouponUsesCustom";
        _customUsesButton.Click += (_, _) => SetUses(_uses, custom: true);
        _customUsesBox = SectionCards.Field(UiKit.Input(this, "1–1000", 44));
        _customUsesBox.Width = 110;
        _customUsesBox.IsVisible = false;
        _customUsesBox.Name = "CouponUsesBox";
        AutomationProperties.SetName(_customUsesBox, T("Своё число применений", "Колдонуунун өз саны", "Custom number of uses", "Özel kullanım sayısı", "O'zingizning qo'llanish soni"));
        _customUsesBox.TextChanged += (_, _) =>
        {
            if (int.TryParse(_customUsesBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                _uses = n;
            RefreshPreview();
        };

        // ── срок и минимум ──
        _validity = new ComboBox { MinHeight = 44, MinWidth = 180, Name = "CouponValidity" };
        foreach (var v in Validities)
            _validity.Items.Add(v.Text());
        _validity.SelectedIndex = 2; // 30 дней — по умолчанию
        AutomationProperties.SetName(_validity, T("Срок действия", "Мөөнөтү", "Valid for", "Geçerlilik", "Amal qilish muddati"));
        _validity.SelectionChanged += (_, _) => RefreshPreview();
        _minBox = SectionCards.Field(UiKit.Input(this, T("Без минимума", "Минимумсуз", "No minimum", "Minimum yok", "Minimumsiz"), 44));
        _minBox.Width = 180;
        _minBox.Name = "CouponMinReceipt";
        AutomationProperties.SetName(_minBox, T("Минимальная сумма чека", "Чектин минималдуу суммасы", "Minimum receipt amount", "Minimum fiş tutarı", "Chekning minimal summasi"));
        _minBox.TextChanged += (_, _) => RefreshPreview();

        // ── тексты, логотип, копии ──
        _titleBox = SectionCards.Field(UiKit.Input(this, "", 44));
        _titleBox.Text = template.Title;
        _titleBox.MaxLength = 40;
        _titleBox.Name = "CouponTitle";
        AutomationProperties.SetName(_titleBox, T("Заголовок купона", "Купондун башкы сабы", "Coupon title", "Kupon başlığı", "Kupon sarlavhasi"));
        _textBox = SectionCards.Field(UiKit.Input(this, "", 44));
        _textBox.Text = template.Text;
        _textBox.MaxLength = 120;
        _textBox.Name = "CouponText";
        AutomationProperties.SetName(_textBox, T("Текст на купоне", "Купондогу текст", "Text on the coupon", "Kuponun metni", "Kupondagi matn"));
        _termsBox = SectionCards.Field(UiKit.Input(this, "", 44));
        _termsBox.Text = template.Terms;
        _termsBox.MaxLength = 200;
        _termsBox.Name = "CouponTerms";
        AutomationProperties.SetName(_termsBox, T("Условия на купоне", "Купондогу шарттар", "Terms on the coupon", "Kupondaki koşullar", "Kupondagi shartlar"));
        foreach (var box in new[] { _titleBox, _textBox, _termsBox })
            box.TextChanged += (_, _) => RefreshPreview();
        _logoCheck = new CheckBox { Content = T("Логотип", "Логотип", "Logo", "Logo", "Logotip"), IsChecked = template.ShowLogo, Name = "CouponLogoCheck", MinHeight = 44 };
        _logoCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        _logoButton = UiKit.Ghost(this, T("Выбрать файл…", "Файлды тандоо…", "Choose a file…", "Dosya seç…", "Faylni tanlash…"));
        _logoButton.Name = "CouponLogoFile";
        _logoButton.Click += async (_, _) => await PickLogoAsync().ConfigureAwait(true);
        _logoText = new ThemedText("NurFontCaption") { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };
        Use(_logoText, TextBlock.ForegroundProperty, "BrushTextSoft");
        _statusCheck = new CheckBox { Content = T("Статус клиента на купоне", "Купондо кардардын статусу", "Customer status on the coupon", "Kuponda müşteri durumu", "Kuponda mijoz maqomi"), IsChecked = template.ShowStatus, Name = "CouponStatusCheck", MinHeight = 44 };
        _statusCheck.IsCheckedChanged += (_, _) => RefreshPreview();
        _copies = new ComboBox { MinHeight = 44, MinWidth = 90, Name = "CouponCopies" };
        for (var i = 1; i <= 5; i++)
            _copies.Items.Add(i.ToString(CultureInfo.InvariantCulture));
        _copies.SelectedIndex = Math.Clamp(template.Copies, 1, 5) - 1;
        AutomationProperties.SetName(_copies, T("Копий", "Көчүрмө", "Copies", "Kopya", "Nusxa"));

        _error = SectionCards.ErrorText(this);
        _error.Name = "CouponError";
        _notice = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false, Name = "CouponNotice" };
        Use(_notice, TextBlock.ForegroundProperty, "BrushTextSoft");
        _issueAndPrint = UiKit.Primary(this, T("Выдать и напечатать", "Берүү жана басып чыгаруу", "Issue and print", "Ver ve yazdır", "Berish va chop etish"));
        _issueAndPrint.Name = "CouponIssuePrint";
        _issueAndPrint.Click += async (_, _) => await IssueAsync(print: true).ConfigureAwait(true);
        _issueOnly = UiKit.Ghost(this, T("Только выдать", "Берүү гана", "Issue only", "Yalnız ver", "Faqat berish"));
        _issueOnly.Name = "CouponIssueOnly";
        _issueOnly.Click += async (_, _) => await IssueAsync(print: false).ConfigureAwait(true);

        // ── раскладка формы ──
        var form = new StackPanel { Spacing = 14 };
        form.Children.Add(Group(T("Кому", "Кимге", "For whom", "Kime", "Kimga"), UiKit.Segment(new StackPanel { Orientation = Orientation.Horizontal, Children = { _bearerButton, _personalButton } }), _clientPanel));
        form.Children.Add(Group(T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma"),
            UiKit.Segment(new StackPanel { Orientation = Orientation.Horizontal, Children = { _percentButton, _sumButton } }),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { _valueBox, _unitText } }));
        var usesRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in _usesButtons)
            usesRow.Children.Add(new Border { Margin = new Thickness(0, 0, 8, 8), Child = b });
        usesRow.Children.Add(new Border { Margin = new Thickness(0, 0, 8, 8), Child = _customUsesButton });
        usesRow.Children.Add(new Border { Margin = new Thickness(0, 0, 8, 8), Child = _customUsesBox });
        form.Children.Add(Group(T("Сколько раз можно применить (один раз — один чек)", "Канча жолу колдонсо болот (бир жолу — бир чек)", "How many times it can be used (one use — one receipt)",
            "Kaç kez kullanılabilir (bir kullanım — bir fiş)", "Necha marta qo'llash mumkin (bir marta — bitta chek)"), usesRow));
        var termRow = new WrapPanel { Orientation = Orientation.Horizontal };
        termRow.Children.Add(Labeled(T("Срок действия", "Мөөнөтү", "Valid for", "Geçerlilik", "Amal qilish muddati"), _validity));
        termRow.Children.Add(Labeled(T("Минимальная сумма чека", "Чектин минималдуу суммасы", "Minimum receipt amount", "Minimum fiş tutarı", "Chekning minimal summasi"), _minBox));
        form.Children.Add(termRow);
        var printRow = new WrapPanel { Orientation = Orientation.Horizontal };
        printRow.Children.Add(new Border { Margin = new Thickness(0, 0, 16, 0), Child = _logoCheck });
        printRow.Children.Add(new Border { Margin = new Thickness(0, 0, 16, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _logoButton, _logoText } } });
        printRow.Children.Add(new Border { Margin = new Thickness(0, 0, 16, 0), Child = _statusCheck });
        printRow.Children.Add(Labeled(T("Копий", "Көчүрмө", "Copies", "Kopya", "Nusxa"), _copies));
        form.Children.Add(Group(T("Что напечатать", "Эмне басып чыгаруу", "What to print", "Ne yazdırılacak", "Nima chop etiladi"),
            Labeled(T("Заголовок", "Башкы сап", "Title", "Başlık", "Sarlavha"), _titleBox, stretch: true),
            Labeled(T("Текст", "Текст", "Text", "Metin", "Matn"), _textBox, stretch: true),
            Labeled(T("Условия", "Шарттар", "Terms", "Koşullar", "Shartlar"), _termsBox, stretch: true),
            printRow));
        // 2026-12-11 (аудит 11.12, блокер 8): «Выдать и напечатать» / «Только выдать» и строки ошибки/итога — закреплённым подвалом под прокруткой формы (раньше — в самом низу прокрутки,
        // на 1366×768 и 1024×640 кнопок не было видно вовсе). Форма прокручивается над подвалом.
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 0), Child = _issueAndPrint });
        buttons.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 0), Child = _issueOnly });
        var formScroll = new ScrollViewer { Content = form, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 14, 0) };
        var footer = new StackPanel { Spacing = 8, Margin = new Thickness(0, 10, 14, 0), Name = "CouponIssueFooter", Children = { _error, _notice, buttons } };
        var footerLine = new Border { Height = 1, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        Use(footerLine, Border.BackgroundProperty, "BrushBorder");
        var formColumn = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        formColumn.Children.Add(formScroll);
        var footerHost = new Grid { Children = { footerLine, footer } };
        Grid.SetRow(footerHost, 1);
        formColumn.Children.Add(footerHost);

        // ── предпросмотр ленты ──
        _previewTop = new TextBlock { FontFamily = new FontFamily("Consolas, Courier New, monospace"), FontSize = 12, Foreground = Brushes.Black, Name = "CouponPreviewTop" };
        _previewBottom = new TextBlock { FontFamily = new FontFamily("Consolas, Courier New, monospace"), FontSize = 12, Foreground = Brushes.Black, Name = "CouponPreviewBottom" };
        var paper = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12), HorizontalAlignment = HorizontalAlignment.Left, Name = "CouponPreviewPaper",
            Child = new StackPanel { Children = { _previewTop, new Border { Child = _previewQr, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6) }, _previewBottom } },
        };
        var previewTitle = new ThemedText("NurFontCaption") { Text = T("Так будет напечатано", "Мындай басылат", "It will be printed like this", "Böyle yazdırılacak", "Shunday chop etiladi"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        Use(previewTitle, TextBlock.ForegroundProperty, "BrushTextSoft");
        var previewScroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { previewTitle, paper } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        _issueView = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _issueView.Children.Add(formColumn);
        Grid.SetColumn(previewScroll, 1);
        previewScroll.Margin = new Thickness(8, 0, 0, 0);
        _issueView.Children.Add(previewScroll);

        _issuedView = BuildIssuedView();
        _issuedView.IsVisible = false;

        var content = new Grid { RowDefinitions = new RowDefinitions("*") };
        content.Children.Add(_issueView);
        content.Children.Add(_issuedView);

        var header = new StackPanel { Children = { intro, honest, tabs } };
        _root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(20, 16, 20, 16) };
        _root.Children.Add(header);
        Grid.SetRow(content, 1);
        _root.Children.Add(content);
        Content = _root;
        WindowChrome.Apply(this);

        _building = false;
        SetPersonal(false);
        RefreshLogoText();
        RefreshPreview();
        Opened += (_, _) => RefreshIssued();
        Closed += (_, _) => _statusCts?.Cancel();
    }

    /// <summary>Вызывается программой владельца один раз — сразу после создания окна, до показа.</summary>
    public void AsOwnerSection() => _root.Margin = OwnerSectionLayout.Margin;

    private void Use(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target.Bind(property, (target as Control ?? this).GetResourceObservable(key));

    private static Control Labeled(string label, Control field, bool stretch = false)
    {
        var t = new ThemedText("NurFontCaption") { Text = label, Margin = new Thickness(0, 0, 0, 4) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushTextSoft"));
        return new StackPanel { Margin = new Thickness(0, 0, stretch ? 0 : 16, 8), Children = { t, field } };
    }

    /// <summary>Группа формы: подпись и содержимое.</summary>
    private Control Group(string title, params Control[] children)
    {
        var caption = new ThemedText("NurFontBody") { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(caption);
        foreach (var c in children)
            panel.Children.Add(c);
        return panel;
    }

    private void ShowTab(Tab tab)
    {
        _tab = tab;
        foreach (var (t, b) in _tabButtons)
            UiKit.SetActive(b, t == tab);
        _issueView.IsVisible = tab == Tab.Issue;
        _issuedView.IsVisible = tab == Tab.Issued;
        if (tab == Tab.Issued)
            RefreshIssued();
    }

    /// <summary>Для тестов: открыть вкладку без клика.</summary>
    public void ShowTabForTests(bool issued) => ShowTab(issued ? Tab.Issued : Tab.Issue);

    private void SetPersonal(bool personal)
    {
        _personal = personal;
        UiKit.SetActive(_bearerButton, !personal);
        UiKit.SetActive(_personalButton, personal);
        _clientPanel.IsVisible = personal;
        RefreshClientTexts();
        RefreshPreview();
    }

    private void SetPercent(bool percent)
    {
        _percent = percent;
        UiKit.SetActive(_percentButton, percent);
        UiKit.SetActive(_sumButton, !percent);
        _unitText.Text = percent ? "%" : T("сом", "сом", "som", "som", "so'm");
        _valueBox.Watermark = percent ? "10" : "100";
        RefreshPreview();
    }

    private void SetUses(int n, bool custom)
    {
        _customUses = custom;
        if (!custom)
            _uses = n;
        for (var i = 0; i < _usesButtons.Length; i++)
            UiKit.SetActive(_usesButtons[i], !custom && UsesPresets[i] == n);
        UiKit.SetActive(_customUsesButton, custom);
        _customUsesBox.IsVisible = custom;
        if (custom)
        {
            if (string.IsNullOrWhiteSpace(_customUsesBox.Text))
                _customUsesBox.Text = _uses.ToString(CultureInfo.InvariantCulture);
            _customUsesBox.Focus();
        }
        RefreshPreview();
    }

    private void RefreshLogoText() =>
        _logoText.Text = string.IsNullOrWhiteSpace(_logoPath) ? T("файл не выбран", "файл тандалган эмес", "no file chosen", "dosya seçilmedi", "fayl tanlanmagan") : System.IO.Path.GetFileName(_logoPath);

    private async Task PickLogoAsync()
    {
        string? path;
        if (PickLogoOverride is { } over)
            path = await over(this).ConfigureAwait(true);
        else
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = T("Логотип для купона", "Купон үчүн логотип", "Logo for the coupon", "Kupon için logo", "Kupon uchun logotip"),
                AllowMultiple = false,
                FileTypeFilter = [FilePickerFileTypes.ImageAll],
            }).ConfigureAwait(true);
            path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        if (string.IsNullOrWhiteSpace(path))
            return;
        _logoPath = path;
        _logoCheck.IsChecked = true;
        RefreshLogoText();
        RefreshPreview();
    }

    private async Task PickClientAsync()
    {
        ClientOption? picked;
        if (PickClientOverride is { } over)
            picked = await over(this).ConfigureAwait(true);
        else
        {
            var api = App.AppHost?.Services.GetService<IClientsApiService>();
            var picker = new CheckoutViewModel(new CartTotalsCalculator.CartTotals(), "", "", api);
            await ClientPickerDialog.Open(this, picker).ConfigureAwait(true);
            picked = picker.SelectedClient;
        }
        if (picked is null || string.IsNullOrWhiteSpace(picked.Id))
            return;
        _client = picked;
        _clientReceipts = null;
        _clientLevel = VisitLevel.None;
        RefreshClientTexts();
        RefreshPreview();
        await LoadClientStatusAsync(picked.Id).ConfigureAwait(true);
    }

    /// <summary>Статус клиента: ручная отметка или расчёт по чекам за период (сервер посещаемость не считает — касса берёт продажи клиента и считает сама).</summary>
    private async Task LoadClientStatusAsync(string clientId)
    {
        _statusCts?.Cancel();
        var cts = _statusCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            VisitLevel level;
            int? receipts;
            bool manual;
            // 2026-12-10 (ответ Умара 10.12): статус клиента берём с сервера (clients/<id>/stats/: visit_status, visit_status_locked); расчёт кассы по чекам — запасной путь.
            var serverStats = CouponsApi.ServerMode && CouponsApi.Default() is { } statsApi ? await TryServerStatsAsync(statsApi, clientId, cts.Token).ConfigureAwait(true) : null;
            if (serverStats is { } st && st.Level != VisitLevel.None)
                (level, receipts, manual) = (st.Level, st.Receipts, st.Locked);
            else
                (level, receipts, manual) = await ClientVisitCounter.StatusAsync(StatusApi(), clientId, cts.Token).ConfigureAwait(true);
            if (_client?.Id != clientId)
                return;
            _clientLevel = level;
            _clientReceipts = receipts;
            _building = true;
            _statusMark.SelectedIndex = manual ? (int)level : 0;
            _building = false;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        RefreshClientTexts();
        RefreshPreview();
    }

    private static async Task<(VisitLevel Level, int? Receipts, bool Locked)?> TryServerStatsAsync(CouponsApi api, string clientId, CancellationToken ct)
    {
        try { return await api.ClientStatsAsync(clientId, ct).ConfigureAwait(true); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { return null; }
    }

    /// <summary>Продажи клиента для расчёта посещаемости; в тестах без сервера — null (расчёта нет, ручная отметка работает).</summary>
    private static ISalesApiService? StatusApi()
    {
        try { return App.SalesApi; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private void OnStatusMarkChanged()
    {
        if (_building || _client is null)
            return;
        var level = (VisitLevel)_statusMark.SelectedIndex; // 0 — авто (снять отметку), 1–3 — любитель / постоянник / VIP
        if (CouponsApi.ServerMode && CouponsApi.Default() is { } api)
        {
            _ = SetServerStatusAsync(api, _client.Id, level);
            return;
        }
        if (!SettingsWritable())
        {
            ShowError(NoRightText());
            return;
        }
        if (!ClientVisitStatus.SetManual(_client.Id, level))
        {
            ShowError(T("Список отметок статусов переполнен — снимите часть отметок.", "Статус белгилеринин тизмеси толуп калды — бир нечесин алып салыңыз.",
                "The list of status marks is full — remove some marks.", "Durum işaretleri listesi dolu — bazılarını kaldırın.", "Maqom belgilari ro'yxati to'lgan — bir qismini olib tashlang."));
            return;
        }
        ClientVisitCounter.ResetCache();
        _ = LoadClientStatusAsync(_client.Id);
    }

    private async Task SetServerStatusAsync(CouponsApi api, string clientId, VisitLevel level)
    {
        try
        {
            await api.SetClientStatusAsync(clientId, level).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowError(ServerOutageMonitor.UserText(ex));
            return;
        }
        await LoadClientStatusAsync(clientId).ConfigureAwait(true);
    }

    private void RefreshClientTexts()
    {
        _clientText.Text = _client is null
            ? T("клиент не выбран", "кардар тандалган эмес", "no customer chosen", "müşteri seçilmedi", "mijoz tanlanmagan")
            : (string.IsNullOrWhiteSpace(_client.Phone) ? _client.Name : $"{_client.Name} · {_client.Phone}");
        var days = ClientVisitStatus.Current.Days;
        _statusText.Text = _client is null
            ? ""
            : _clientLevel == VisitLevel.None
                ? T("Статус не определён: чеков за период нет или нет связи с сервером.", "Статус аныкталган жок: мезгил ичинде чек жок же сервер менен байланыш жок.",
                    "Status not determined: no receipts in the period or no connection to the server.", "Durum belirlenemedi: dönemde fiş yok veya sunucu bağlantısı yok.", "Maqom aniqlanmadi: davrda chek yo'q yoki server bilan aloqa yo'q.")
                : T($"Статус: {ClientVisitStatus.Name(_clientLevel)}" + (_clientReceipts is { } n ? $" ({n} чеков за {days} дн.)" : ""),
                    $"Статус: {ClientVisitStatus.Name(_clientLevel)}" + (_clientReceipts is { } n2 ? $" ({days} күндө {n2} чек)" : ""),
                    $"Status: {ClientVisitStatus.Name(_clientLevel)}" + (_clientReceipts is { } n3 ? $" ({n3} receipts in {days} days)" : ""),
                    $"Durum: {ClientVisitStatus.Name(_clientLevel)}" + (_clientReceipts is { } n4 ? $" ({days} günde {n4} fiş)" : ""),
                    $"Maqom: {ClientVisitStatus.Name(_clientLevel)}" + (_clientReceipts is { } n5 ? $" ({days} kunda {n5} chek)" : ""));
    }

    private void ShowError(string? text, Control? field = null)
    {
        SectionCards.ShowError(_error, text, field);
        if (!string.IsNullOrWhiteSpace(text))
            _notice.IsVisible = false;
    }

    private static string NoRightText() => T("Это могут только владелец и администратор.", "Муну ээси жана администратор гана жасай алат.", "Only the owner or an administrator can do this.",
        "Bunu yalnızca sahip veya yönetici yapabilir.", "Buni faqat egasi yoki administrator qila oladi.");

    /// <summary>Общие настройки магазина получены и их можно менять (владелец/администратор).</summary>
    private bool SettingsWritable() => CanWriteOverride ?? (SettingsCloudSync.CompanySettingsLoaded && SettingsCloudSync.CompanySettingsWritable);
}
