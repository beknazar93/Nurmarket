using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-20 (кусок B плана «Мясо по тушам», ТЗ владельца разделы 1–2): окно «Новая туша» — создаёт тушу на сервере (<c>POST api/main/carcasses/</c>, <see cref="MeatCarcassCreate"/>).
/// Поля строго по ТЗ: поставщик, вид животного (бык, корова, телёнок, як, лошадь, баран, коза, «Другое» + свой текст), название, вес кг, закупочная цена за 1 кг, сумма (считается сама, только показ),
/// дата поступления (сегодня, можно править), части — неограниченное число товаров каталога БЕЗ количества (всё списывается с веса туши, себестоимость считает сервер), оплата (наличные / перевод / в долг / предоплата),
/// откуда деньги (ящик смены или касса компании) и срок долга. Номер партии вручную не вводится — после создания показывается номер из ответа сервера.
/// Сервер сам делает приход и расход/долг, поэтому касса отдельного прихода НЕ проводит. Вид животного кладётся в название («Бык — Чуйская»): отдельного поля у сервера нет.
/// «Создать» блокируется на время запроса; один Idempotency-Key на попытку: после обрыва «Повторить» шлёт тот же запрос с тем же ключом (второй приход и долг не создадутся), поля при этом заблокированы.
/// Окно собрано в коде; цвета и шрифты — токены темы, поля ≥ 44 px, ряды переносятся (WrapPanel), содержимое листается вниз.
/// </summary>
public sealed class CarcassCreateDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private enum Pay { Cash, Transfer, Prepayment, Debt }

    private const decimal MaxWeight = 1_000_000m;
    private const decimal MaxMoney = 9_999_999_999m;

    /// <summary>Подмена «можно создавать» в тестах окон; null — настоящая проверка (модуль включён и право владелец / админ / can_edit_purchase_documents).</summary>
    public static Func<bool>? CanCreateProbe { get; set; }

    /// <summary>Только для проверок: ответ на вопрос «закрыть окно, пока туша могла создаться» (null — настоящее окно подтверждения).</summary>
    public static Func<Task<bool>>? ConfirmCloseForTests { get; set; }

    /// <summary>Только для проверок: вместо настоящего запроса к серверу (запрос, Idempotency-Key).</summary>
    public static Func<MeatCarcassCreateRequest, string, Task<MeatCarcassCreateOutcome>>? PostOverrideForTests { get; set; }

    private readonly PurchasesSupplierPicker _supplier;
    private readonly CarcassInfoFields _info = new("carcass-create", nameRequired: true);
    private readonly TextBox _weight = CarcassUi.Box(T("Вес туши, кг", "Союштун салмагы, кг", "Carcass weight, kg", "Karkas ağırlığı, kg", "Tusha vazni, kg"), "carcass-create-weight");
    private readonly TextBox _price = CarcassUi.Box(T("Закупочная цена за 1 кг, сом", "1 кг сатып алуу баасы, сом", "Purchase price per 1 kg, som", "1 kg alış fiyatı, som", "1 kg xarid narxi, so'm"), "carcass-create-price");
    // 2026-12-22 (владелец: «должны быть оба способа»): сумма закупки — поле ввода. Ведущее из пары «цена за кг / сумма» — то, что правили последним; второе пересчитывается (и при смене веса).
    private readonly TextBox _total = CarcassUi.Box(T("Сумма закупки, сом", "Сатып алуу суммасы, сом", "Purchase total, som", "Alış tutarı, som", "Xarid summasi, so'm"), "carcass-create-total");
    private bool _totalLeads; // false — ведёт цена за кг (сумма = вес × цена), true — ведёт сумма (цена = сумма ÷ вес)
    private string? _autoPrice; // текст, который окно само вписало в ведомое поле: его TextChanged — не правка человека (без зацикливания, событие может прийти с задержкой)
    private string? _autoTotal;
    private readonly TextBlock _moneyHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap }; // 2026-12-22: какое поле считается само
    private decimal? _sum; // сумма закупки на экране (вписанная или посчитанная); null — посчитать нельзя
    private readonly StackPanel _partsList = new() { Spacing = 6 };
    private readonly List<(string Id, string Name)> _parts = new();
    // 2026-12-26 (Т1, живая проверка: 400 {"fields":{"parts[0].qty":["Обязательно."]}}): без режима «общий вес» (carcasses_shared выкл.) сервер требует вес каждой части —
    // у каждой выбранной части поле «кг» (ключ — id товара; поле переживает перерисовку списка).
    private readonly Dictionary<string, TextBox> _partKg = new(StringComparer.OrdinalIgnoreCase);
    private TextBlock _partsCaption = null!;
    private readonly IReadOnlyList<CatalogProductTileVm> _catalog;
    private readonly Button _pickParts;
    private readonly StackPanel _kinds = new() { Spacing = 6 };
    private readonly StackPanel _prepayPanel = new() { Spacing = 6 };
    private readonly TextBox _paid = CarcassUi.Box(T("Сумма предоплаты", "Алдын ала төлөм суммасы", "Prepayment amount", "Ön ödeme tutarı", "Oldindan to'lov summasi"), "carcass-create-paid");
    private readonly StackPanel _termPanel = new() { Spacing = 6 };
    private readonly StackPanel _termSegs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _due = new ThemedText("NurFontBody") { VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _drawer = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cashHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _cashbox = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
    private readonly StackPanel _cashboxPanel = new() { Spacing = 4, IsVisible = false };
    private readonly TextBlock _summary = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _results = new() { Spacing = 4, IsVisible = false };
    private readonly CheckBox _confirm = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock _confirmText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _cancel;
    private readonly Button _ok;
    private readonly ModalShell _shell;
    private readonly List<Control> _inputs = new();
    private List<SalaryPayoutService.PayoutCashbox> _cashboxes = new();
    private Pay _pay = Pay.Cash;
    private int _termDays = 30;
    private bool _busy;
    private bool _done;
    private bool _closeConfirmed;
    private Task? _closeTask;
    private bool _asking;
    private bool _locked; // был запрос без ответа: поля заблокированы, остаётся «Повторить» тем же запросом
    private MeatCarcassCreateRequest? _sent;
    // 2026-12-20: предупреждение вверху окна, если прошлая попытка осталась без ответа (туша могла создаться) + «Повторить ту же» (те же поля, тот же ключ)
    private readonly Border _pendingBox = new() { IsVisible = false, Padding = new Thickness(12, 8), BorderThickness = new Thickness(1) }; // 2026-12-23 (аудит №3, Д-1): радиус — из темы (NurRadiusControl), см. конструктор
    private readonly TextBlock _pendingText = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _pendingRetry;

    /// <summary>Чем кончилась попытка (после успеха — Created с номером из ответа); null — ещё не отправляли.</summary>
    public MeatCarcassCreateOutcome? Outcome { get; private set; }

    public string ErrorText => _error.IsVisible ? _error.Text ?? "" : "";
    public string SummaryText => _summary.Text ?? "";
    public string TotalText => _sum is { } sum ? MoneyText.Som(sum) : "—"; // 2026-12-22: как раньше — сумма с «сом» или «—»
    /// <summary>Только для проверок: что сейчас в полях «Цена за 1 кг» и «Сумма закупки» и какое из них ведущее.</summary>
    public string PriceFieldText => _price.Text ?? "";
    public string TotalFieldText => _total.Text ?? "";
    public bool TotalLeadsForTests => _totalLeads;
    /// <summary>Для проверок: подсказка «какое поле считается само».</summary>
    public string MoneyHintText => _moneyHint.Text ?? "";

    /// <summary>2026-12-22 (аудит, удобство): впишите одно — второе посчитается; ведомое поле названо явно.</summary>
    private string MoneyHint() => _totalLeads
        ? T("Цена за кг считается сама: сумма ÷ вес. Впишите цену — тогда посчитается сумма.", "1 кг баасы өзү эсептелет: сумма ÷ салмак. Бааны жазсаңыз — сумма эсептелет.",
            "Price per kg is worked out: total ÷ weight. Enter a price instead and the total is worked out.", "Kilo fiyatı kendisi hesaplanır: tutar ÷ ağırlık. Fiyat yazarsanız tutar hesaplanır.",
            "1 kg narxi o'zi hisoblanadi: summa ÷ vazn. Narxni yozsangiz — summa hisoblanadi.")
        : T("Сумма считается сама: вес × цена за кг. Впишите сумму — тогда посчитается цена за кг.", "Сумма өзү эсептелет: салмак × 1 кг баасы. Сумманы жазсаңыз — 1 кг баасы эсептелет.",
            "The total is worked out: weight × price per kg. Enter a total instead and the price per kg is worked out.", "Tutar kendisi hesaplanır: ağırlık × kilo fiyatı. Tutar yazarsanız kilo fiyatı hesaplanır.",
            "Summa o'zi hisoblanadi: vazn × 1 kg narxi. Summani yozsangiz — 1 kg narxi hisoblanadi.");
    public string ResultText => string.Join("\n", _results.Children.OfType<TextBlock>().Select(t => t.Text ?? ""));
    public bool Busy => _busy;

    public CarcassCreateDialog(IReadOnlyList<CatalogProductTileVm>? catalog = null)
    {
        _catalog = catalog ?? CatalogCacheService.Products;
        Title = T("Новая туша", "Жаңы союш", "New carcass", "Yeni karkas", "Yangi tusha");
        SectionCards.AsModal(this, 700);
        // 2026-12-26 (живая проверка: кнопка «+» нового поставщика обрезана справа и упирается в полосу прокрутки): правый отступ под полосу прокрутки.
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 18, 0) };

        _pendingBox.Bind(Border.CornerRadiusProperty, _pendingBox.GetResourceObservable("NurRadiusControl")); // 2026-12-23 (аудит №3, Д-1)
        _pendingBox.Bind(Border.BackgroundProperty, _pendingBox.GetResourceObservable("BrushWarningSoft"));
        _pendingBox.Bind(Border.BorderBrushProperty, _pendingBox.GetResourceObservable("BrushWarning"));
        _pendingText.Bind(TextBlock.ForegroundProperty, _pendingText.GetResourceObservable("BrushText"));
        AutomationProperties.SetAutomationId(_pendingText, "carcass-create-pending");
        _pendingRetry = SectionCards.Secondary(T("Повторить ту же", "Ошону кайталоо", "Retry the same", "Aynısını tekrarla", "Xuddi shuni takrorlash"));
        _pendingRetry.MinHeight = 44;
        _pendingRetry.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(_pendingRetry, "carcass-create-pending-retry");
        _pendingRetry.Click += async (_, _) => await RetryPendingAsync().ConfigureAwait(true);
        _pendingBox.Child = new StackPanel { Spacing = 8, Children = { _pendingText, _pendingRetry } };
        panel.Children.Add(_pendingBox);

        panel.Children.Add(CarcassUi.Caption(T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi")));
        _supplier = new PurchasesSupplierPicker(new SupplierApiService(App.GetRequiredService<NurMarketApiClient>())) { ShowAdd = true };
        _supplier.Changed += _ => Edited();
        panel.Children.Add(_supplier);

        // Вид, название, дата поступления — общие поля туши (WrapPanel: на узком экране переносятся строкой ниже, не налезают).
        _info.Set("", "", "", DateTime.Today);
        _info.Date.DisplayDateEnd = DateTime.Today;
        _info.Kind.SelectionChanged += (_, _) => Edited();
        _info.KindText.TextChanged += (_, _) => Edited();
        _info.Name.TextChanged += (_, _) => Edited();
        _info.Date.SelectedDateChanged += (_, _) =>
        {
            BuildTerm();
            Edited();
        };
        panel.Children.Add(_info.Panel);

        var money = new WrapPanel { Orientation = Orientation.Horizontal };
        money.Children.Add(CarcassUi.Labeled(T("Вес туши, кг", "Союштун салмагы, кг", "Carcass weight, kg", "Karkas ağırlığı, kg", "Tusha vazni, kg"), _weight, 200));
        money.Children.Add(CarcassUi.Labeled(T("Цена за 1 кг, сом", "1 кг баасы, сом", "Price per 1 kg, som", "1 kg fiyatı, som", "1 kg narxi, so'm"), _price, 220));
        // 2026-12-22 (владелец: «оба способа»): сумму можно вписать самому — тогда цена за кг считается из неё
        money.Children.Add(CarcassUi.Labeled(T("Сумма закупки, сом", "Сатып алуу суммасы, сом", "Purchase total, som", "Alış tutarı, som", "Xarid summasi, so'm"), _total, 220));
        panel.Children.Add(money);
        // 2026-12-22 (аудит, удобство): под парой «цена за кг / сумма» видно, какое поле считается само (Update → MoneyHint)
        _moneyHint.Bind(TextBlock.ForegroundProperty, _moneyHint.GetResourceObservable("BrushTextSoft"));
        AutomationProperties.SetAutomationId(_moneyHint, "carcass-create-money-hint");
        panel.Children.Add(_moneyHint);
        _weight.TextChanged += (_, _) => Edited();
        _price.TextChanged += (_, _) =>
        {
            if (_price.Text == _autoPrice)
                return; // это окно само пересчитало цену из суммы
            if (!_locked && !_done)
            {
                _totalLeads = false;
                _autoPrice = null;
            }
            Edited();
        };
        _total.TextChanged += (_, _) =>
        {
            if (_total.Text == _autoTotal)
                return; // это окно само пересчитало сумму из цены
            if (!_locked && !_done)
            {
                _totalLeads = true;
                _autoTotal = null;
            }
            Edited();
        };

        // Части: любое число товаров. «Общий вес» — без веса частей (всё списывается с веса туши); иначе — вес каждой части (подпись меняет RenderParts).
        _partsCaption = CarcassUi.Caption(PartsCaptionText(SharedMode));
        panel.Children.Add(_partsCaption);
        panel.Children.Add(_partsList);
        _pickParts = SectionCards.Secondary(T("＋ Выбрать товары", "＋ Товарларды тандоо", "＋ Choose products", "＋ Ürün seç", "＋ Tovarlarni tanlash"));
        _pickParts.MinHeight = 44;
        _pickParts.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(_pickParts, "carcass-create-pick-parts");
        _pickParts.Click += async (_, _) => await PickPartsAsync().ConfigureAwait(true);
        panel.Children.Add(_pickParts);
        RenderParts();

        // Оплата (сервер сам проводит приход и расход/долг).
        panel.Children.Add(CarcassUi.Caption(T("Оплата поставщику", "Жеткирүүчүгө төлөм", "Payment to the supplier", "Tedarikçiye ödeme", "Yetkazib beruvchiga to'lov")));
        panel.Children.Add(_kinds);
        _drawer.Content = new ThemedText("NurFontBody")
        {
            Text = T($"Заплатил из кассы (ящика) смены — «{PosApp.PosCashboxDisplayName ?? T("касса", "касса", "till", "kasa", "kassa")}»",
                $"Сменанын кассасынан төлөдүм — «{PosApp.PosCashboxDisplayName ?? T("касса", "касса", "till", "kasa", "kassa")}»", // 2026-12-21: запасное слово — на языке кассы, не только русское
                $"Paid from the shift drawer — “{PosApp.PosCashboxDisplayName ?? "till"}”",
                $"Vardiya kasasından ödedim — «{PosApp.PosCashboxDisplayName ?? "kasa"}»",
                $"Smena kassasidan to'ladim — «{PosApp.PosCashboxDisplayName ?? "kassa"}»"),
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetName(_drawer, T("Заплатил из ящика смены", "Сменанын кассасынан төлөдүм", "Paid from the shift drawer", "Vardiya kasasından ödedim", "Smena kassasidan to'ladim"));
        AutomationProperties.SetAutomationId(_drawer, "carcass-create-drawer");
        _drawer.IsCheckedChanged += (_, _) => Edited();
        panel.Children.Add(_drawer);
        _cashHint.Bind(TextBlock.ForegroundProperty, _cashHint.GetResourceObservable("BrushTextSoft"));
        panel.Children.Add(_cashHint);

        _prepayPanel.Children.Add(CarcassUi.Caption(T("Сколько заплатили сейчас", "Азыр канча төлөндү", "Paid now", "Şimdi ödenen", "Hozir to'langan")));
        _paid.HorizontalAlignment = HorizontalAlignment.Left;
        _paid.Width = 240;
        _paid.TextChanged += (_, _) => Edited();
        _prepayPanel.Children.Add(_paid);
        panel.Children.Add(_prepayPanel);

        _cashboxPanel.Children.Add(CarcassUi.Caption(T("Из какой кассы компании", "Компаниянын кайсы кассасынан", "From which company till", "Şirketin hangi kasasından", "Kompaniyaning qaysi kassasidan")));
        _cashboxPanel.Children.Add(_cashbox);
        AutomationProperties.SetName(_cashbox, T("Касса компании", "Компаниянын кассасы", "Company till", "Şirket kasası", "Kompaniya kassasi"));
        AutomationProperties.SetAutomationId(_cashbox, "carcass-create-cashbox");
        _cashbox.SelectionChanged += (_, _) => Edited();
        panel.Children.Add(_cashboxPanel);

        _termPanel.Children.Add(CarcassUi.Caption(T("Срок оплаты долга", "Карызды төлөө мөөнөтү", "Debt due in", "Borç vadesi", "Qarz to'lov muddati")));
        var termRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var segBox = UiKit.Segment(_termSegs);
        segBox.Margin = new Thickness(0, 0, 10, 6);
        termRow.Children.Add(segBox);
        _due.Margin = new Thickness(0, 0, 0, 6);
        _due.Bind(TextBlock.ForegroundProperty, _due.GetResourceObservable("BrushTextSoft"));
        termRow.Children.Add(_due);
        _termPanel.Children.Add(termRow);
        panel.Children.Add(_termPanel);

        _confirm.Content = _confirmText;
        AutomationProperties.SetName(_confirm, T("Подтверждаю", "Ырастайм", "I confirm", "Onaylıyorum", "Tasdiqlayman"));
        AutomationProperties.SetAutomationId(_confirm, "carcass-create-confirm");
        panel.Children.Add(_confirm);
        panel.Children.Add(_results);
        AutomationProperties.SetAutomationId(_error, "carcass-create-error");
        var errorBox = SectionCards.ErrorBox(this, _error);
        // 2026-12-26 (живая проверка: «Выберите вид животного.» выводилось в самом низу прокрутки — человек жал «Создать», и «ничего не происходило»):
        //   плашка ошибки — в подвале над кнопками, всегда на экране.
        errorBox.MaxWidth = 560;
        errorBox.HorizontalAlignment = HorizontalAlignment.Right;

        _cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        AutomationProperties.SetAutomationId(_cancel, "carcass-create-cancel");
        _cancel.Click += (_, _) =>
        {
            if (!_busy)
                Close();
        };
        _ok = SectionCards.Primary(T("Создать", "Түзүү", "Create", "Oluştur", "Yaratish"), isDefault: true);
        AutomationProperties.SetAutomationId(_ok, "carcass-create-ok");
        _ok.Click += async (_, _) => await SubmitAsync().ConfigureAwait(true);
        _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable("BrushText"));

        _inputs.AddRange(new Control[] { _supplier, _info.Kind, _info.KindText, _info.Name, _info.Date, _weight, _price, _total, _pickParts, _drawer, _cashbox, _paid, _confirm });
        // 2026-12-20: содержимое листается вниз (на экране 1024×768 окно не выше экрана), вбок не листается.
        // 2026-12-21 (аудит, 1024×600): высоту области прокрутки задаёт оболочка окна по экрану (раньше зашитые 470 px выталкивали кнопки за экран) — кнопки остаются внизу
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Content = _shell = SectionCards.Shell(Title, T("Туша создаётся на сервере: приход, расход или долг поставщику запишет сам сервер — отдельный приход проводить не нужно. Номер партии присваивается автоматически.",
                "Союш серверде түзүлөт: кирүүнү, чыгымды же жеткирүүчүгө карызды сервер өзү жазат — өзүнчө кирүү жүргүзүүнүн кереги жок. Партиянын номери автоматтык берилет.",
                "The carcass is created on the server: the server itself records the delivery and the expense or the supplier debt — no separate delivery is needed. The batch number is assigned automatically.",
                "Karkas sunucuda oluşturulur: giriş, gider veya tedarikçi borcunu sunucu kendisi yazar — ayrıca giriş yapmanız gerekmez. Parti numarası otomatik verilir.",
                "Tusha serverda yaratiladi: kirim, xarajat yoki yetkazib beruvchi qarzini server o'zi yozadi — alohida kirim o'tkazish shart emas. Partiya raqami avtomatik beriladi."),
            scroll, new StackPanel { Spacing = 8, Children = { errorBox, SectionCards.Buttons(_cancel, _ok) } }, _summary);
        _shell.ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        BuildKinds();
        BuildTerm();
        Update();
        RefreshPending();
        Closing += (_, e) =>
        {
            // Пока идёт запрос, окно не закрывается — иначе не узнать, создана ли туша.
            if (_busy)
            {
                e.Cancel = true;
                return;
            }
            // 2026-12-20 (проверка): после «нет ответа» туша могла создаться — закрыть окно можно только после подтверждения (ключ повтора при этом сохраняется на сеанс).
            if (_locked && !_done && !_closeConfirmed)
            {
                e.Cancel = true;
                if (!_asking)
                    _closeTask = ConfirmCloseAsync();
            }
        };
    }

    private async Task ConfirmCloseAsync()
    {
        _asking = true;
        try
        {
            var yes = ConfirmCloseForTests is { } ask
                ? await ask().ConfigureAwait(true)
                : await PosConfirmDialog.ShowModalAsync(this, Title ?? "", MeatCarcassCreate.CloseAskText(), T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"),
                    T("Остаться", "Калуу", "Stay", "Kal", "Qolish"), PosConfirmAccent.Danger).ConfigureAwait(true);
            if (yes)
            {
                _closeConfirmed = true;
                Close();
            }
        }
        finally
        {
            _asking = false;
        }
    }

    // ------------------------------------------------------------------ прошлая попытка без ответа

    /// <summary>Показать предупреждение, если есть попытка без ответа и окно ещё не занято своим запросом.</summary>
    private void RefreshPending()
    {
        var pending = _locked || _done ? null : MeatCarcassCreate.LastUnanswered();
        _pendingBox.IsVisible = pending is not null;
        if (pending is { } p)
            _pendingText.Text = MeatCarcassCreate.PendingWarningText(p.Request);
    }

    /// <summary>«Повторить ту же»: подставить поля прошлой попытки и отправить тот же запрос с тем же ключом (дата и порядок частей не дадут нового ключа).</summary>
    private async Task RetryPendingAsync()
    {
        if (_busy || _done || MeatCarcassCreate.LastUnanswered() is not { } pending)
        {
            RefreshPending();
            return;
        }
        var r = pending.Request;
        _sent = r;
        _locked = true; // поля показывают прошлую попытку и не меняются; уходит именно сохранённый запрос
        _pendingBox.IsVisible = false;
        _supplier.Select(r.SupplierId, raise: false);
        // 2026-12-21 (аудит): на экран возвращается всё, что уйдёт на сервер: вид (из названия), название, дата, срок долга, касса компании и ящик смены
        var (kind, kindText, name) = MeatCarcassCreate.ParseTitle(r.Title);
        _info.Set(kind, kindText, name, r.Date);
        if (r.FirstDueDate is { } due)
            _termDays = Math.Max(1, (due.Date - r.Date.Date).Days); // 2026-12-23: обе даты без времени — целые сутки
        BuildTerm();
        var boxIndex = r.CashboxId is { Length: > 0 } boxId ? _cashboxes.FindIndex(c => c.Id == boxId) : -1;
        if (boxIndex >= 0)
            _cashbox.SelectedIndex = boxIndex;
        _drawer.IsChecked = !string.IsNullOrWhiteSpace(r.ShiftId);
        _weight.Text = r.WeightKg.ToString("0.###", CultureInfo.CurrentCulture);
        // 2026-12-22: попытка была «по сумме» — на экран возвращается вписанная сумма (цена пересчитается), иначе цена за кг
        _totalLeads = r.Total is not null;
        _autoPrice = _autoTotal = null;
        if (r.Total is { } sentTotal)
            _total.Text = sentTotal.ToString("0.##", CultureInfo.CurrentCulture);
        else
            _price.Text = r.PricePerKg.ToString("0.##", CultureInfo.CurrentCulture);
        _paid.Text = r.PaidAmount > 0 ? r.PaidAmount.ToString("0.##", CultureInfo.CurrentCulture) : "";
        _pay = r.PaymentType switch { "transfer" => Pay.Transfer, "prepayment" => Pay.Prepayment, "debt" => Pay.Debt, _ => Pay.Cash };
        _parts.Clear();
        foreach (var part in r.Parts)
        {
            _parts.Add((part.ProductId, _catalog.FirstOrDefault(c => c.Id == part.ProductId)?.Title ?? part.ProductId));
            if (part.Qty is { } sentKg)
                PartKgBox(part.ProductId).Text = sentKg.ToString("0.###", CultureInfo.CurrentCulture); // 2026-12-26 (Т1): вес части прошлой попытки
        }
        RenderParts();
        BuildKinds();
        Update();
        await SubmitAsync().ConfigureAwait(true);
    }

    /// <summary>Только для проверок: видно ли предупреждение о прошлой попытке, его текст и «Повторить ту же».</summary>
    public bool PendingVisibleForTests => _pendingBox.IsVisible;

    public string PendingTextForTests => _pendingText.Text ?? "";

    public Task RetryPendingForTestsAsync() => RetryPendingAsync();

    // Для проверок: что сейчас на экране (после «Повторить ту же» там должно быть всё, что уйдёт на сервер).
    public string KindCodeForTests => _info.Code;
    public string KindTextForTests => _info.KindText.Text ?? "";
    public string NameTextForTests => _info.Name.Text ?? "";
    public int TermDaysForTests => _termDays;
    public int CashboxIndexForTests => _cashbox.SelectedIndex;
    public bool DrawerCheckedForTests => _drawer.IsChecked == true;
    public void ChooseCashboxForTests(int index) => _cashbox.SelectedIndex = index;

    public void ChooseTermForTests(int days)
    {
        _termDays = days;
        BuildTerm();
        Edited();
    }

    /// <summary>Только для проверок: закрыть окно как «Отмена» / ✕ и дождаться вопроса, если он был.</summary>
    public async Task CloseForTestsAsync()
    {
        Close();
        if (_closeTask is { } task)
        {
            _closeTask = null;
            await task.ConfigureAwait(true);
        }
    }

    /// <summary>Только для проверок: виден ли вариант «из ящика смены».</summary>
    public bool DrawerVisibleForTests => _drawer.IsVisible;

    public void ChooseDrawerForTests(bool on) => _drawer.IsChecked = on;

    /// <summary>Можно ли открыть окно этому пользователю: модуль «Учёт мяса по тушам» включён и есть право (владелец, админ или can_edit_purchase_documents).</summary>
    /// <summary>2026-12-23: только для проверок — подмена «у компании включены туши общий вес» (null — settings/stock/ сервера).</summary>
    public static Func<bool>? SharedModeProbe { get; set; }

    public static bool CanCreate() => CanCreateProbe?.Invoke() ?? (ServerCarcasses.IsAvailable && App.AuthApi is { } auth && MeatCarcassCreate.CanManage(auth.UserPayload));

    /// <summary>Открыть окно над <paramref name="owner"/>. Вернёт ответ сервера (Created — туша создана), иначе null. Без связи, без модуля или без права окно не открывается — человеку говорится почему.</summary>
    public static async Task<MeatCarcassCreateOutcome?> OpenAsync(Window owner)
    {
        // 2026-12-26 (живая проверка): окно «Мясного отдела» могло скрыться между нажатием и показом (владелец переключил раздел) — ShowDialog падал
        // «Cannot show window with non-visible owner». Владелец не виден — окно не открываем, без исключения.
        if (!owner.IsVisible)
        {
            PosLogger.Log("Туша: окно «Новая туша» не открыто — окно-владелец уже скрыто.", "WARNING");
            return null;
        }
        var title = T("Новая туша", "Жаңы союш", "New carcass", "Yeni karkas", "Yangi tusha");
        if (!CanCreate())
        {
            await PosAlertDialog.ShowAsync(owner, title, ServerCarcasses.IsAvailable ? MeatCarcassCreate.DeniedText() : MeatCarcassCreate.ModuleOffText(), PosAlertKind.Warning).ConfigureAwait(true);
            return null;
        }
        if (PostOverrideForTests is null && (OfflineModeHelper.SellLocally || ServerOutageMonitor.IsOutage || SessionExpiryMonitor.IsExpired))
        {
            await PosAlertDialog.ShowAsync(owner, title, MeatCarcassActions.NoLinkText(), PosAlertKind.Warning).ConfigureAwait(true);
            return null;
        }
        // 2026-12-23 (выкатка сервера 24.12): режим «общий вес» (settings/stock/ carcasses_shared) — читаем в фоне, пока владелец заполняет поля (только чтение, не чаще раза в 5 минут)
        if (PostOverrideForTests is null)
            ServerStock.RefreshPoliciesInBackground();
        var dialog = new CarcassCreateDialog();
        dialog.Opened += async (_, _) =>
        {
            await Task.WhenAll(dialog._supplier.LoadAsync(), dialog.LoadCashboxesAsync()).ConfigureAwait(true);
            dialog.RenderParts(); // 2026-12-26 (Т1): режим «общий вес» мог прочитаться в фоне за это время — подпись и поля «кг» по нему
            dialog._info.Kind.Focus();
        };
        if (!owner.IsVisible) // 2026-12-26: проверки выше ждали ответа — владелец мог скрыться за это время
            return null;
        await dialog.ShowDialog(owner).ConfigureAwait(true);
        return dialog.Outcome is { Ok: true } ? dialog.Outcome : null;
    }

    // ------------------------------------------------------------------ части

    private async Task PickPartsAsync()
    {
        if (_busy || _locked || _done)
            return;
        // 2026-12-26 (живая проверка: «parts[0].product — Нужен весовой товар (кг)»): часть туши — только весовой товар, штучные в выбор не попадают
        var picker = new BundleItemPickerDialog(_catalog.Where(c => c.IsWeighted), _parts.Select(p => p.Id));
        if (await PosDialogHost.ShowModalAsync(picker, this).ConfigureAwait(true) != true)
            return;
        SetParts(picker.Result.Select(p => (p.Id, p.Title)));
    }

    private void SetParts(IEnumerable<(string Id, string Name)> parts)
    {
        _parts.Clear();
        foreach (var p in parts)
            if (!string.IsNullOrWhiteSpace(p.Id) && !_parts.Any(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase)))
                _parts.Add(p);
        RenderParts();
        Edited();
    }

    /// <summary>2026-12-26 (Т1): «общий вес» у компании (carcasses_shared) — части без веса; иначе сервер требует вес каждой части.</summary>
    private static bool SharedMode => SharedModeProbe?.Invoke() ?? ServerStock.CarcassesSharedKnownOn;

    private static string PartsCaptionText(bool shared) => shared
        ? T("Части туши — товары каталога (количество не нужно: продажа списывается с веса туши)",
            "Союштун бөлүктөрү — каталогдун товарлары (саны керек эмес: сатуу союштун салмагынан чегерилет)",
            "Carcass parts — catalog products (no quantity needed: sales are taken from the carcass weight)",
            "Karkas parçaları — katalog ürünleri (miktar gerekmez: satış karkas ağırlığından düşülür)",
            "Tusha qismlari — katalog tovarlari (miqdor kerak emas: sotuv tusha vaznidan chiqariladi)")
        : T("Части туши — товары каталога и сколько кг каждой части в туше (вместе не больше веса туши)",
            "Союштун бөлүктөрү — каталогдун товарлары жана ар бир бөлүк канча кг (баары союштун салмагынан ашпайт)",
            "Carcass parts — catalog products and how many kg of each part (together no more than the carcass weight)",
            "Karkas parçaları — katalog ürünleri ve her parçanın kaç kg olduğu (toplam karkas ağırlığını geçmez)",
            "Tusha qismlari — katalog tovarlari va har bir qism necha kg (jami tusha vaznidan oshmaydi)");

    private static string PartKgLabel() => T("Сколько кг этой части в туше", "Бул бөлүк союшта канча кг", "How many kg of this part in the carcass", "Bu parçadan karkasta kaç kg", "Bu qismdan tushada necha kg");

    private TextBox PartKgBox(string productId)
    {
        if (!_partKg.TryGetValue(productId, out var box))
        {
            box = CarcassUi.Box(PartKgLabel(), "carcass-create-part-kg", 110);
            box.TextChanged += (_, _) => Edited();
            _partKg[productId] = box;
        }
        return box;
    }

    /// <summary>Только для проверок: вписать вес части и видно ли поле «кг».</summary>
    public void TypePartKgForTests(string productId, string kg) => PartKgBox(productId).Text = kg;

    public bool PartKgVisibleForTests(string productId) => _partKg.TryGetValue(productId, out var box) && box.Parent is not null && box.IsVisible;

    private void RenderParts()
    {
        _partsList.Children.Clear();
        var shared = SharedMode;
        if (_partsCaption is not null)
            _partsCaption.Text = PartsCaptionText(shared);
        if (_parts.Count == 0)
        {
            var empty = new ThemedText("NurFontBody")
            {
                Text = T("Части не выбраны. Нажмите «＋ Выбрать товары» — вырезка, рёбра, мякоть, грудинка, кости…", "Бөлүктөр тандалган жок. «＋ Товарларды тандоо» баскычын басыңыз — бөйрөк эт, кабырга, жумшак эт, төш, сөөк…",
                    "No parts chosen. Press “＋ Choose products” — tenderloin, ribs, pulp, brisket, bones…", "Parça seçilmedi. «＋ Ürün seç»e basın — fileto, kaburga, kuşbaşı, göğüs, kemik…",
                    "Qismlar tanlanmagan. «＋ Tovarlarni tanlash»ni bosing — file, qovurg'a, go'sht, ko'krak, suyak…"),
                TextWrapping = TextWrapping.Wrap,
            };
            empty.Bind(TextBlock.ForegroundProperty, empty.GetResourceObservable("BrushTextSoft"));
            _partsList.Children.Add(empty);
            return;
        }
        foreach (var part in _parts.ToList())
        {
            var name = new ThemedText("NurFontBody") { Text = part.Name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            name.Bind(TextBlock.ForegroundProperty, name.GetResourceObservable("BrushText"));
            var remove = new Button { Content = "✕", Width = 44, Height = 44, MinHeight = 44, Padding = new Thickness(0), Focusable = false, IsEnabled = !_busy && !_locked && !_done };
            remove.Bind(Button.CornerRadiusProperty, remove.GetResourceObservable("NurRadiusControl")); // 2026-12-23 (аудит №3, Д-1): из темы
            remove.Classes.Add("sec-outline");
            var removeName = T("Убрать часть", "Бөлүктү алып салуу", "Remove the part", "Parçayı kaldır", "Qismni olib tashlash") + ": " + part.Name;
            ToolTip.SetTip(remove, removeName);
            AutomationProperties.SetName(remove, removeName);
            remove.Click += (_, _) => SetParts(_parts.Where(p => p.Id != part.Id));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto,8,Auto") };
            row.Children.Add(name);
            if (!shared)
            {
                var kg = PartKgBox(part.Id);
                (kg.Parent as Panel)?.Children.Remove(kg);
                kg.IsEnabled = !_busy && !_locked && !_done;
                ToolTip.SetTip(kg, PartKgLabel() + ": " + part.Name);
                AutomationProperties.SetName(kg, PartKgLabel() + ": " + part.Name);
                Grid.SetColumn(kg, 2);
                row.Children.Add(kg);
            }
            Grid.SetColumn(remove, 4);
            row.Children.Add(remove);
            _partsList.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ оплата

    private void BuildKinds()
    {
        _kinds.Children.Clear();
        foreach (var (kind, text) in new[]
                 {
                     (Pay.Cash, T("Наличные — полная оплата", "Накталай — толук төлөм", "Cash — paid in full", "Nakit — tam ödeme", "Naqd — to'liq to'lov")),
                     (Pay.Transfer, T("Перевод — полная оплата", "Которуу — толук төлөм", "Transfer — paid in full", "Havale — tam ödeme", "O'tkazma — to'liq to'lov")),
                     (Pay.Prepayment, T("Предоплата — часть сейчас, остальное в долг", "Алдын ала төлөм — бир бөлүгү азыр, калганы карызга", "Prepayment — part now, the rest on credit", "Ön ödeme — bir kısmı şimdi, kalanı veresiye", "Oldindan to'lov — bir qismi hozir, qolgani qarzga")),
                     (Pay.Debt, T("В долг поставщику", "Жеткирүүчүгө карызга", "On credit from the supplier", "Tedarikçiye veresiye", "Yetkazib beruvchiga qarzga")),
                 })
        {
            var chip = UiKit.Chip(this, text, kind == _pay);
            chip.MinHeight = 44;
            chip.HorizontalAlignment = HorizontalAlignment.Stretch;
            chip.HorizontalContentAlignment = HorizontalAlignment.Left;
            chip.Bind(Button.CornerRadiusProperty, chip.GetResourceObservable("NurRadiusControl")); // 2026-12-23 (аудит №3, Д-1): из темы
            chip.IsEnabled = !_busy && !_locked && !_done;
            AutomationProperties.SetName(chip, text);
            AutomationProperties.SetAutomationId(chip, "carcass-create-pay-" + kind.ToString().ToLowerInvariant());
            chip.Click += (_, _) =>
            {
                _pay = kind;
                BuildKinds();
                Edited();
            };
            _kinds.Children.Add(chip);
        }
    }

    private void BuildTerm()
    {
        _termSegs.Children.Clear();
        foreach (var d in new[] { 7, 14, 30, 60 })
        {
            var seg = UiKit.Seg(T($"{d} дн.", $"{d} күн", $"{d} d", $"{d} gün", $"{d} kun"), d == _termDays);
            seg.MinHeight = 44;
            seg.IsEnabled = !_busy && !_locked && !_done;
            seg.Click += (_, _) =>
            {
                _termDays = d;
                BuildTerm();
                Edited();
            };
            _termSegs.Children.Add(seg);
        }
        var due = (_info.Date.SelectedDate ?? DateTime.Today).Date.AddDays(_termDays);
        _due.Text = T($"оплатить до {due:dd.MM.yyyy}", $"{due:dd.MM.yyyy} чейин төлөө", $"pay by {due:dd.MM.yyyy}", $"son ödeme {due:dd.MM.yyyy}", $"{due:dd.MM.yyyy} gacha to'lash");
    }

    private bool FromDrawer => _drawer.IsVisible && _drawer.IsChecked == true;

    private string PaymentType => _pay switch { Pay.Transfer => "transfer", Pay.Prepayment => "prepayment", Pay.Debt => "debt", _ => "cash" };

    private async Task LoadCashboxesAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            _cashboxes = await SalaryPayoutService.LoadCashboxesAsync(cts.Token).ConfigureAwait(true);
            SetCashboxes(_cashboxes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Новая туша: кассы компании не получены ({ex.Message}).", "WARNING");
            Update();
        }
    }

    private void SetCashboxes(List<SalaryPayoutService.PayoutCashbox> boxes)
    {
        _cashboxes = boxes;
        _cashbox.ItemsSource = _cashboxes.Select(c => c.Name).ToList();
        _cashbox.SelectedIndex = _cashboxes.Count == 0 ? -1 : Math.Max(0, SalaryPayoutService.DefaultCashboxIndex(_cashboxes));
        Update();
    }

    /// <summary>Только для проверок: кассы компании без запроса к серверу (id, название).</summary>
    public void SetCashboxesForTests(IEnumerable<(string Id, string Name)> boxes) => SetCashboxes(boxes.Select(b => new SalaryPayoutService.PayoutCashbox(b.Id, b.Name, "", null)).ToList());

    /// <summary>Только для проверок: поставщики без запроса к серверу и выбор одного из них.</summary>
    public void SetSuppliersForTests(IEnumerable<SupplierInfo> suppliers, SupplierInfo? pick = null)
    {
        _supplier.SetSuppliers(suppliers);
        if (pick is not null)
            _supplier.Select(pick);
    }

    /// <summary>Только для проверок: вписать поля без клавиатуры (вид — код: bull, cow…).</summary>
    public void FillForTests(string kind, string name, string weight, string price, string kindText = "", string paid = "")
    {
        _info.Set(kind, kindText, name, DateTime.Today);
        _weight.Text = weight;
        _totalLeads = false;
        _autoPrice = null;
        _price.Text = price;
        _paid.Text = paid;
        Update(); // TextChanged у TextBox приходит с задержкой — пересчитываем сразу
    }

    /// <summary>2026-12-22: только для проверок — человек вписал сумму закупки (она становится ведущей, цена за кг считается сама).</summary>
    public void TypeTotalForTests(string total)
    {
        _totalLeads = true;
        _autoTotal = null;
        _total.Text = total;
        Edited();
    }

    /// <summary>2026-12-22: только для проверок — человек вписал цену за кг (она становится ведущей).</summary>
    public void TypePriceForTests(string price)
    {
        _totalLeads = false;
        _autoPrice = null;
        _price.Text = price;
        Edited();
    }

    /// <summary>2026-12-22: только для проверок — человек поменял вес (ведомое поле пересчитывается).</summary>
    public void TypeWeightForTests(string weight)
    {
        _weight.Text = weight;
        Edited();
    }

    public void SetPartsForTests(IEnumerable<(string Id, string Name)> parts) => SetParts(parts);

    public void ChoosePayForTests(string paymentType)
    {
        _pay = paymentType switch { "transfer" => Pay.Transfer, "prepayment" => Pay.Prepayment, "debt" => Pay.Debt, _ => Pay.Cash };
        BuildKinds();
        Edited();
    }

    public void SetConfirmedForTests(bool on) => _confirm.IsChecked = on;

    public bool ConfirmVisibleForTests => _confirm.IsVisible;

    /// <summary>Для проверок: то же, что нажатие «Создать».</summary>
    public Task SubmitForTestsAsync() => SubmitAsync();

    public Button OkButtonForTests => _ok;

    // ------------------------------------------------------------------ пересчёт и проверка

    private void Edited()
    {
        if (!_busy && !_done && !_locked)
        {
            _error.IsVisible = false;
            // Поле изменилось — прежнее подтверждение относилось к другим данным.
            _confirm.IsChecked = false;
            _confirm.IsVisible = false;
        }
        Update();
    }

    private (decimal? Weight, decimal? Price) Numbers() => (CarcassUi.Parse(_weight.Text), CarcassUi.Parse(_price.Text));

    /// <summary>2026-12-22 (владелец: «оба способа»): пересчитать ведомое поле из веса и ведущего. Вписанный текст помечается как «свой», чтобы его TextChanged не перехватил ведущую роль.</summary>
    private void SyncPriceAndTotal()
    {
        var weight = CarcassUi.Parse(_weight.Text);
        if (weight > MaxWeight)
            weight = null;
        if (_totalLeads)
        {
            var total = CarcassUi.Parse(_total.Text);
            if (total > MaxMoney)
                total = null;
            var (price, _) = CarcassCalc.PriceAndTotal(true, weight, null, total);
            var text = price is { } p ? p.ToString("0.##", CultureInfo.CurrentCulture) : ""; // на экране до 2 знаков; на сервер уходит сама сумма (total)
            _sum = price is > 0 ? total : null;
            if (_price.Text != text)
            {
                _autoPrice = text;
                _price.Text = text;
            }
        }
        else
        {
            var price = CarcassUi.Parse(_price.Text);
            if (price > MaxWeight)
                price = null;
            var (_, total) = CarcassCalc.PriceAndTotal(false, weight, price, null);
            var text = total is { } t ? t.ToString("0.##", CultureInfo.CurrentCulture) : "";
            _sum = total;
            if (_total.Text != text)
            {
                _autoTotal = text;
                _total.Text = text;
            }
        }
    }

    private void Update()
    {
        _moneyHint.Text = MoneyHint(); // 2026-12-22: какое поле считается само
        var debt = _pay == Pay.Debt;
        var prepay = _pay == Pay.Prepayment;
        _prepayPanel.IsVisible = prepay;
        _termPanel.IsVisible = prepay || debt;
        // 2026-12-20 (проверка): ящик смены — только с открытой сменой И кассой смены; смена без cashbox_id на сервер не уходит (DrawerAvailable требует и то и другое)
        _drawer.IsVisible = PurchasePaymentService.DrawerAvailable && !string.IsNullOrWhiteSpace(PosApp.PosCashboxId) && _pay is Pay.Cash or Pay.Prepayment;
        if (!_drawer.IsVisible && _drawer.IsChecked == true)
            _drawer.IsChecked = false;
        // Расход из кассы компании — владельцу и администратору; кассиру остаются ящик смены и долг (как в «Быстрой приёмке»).
        _cashboxPanel.IsVisible = !debt && !FromDrawer && _cashboxes.Count > 0 && QuickReceiptAccess.IsOwnerOrAdmin;
        _cashHint.Text = _pay switch
        {
            Pay.Debt => T("Деньги сейчас не списываются. Долг поставщику запишет сервер — он виден в «Поставщиках», оплатить можно там же.",
                "Акча азыр чыкпайт. Жеткирүүчүгө карызды сервер жазат — «Жеткирүүчүлөрдө» көрүнөт, ошол жерден төлөсө болот.",
                "No money is taken now. The server records the debt to the supplier — it shows in “Suppliers” and can be paid there.",
                "Şimdi para düşülmez. Tedarikçi borcunu sunucu yazar — «Tedarikçiler»de görünür, oradan ödenebilir.",
                "Hozir pul chiqarilmaydi. Yetkazib beruvchiga qarzni server yozadi — «Yetkazib beruvchilar»da ko'rinadi."),
            _ when FromDrawer => T("Оплата — из ящика смены: войдёт в отчёт смены.", "Төлөм — сменанын кассасынан: смена отчётуна кирет.",
                "Paid from the shift drawer: it goes into the shift report.", "Ödeme vardiya kasasından yapılır: vardiya raporuna girer.", "To'lov — smena kassasidan: smena hisobotiga kiradi."),
            _ when !QuickReceiptAccess.IsOwnerOrAdmin => QuickReceiptAccess.CompanyCashRefusal("", 0, null) ?? "",
            _ => T("Оплата — расходом из выбранной кассы компании (запишется в «Деньги» NurCRM).", "Төлөм — тандалган компания кассасынан чыгым («Акча» бөлүмүнө жазылат).",
                "Paid as an expense from the chosen company till (recorded in NurCRM “Money”).", "Ödeme seçilen şirket kasasından gider olarak yazılır (NurCRM «Para» bölümüne).",
                "To'lov — tanlangan kompaniya kassasidan xarajat (NurCRM «Pul» bo'limiga yoziladi)."),
        };
        SyncPriceAndTotal();
        if (_sum is { } total and > 0)
        {
            _summary.Text = debt
                ? T($"Долг поставщику: {MoneyText.Som(total)}", $"Жеткирүүчүгө карыз: {MoneyText.Som(total)}", $"Debt to supplier: {MoneyText.Som(total)}", $"Tedarikçi borcu: {MoneyText.Som(total)}", $"Qarz: {MoneyText.Som(total)}")
                : T($"К оплате: {MoneyText.Som(total)}", $"Төлөнөт: {MoneyText.Som(total)}", $"To pay: {MoneyText.Som(total)}", $"Ödenecek: {MoneyText.Som(total)}", $"To'lanadi: {MoneyText.Som(total)}");
        }
        else
        {
            _summary.Text = "";
        }
    }

    /// <summary>Проверка полей. null — всё хорошо (<paramref name="request"/> собран); иначе текст ошибки и поле, куда вернуть фокус.</summary>
    private string? Validate(out MeatCarcassCreateRequest? request, out Control? field)
    {
        request = null;
        field = null;
        if (_supplier.Selected is not { } supplier)
        {
            field = _supplier;
            return T("Выберите поставщика.", "Жеткирүүчүнү тандаңыз.", "Choose a supplier.", "Tedarikçi seçin.", "Yetkazib beruvchini tanlang.");
        }
        var info = _info.Read();
        if (info.Kind.Length == 0)
        {
            field = _info.Kind;
            return T("Выберите вид животного.", "Жаныбардын түрүн тандаңыз.", "Choose the animal kind.", "Hayvan türünü seçin.", "Hayvon turini tanlang.");
        }
        if (info.Kind == CarcassKinds.Other && info.KindText.Length == 0)
        {
            field = _info.KindText;
            return T("Впишите свой вид животного.", "Жаныбардын өз түрүн жазыңыз.", "Enter your own animal kind.", "Kendi hayvan türünüzü yazın.", "Hayvonning o'z turini kiriting.");
        }
        if (info.Name.Length == 0)
        {
            field = _info.Name;
            return T("Впишите название туши.", "Союштун аталышын жазыңыз.", "Enter the carcass name.", "Karkas adını yazın.", "Tusha nomini kiriting.");
        }
        var (weight, price) = Numbers();
        if (weight is null or <= 0)
        {
            field = _weight;
            return CarcassTexts.Problem(CarcassProblem.NoGross);
        }
        if (weight > MaxWeight)
        {
            field = _weight;
            return CarcassTexts.Problem(CarcassProblem.TooBig);
        }
        if (CarcassCalc.WeightTooPrecise(weight.Value))
        {
            field = _weight;
            return CarcassTexts.Problem(CarcassProblem.GrossPrecision);
        }
        decimal? enteredTotal = null;
        if (_totalLeads)
        {
            // 2026-12-22 (владелец: «оба способа»): ведёт вписанная сумма — проверяем её; цена за кг = сумма ÷ вес (4 знака), на сервер уходит сама сумма (total)
            enteredTotal = CarcassUi.Parse(_total.Text);
            if (enteredTotal is null or <= 0)
            {
                field = _total;
                return T("Впишите цену за 1 кг или сумму закупки.", "1 кг баасын же сатып алуу суммасын жазыңыз.", "Enter the price per 1 kg or the purchase total.", "1 kg fiyatını veya alış tutarını yazın.", "1 kg narxini yoki xarid summasini kiriting.");
            }
            if (enteredTotal > MaxMoney)
            {
                field = _total;
                return CarcassTexts.Problem(CarcassProblem.TooBig);
            }
            if (CarcassCalc.MoneyTooPrecise(enteredTotal.Value))
            {
                field = _total;
                return T("Сумма закупки — не больше 2 знаков после запятой.", "Сатып алуу суммасы — үтүрдөн кийин 2 цифрадан ашык эмес.", "Purchase total — at most 2 decimal places.", "Alış tutarı — virgülden sonra en fazla 2 basamak.", "Xarid summasi — verguldan keyin ko'pi bilan 2 raqam.");
            }
            price = CarcassCalc.PricePerKgFromTotal(weight.Value, enteredTotal.Value);
            if (price is null or <= 0)
            {
                field = _total;
                return T("Сумма слишком мала для такого веса.", "Мындай салмак үчүн сумма өтө аз.", "The total is too small for this weight.", "Bu ağırlık için tutar çok küçük.", "Bu vazn uchun summa juda kichik.");
            }
            if (price > MaxWeight)
            {
                field = _total;
                return CarcassTexts.Problem(CarcassProblem.TooBig);
            }
        }
        else
        {
            if (price is null or <= 0)
            {
                field = _price;
                return CarcassTexts.Problem(CarcassProblem.NoPrice);
            }
            if (price > MaxWeight || CarcassCalc.PurchaseTotal(weight.Value, price.Value) > MaxMoney)
            {
                field = _price;
                return CarcassTexts.Problem(CarcassProblem.TooBig);
            }
            // 2026-12-22 (аудит, ответ Умара: сервер принимает цену за кг до 4 знаков) — раньше 3–4 знака вручную отклонялись
            if (CarcassCalc.PricePerKgTooPrecise(price.Value))
            {
                field = _price;
                return T("Цена за кг — не больше 4 знаков после запятой.", "1 кг баасы — үтүрдөн кийин 4 цифрадан ашык эмес.", "Price per kg — at most 4 decimal places.", "Kilo fiyatı — virgülden sonra en fazla 4 basamak.", "1 kg narxi — verguldan keyin ko'pi bilan 4 raqam.");
            }
        }
        var date = (info.Arrived ?? DateTime.Today).Date;
        if (date > DateTime.Today)
        {
            field = _info.Date;
            return T("Дата поступления не может быть в будущем.", "Келген күнү келечекте болушу мүмкүн эмес.", "The arrival date can't be in the future.", "Geliş tarihi gelecekte olamaz.", "Kelgan sana kelajakda bo'lishi mumkin emas.");
        }
        if (_parts.Count == 0)
        {
            field = _pickParts;
            return T("Выберите хотя бы одну часть туши (товар из каталога).", "Союштун жок дегенде бир бөлүгүн (каталогдон товар) тандаңыз.", "Choose at least one carcass part (a catalog product).",
                "Karkasın en az bir parçasını (katalogdan ürün) seçin.", "Tushaning kamida bitta qismini (katalogdan tovar) tanlang.");
        }

        // 2026-12-26 (Т1): без «общего веса» сервер требует вес каждой части (parts[i].qty) — проверяем до отправки, ошибка у поля.
        var shared = SharedMode;
        var partKgs = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (!shared)
        {
            foreach (var part in _parts)
            {
                var box = PartKgBox(part.Id);
                var kg = CarcassUi.Parse(box.Text);
                if (kg is null or <= 0)
                {
                    field = box;
                    return T($"Укажите, сколько кг части «{part.Name}» в туше.", $"«{part.Name}» бөлүгү союшта канча кг экенин жазыңыз.", $"Enter how many kg of “{part.Name}” are in the carcass.",
                        $"«{part.Name}» parçasından karkasta kaç kg olduğunu girin.", $"«{part.Name}» qismidan tushada necha kg ekanini kiriting.");
                }
                partKgs[part.Id] = kg.Value;
            }
            if (partKgs.Values.Sum() > weight.Value)
            {
                field = PartKgBox(_parts[^1].Id);
                return T("Части вместе тяжелее туши — проверьте кг частей.", "Бөлүктөр чогуу союштан оор — бөлүктөрдүн кг текшериңиз.", "The parts together weigh more than the carcass — check the parts' kg.",
                    "Parçalar toplamda karkastan ağır — parçaların kg'ını kontrol edin.", "Qismlar birgalikda tushadan og'ir — qismlarning kg ini tekshiring.");
            }
        }

        var total = enteredTotal ?? CarcassCalc.PurchaseTotal(weight.Value, price.Value); // 2026-12-22: вписанная сумма — как есть
        decimal paid = 0;
        if (_pay != Pay.Debt)
        {
            var planKind = _pay == Pay.Prepayment ? "partial" : "cash";
            var paidText = QuickReceiptPlan.TryParse(_paid.Text);
            if (_pay == Pay.Prepayment && paidText.Problem is not (AmountProblem.None or AmountProblem.Empty))
            {
                field = _paid;
                return T("Предоплата: только цифры (копейки — через запятую или точку, не больше двух знаков).", "Алдын ала төлөм: цифралар гана (тыйын — үтүр же чекит менен, экиден ашык эмес).",
                    "Prepayment: digits only (decimals after a comma or dot, at most two).", "Ön ödeme: yalnızca rakam (kuruş virgül veya nokta ile, en fazla iki).", "Oldindan to'lov: faqat raqamlar (tiyin vergul yoki nuqta bilan, ko'pi bilan ikki).");
            }
            var plan = QuickReceiptPlan.Build(planKind, (double)total, paidText.Value ?? 0, _termDays, date, DateTime.Today);
            if (plan.Error == QuickReceiptError.PaidNotPositive)
            {
                field = _paid;
                return T("Укажите сумму предоплаты.", "Алдын ала төлөм суммасын жазыңыз.", "Enter the prepayment amount.", "Ön ödeme tutarını girin.", "Oldindan to'lov summasini kiriting.");
            }
            if (plan.Error == QuickReceiptError.PaidNotBelowTotal)
            {
                field = _paid;
                return T("Предоплата не может быть больше или равна сумме закупки — выберите «Наличные — полная оплата».", "Алдын ала төлөм сатып алуу суммасынан чоң же барабар боло албайт — «Накталай — толук төлөмдү» тандаңыз.",
                    "The prepayment can't be equal to or above the purchase total — choose “Cash — paid in full”.", "Ön ödeme alış tutarına eşit veya büyük olamaz — «Nakit — tam ödeme»yi seçin.",
                    "Oldindan to'lov xarid summasidan katta yoki teng bo'lolmaydi — «Naqd — to'liq to'lov»ni tanlang.");
            }
            paid = _pay == Pay.Prepayment ? CarcassCalc.Money(plan.Paid) : total; // 2026-12-23: округление — в CarcassCalc (check-money-in-views)
            if (FromDrawer && CashWithdrawalGuard.Refusal(paid) is { } refusal)
                return refusal;
            if (!FromDrawer)
            {
                if (!QuickReceiptAccess.IsOwnerOrAdmin)
                    return QuickReceiptAccess.CompanyCashRefusal("", (double)paid, null);
                if (_cashbox.SelectedIndex < 0 || _cashbox.SelectedIndex >= _cashboxes.Count)
                {
                    field = _cashbox;
                    return T("Выберите кассу компании, из которой заплатили.", "Компаниянын кайсы кассасынан төлөнгөнүн тандаңыз.", "Choose the company till you paid from.", "Ödediğiniz şirket kasasını seçin.", "Qaysi kompaniya kassasidan to'langanini tanlang.");
                }
                var box = _cashboxes[_cashbox.SelectedIndex];
                if (QuickReceiptAccess.CompanyCashRefusal(box.Name, (double)paid, box.Balance) is { } cashRefusal)
                    return cashRefusal;
            }
        }
        else if (QuickReceiptPlan.Build("debt", (double)total, 0, _termDays, date, DateTime.Today).Error is not QuickReceiptError.None)
        {
            return T("Срок оплаты — от 1 до 3650 дней.", "Төлөө мөөнөтү — 1ден 3650 күнгө чейин.", "The due period is 1 to 3650 days.", "Vade 1–3650 gün.", "Muddat — 1 dan 3650 kungacha.");
        }

        string? cashboxId = null, shiftId = null;
        if (_pay != Pay.Debt)
        {
            if (FromDrawer)
            {
                if (!PurchasePaymentService.DrawerAvailable || string.IsNullOrWhiteSpace(PosApp.PosCashboxId))
                    return T("Смена закрыта — оплата из ящика недоступна.", "Смена жабык — кассадан төлөө мүмкүн эмес.", "The shift is closed — paying from the drawer is not available.", "Vardiya kapalı — kasadan ödeme yapılamaz.", "Smena yopiq — kassadan to'lash mumkin emas.");
                cashboxId = PosApp.PosCashboxId;
                shiftId = PosApp.ActiveShiftId;
            }
            else
                cashboxId = _cashboxes[_cashbox.SelectedIndex].Id;
        }
        // Вид животного — в названии («Бык — Чуйская»): отдельного поля у сервера нет.
        var kindLabel = CarcassTexts.KindLabel(info.Kind, info.KindText);
        var title = kindLabel.Length > 0 ? kindLabel + " — " + info.Name : info.Name;
        // 2026-12-23 (выкатка сервера 24.12, туши «общий вес»): у компании включено carcasses_shared — туша уходит с mode=shared и видом kind (остаток ведёт туша, у товаров свой остаток 0).
        // Не включено / сервер старый — тело прежнее (вид только в названии).
        // 2026-12-23 (аудит владельца №8, п. 1): kind уходит КОДОМ (bull/cow/…), а не подписью языка интерфейса — иначе фильтр ?kind= и отчёт по видам распадаются на 5 языков; у «Другое» — свой текст владельца.
        var kindCode = MeatCarcassCreate.KindCode(info.Kind, info.KindText);
        request = new MeatCarcassCreateRequest(supplier.Id, title, weight.Value, price.Value, date, _parts.Select(p => new MeatCarcassCreatePart(p.Id, shared ? null : partKgs[p.Id])).ToList(), // 2026-12-26 (Т1): вес части — только без «общего веса»
            PaymentType, paid, _pay is Pay.Debt or Pay.Prepayment ? date.AddDays(_termDays) : null, cashboxId, shiftId, SupplierName: supplier.Name, Total: enteredTotal,
            Mode: shared ? ServerCarcasses.SharedMode : null, Kind: shared && kindCode.Length > 0 ? kindCode : null);
        return null;
    }

    // ------------------------------------------------------------------ отправка

    private async Task SubmitAsync()
    {
        if (_busy)
            return;
        if (_done)
        {
            Close();
            return;
        }
        MeatCarcassCreateRequest request;
        if (_locked && _sent is not null)
            request = _sent; // «Повторить»: тот же запрос и тот же ключ
        else
        {
            if (Validate(out var built, out var field) is { } problem)
            {
                SectionCards.ShowError(_error, problem, field is TextBox ? field : null);
                if (field is not null and not TextBox)
                    field.Focus();
                return;
            }
            request = built!;
            if (request.PurchaseSum() is var sum && QuickReceiptPlan.IsLarge((double)sum) && _confirm.IsChecked != true)
            {
                // Очень большая сумма — отдельное подтверждение галочкой (лишний ноль = деньги из кассы или долг).
                _confirmText.Text = T($"Очень большая сумма: {MoneyText.Som(sum)}. Проверьте вес, цену и число нулей. Подтверждаю, создать тушу.", $"Өтө чоң сумма: {MoneyText.Som(sum)}. Салмакты, бааны жана нөлдөрдүн санын текшериңиз. Ырастайм, союшту түзүү.",
                    $"A very large amount: {MoneyText.Som(sum)}. Check the weight, the price and the number of zeros. I confirm, create the carcass.", $"Çok büyük tutar: {MoneyText.Som(sum)}. Ağırlığı, fiyatı ve sıfır sayısını kontrol edin. Onaylıyorum, karkası oluştur.",
                    $"Juda katta summa: {MoneyText.Som(sum)}. Vazn, narx va nollar sonini tekshiring. Tasdiqlayman, tushani yarating.");
                _confirm.IsVisible = true;
                SectionCards.ShowError(_error, T("Поставьте галочку «Подтверждаю», чтобы создать тушу.", "Союшту түзүү үчүн «Ырастайм» белгисин коюңуз.", "Tick “I confirm” to create the carcass.", "Karkası oluşturmak için «Onaylıyorum» kutusunu işaretleyin.", "Tushani yaratish uchun «Tasdiqlayman» belgisini qo'ying."));
                return;
            }
            _sent = request;
        }

        _busy = true;
        _shell.IsBusy = true;
        _ok.IsEnabled = false;
        _cancel.IsEnabled = false;
        foreach (var c in _inputs)
            c.IsEnabled = false;
        BuildKinds();
        BuildTerm();
        RenderParts();
        _error.IsVisible = false;
        _ok.Content = T("Создаю…", "Түзүлүүдө…", "Creating…", "Oluşturuluyor…", "Yaratilmoqda…");
        MeatCarcassCreateOutcome outcome;
        string? key = null;
        try
        {
            // Один ключ на попытку, хранится вне окна: пока прошлая осталась без ответа и содержимое то же (даже после закрытия и повторного открытия) — ключ прежний.
            // 2026-12-21 (аудит): ключ записывается на диск ДО отправки — обрыв или закрытие кассы посреди запроса не даёт новый ключ и вторую тушу
            key = MeatCarcassCreate.BeginAttempt(request);
            if (key is null)
            {
                // 2026-12-21 (проверка): запись на диск не удалась — на сервер НЕ отправляем (после обрыва ключ потерялся бы и вышла вторая туша)
                outcome = new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Failed, MeatCarcassCreate.NotSavedText());
            }
            else
            {
                outcome = PostOverrideForTests is { } hook
                    ? await hook(request, key).ConfigureAwait(true)
                    : await MeatCarcassCreate.CreateAsync(request, key).ConfigureAwait(true);
                MeatCarcassCreate.Settle(request, key, outcome);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Новая туша: создание упало ({ex.GetType().Name}: {ex.Message}).", "ERROR");
            outcome = new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, MeatCarcassCreate.NoAnswerText());
            if (key is not null)
                MeatCarcassCreate.Settle(request, key, outcome);
            ServerCarcasses.Invalidate();
        }
        finally
        {
            _busy = false;
            _shell.IsBusy = false;
        }
        Outcome = outcome;
        _done = outcome.Ok;
        // 2026-12-22 (ТЗ «Туши по описанию владельца», п. 1): свой вид («Другое» со своим текстом) запоминается — в следующий раз он в списке видов
        if (_done && _info.Read() is { Kind: CarcassKinds.Other, KindText: { Length: > 0 } ownKind } && MeatCounterSettings.RememberCarcassKind(ownKind) is { } kindProblem)
            PosLogger.Log($"Новая туша: свой вид не запомнен ({kindProblem}).", "WARNING");
        _locked = outcome.Result is MeatCarcassCreateResult.NoAnswer or MeatCarcassCreateResult.NotAccepted; // 2026-12-21: «не принято» (нет входа/связи) — ключ тоже хранится, шлём только тем же запросом; исход неизвестен: поля остаются как были, шлём только тем же запросом
        _cancel.IsEnabled = true;
        _ok.IsEnabled = true;
        if (!_locked && !_done)
            foreach (var c in _inputs)
                c.IsEnabled = true; // сервер отказал по существу — человек исправляет поля и пробует снова (ключ забыт)
        if (_done)
            _ok.Content = T("Готово", "Даяр", "Done", "Tamam", "Tayyor");
        else
            _ok.Content = _locked ? T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish") : T("Создать", "Түзүү", "Create", "Oluştur", "Yaratish");
        // 2026-12-26 (живая проверка): экранный диктор читал «Создать» и на «Готово» — имя кнопки вслед за надписью
        AutomationProperties.SetName(_ok, _ok.Content as string ?? "");
        BuildKinds();
        BuildTerm();
        RenderParts();
        Update();
        RefreshPending();

        _results.Children.Clear();
        if (_done)
        {
            var head = new ThemedText("NurFontSubtitle") { Text = "✓ " + MeatCarcassCreate.CreatedText(outcome.Number), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            head.Bind(TextBlock.ForegroundProperty, head.GetResourceObservable("BrushText"));
            AutomationProperties.SetAutomationId(head, "carcass-create-result");
            _results.Children.Add(head);
            // 2026-12-22 (ревью В-1): сумма закупки в ответе сервера не сошлась с введённой — предупреждение под «Создано» (туша уже есть, окно не падает)
            if (outcome.SumWarning.Length > 0)
            {
                var warn = new ThemedText("NurFontBody") { Text = "⚠ " + outcome.SumWarning, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 6, 0, 0) };
                warn.Bind(TextBlock.ForegroundProperty, warn.GetResourceObservable("BrushWarning"));
                AutomationProperties.SetAutomationId(warn, "carcass-create-sum-warning");
                _results.Children.Add(warn);
            }
            _results.IsVisible = true;
            _error.IsVisible = false;
        }
        else
        {
            _results.IsVisible = false;
            SectionCards.ShowError(_error, outcome.Message);
        }
    }

}
