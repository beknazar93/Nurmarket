using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>
/// 2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель C): окно «ИИ-закупщик» в программе владельца (платный модуль <c>ai_procurement</c>, право «Заказ поставщику» can_purchase_orders).
/// Четыре вкладки: «Что заказать» (карточки поставщиков со строками, количество правится прямо в строке, «Почему столько?», выбор по минимальной сумме, «Создать черновик заказа»,
/// «Отправить заказ» через WhatsApp), «Сравнение цен» («дешевле у другого поставщика» с кнопкой «Перенести»), «Закупочные цены» (подорожания за 30/90 дней и совет по наценке),
/// «Настройки». Расчёт делает ядро ProcurementPlanner в фоне (<see cref="ProcurementDataLoader"/>); окно только показывает и принимает правки.
/// Ничего не отправляется и не меняется само: черновик — по кнопке, WhatsApp открывается с готовым текстом, цену продажи окно не меняет. Закупочные цены и суммы — только с правом на закупку.
/// Разметка — одна прокручиваемая колонка, строки таблицы — Grid с фиксированными колонками, подписи переносятся: поля не налезают на окнах 1000×820 … 1920×1080.
/// Без подключённого модуля окно только объясняет, что нужно подключить в Маркетплейсе.
/// </summary>
public sealed partial class ProcurementWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly Func<bool, CancellationToken, Task<ProcurementSnapshot>> _load;
    private readonly Func<bool> _available;
    private readonly Action<string?, string> _openWhatsApp;
    private readonly Func<bool> _canSeePurchase;
    private readonly Func<string, string, Task<bool>> _confirm;
    private readonly CancellationTokenSource _closing = new();

    private readonly TextBlock _status = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Border _locked = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12), IsVisible = false };
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly WrapPanel _tabBar = new() { Orientation = Orientation.Horizontal };
    private readonly Button[] _tabButtons = new Button[4];
    private readonly StackPanel _content = new() { Spacing = 10 };
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    private int _tab;
    private ProcurementSnapshot? _snapshot;
    private List<ProcurementSupplierSession> _sessions = [];
    private bool _loading;
    private bool _sentNotice;

    public ProcurementWindow() : this(null, null, null, null, null)
    {
    }

    /// <param name="load">Откуда брать снимок (для проверок); по умолчанию — <see cref="ProcurementDataLoader"/>.</param>
    /// <param name="available">Подключён ли модуль; по умолчанию — <see cref="AiProcurementFeature.IsAvailable"/>.</param>
    /// <param name="openWhatsApp">Как открыть WhatsApp (телефон, текст); по умолчанию — <see cref="PurchaseDocs.OpenWhatsApp"/> (в проверках подменяется, браузер не открывается).</param>
    /// <param name="canSeePurchase">Можно ли видеть закупочные цены; по умолчанию — программа владельца или право «Закупка».</param>
    /// <param name="confirm">Вопрос «Отправить?» (заголовок, текст) → да/нет; по умолчанию — окно подтверждения программы.</param>
    public ProcurementWindow(Func<bool, CancellationToken, Task<ProcurementSnapshot>>? load, Func<bool>? available, Action<string?, string>? openWhatsApp, Func<bool>? canSeePurchase, Func<string, string, Task<bool>>? confirm)
    {
        _load = load ?? ProcurementDataLoader.LoadAsync;
        _available = available ?? (() => AiProcurementFeature.IsAvailable);
        _openWhatsApp = openWhatsApp ?? PurchaseDocs.OpenWhatsApp;
        _canSeePurchase = canSeePurchase ?? DefaultCanSeePurchase;
        _confirm = confirm ?? new Func<string, string, Task<bool>>((title, text) => PosDialogs.ConfirmYesNoModalAsync(this, text, title, T("Отправить", "Жөнөтүү", "Send", "Gönder", "Yuborish"), T("Отмена", "Жок", "Cancel", "İptal", "Bekor qilish")));
        Title = T("ИИ-закупщик", "ИИ-сатып алуучу", "AI buyer", "Yapay zekâ satın almacı", "AI xaridor");
        Width = 1000;
        Height = 820;
        MinWidth = 960;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => _closing.Cancel();

        Soft(_status);
        PanelLook(_locked);
        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap }));
        head.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Сам считает, что и сколько заказать у каждого поставщика, сравнивает цены и предупреждает о подорожании. Вы только проверяете количество и нажимаете «Отправить заказ» — сами заказы и цены продажи он не меняет.",
                "Ар бир жеткирүүчүдөн эмнени жана канча буйрутма берүүнү өзү эсептейт, баа салыштырат жана кымбаттаганы тууралуу эскертет. Сиз санын текшерип «Заказды жөнөтүү» басасыз — заказдарды жана сатуу баасын өзү өзгөртпөйт.",
                "It works out what and how much to order from each supplier, compares prices and warns about price rises. You only check the quantities and press “Send order” — it changes neither orders nor selling prices on its own.",
                "Her tedarikçiden ne kadar sipariş edileceğini kendisi hesaplar, fiyatları karşılaştırır ve zam konusunda uyarır. Siz yalnızca miktarları kontrol edip «Siparişi gönder»e basarsınız — siparişleri ve satış fiyatlarını kendiliğinden değiştirmez.",
                "Har bir yetkazib beruvchidan nima va qancha buyurtma qilishni o'zi hisoblaydi, narxlarni solishtiradi va qimmatlashdan ogohlantiradi. Siz faqat miqdorni tekshirib «Buyurtmani yuborish»ni bosasiz — buyurtmalarni va sotuv narxlarini o'zi o'zgartirmaydi."),
        }));

        BuildLocked();
        var names = new[]
        {
            T("Что заказать", "Эмнени заказ берүү", "What to order", "Ne sipariş edilecek", "Nima buyurtma qilish"),
            T("Сравнение цен", "Баа салыштыруу", "Price comparison", "Fiyat karşılaştırma", "Narx solishtirish"),
            T("Закупочные цены", "Сатып алуу баалары", "Purchase prices", "Alış fiyatları", "Xarid narxlari"),
            T("Настройки", "Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar"),
        };
        for (var i = 0; i < _tabButtons.Length; i++)
        {
            var index = i;
            var b = SectionCards.Secondary(names[i]);
            b.Margin = new Thickness(0, 0, 8, 6);
            b.Click += (_, _) => ShowTab(index);
            _tabButtons[i] = b;
            _tabBar.Children.Add(b);
        }
        _body.Children.Add(_tabBar);
        _body.Children.Add(_status);
        _body.Children.Add(_content);

        var layout = new StackPanel { Spacing = 8, Margin = new Thickness(20, 14, 20, 16) };
        layout.Children.Add(head);
        layout.Children.Add(_locked);
        layout.Children.Add(_body);
        _scroll.Content = layout;
        Content = _scroll;
        UpdateTabButtons();
        Opened += async (_, _) => await LoadAsync(false).ConfigureAwait(true);
    }

    private static bool DefaultCanSeePurchase()
    {
        if (AppMode.IsOwner)
            return true;
        try
        {
            return App.GetRequiredService<IPermissionService>().HasPermission(PosPermissions.ViewProcurement);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>Открыть окно (одно на программу). Право «Заказ поставщику»: у сотрудника с отключённым правом — сообщение вместо окна. Вызывает программа владельца (или касса с её разделами).</summary>
    public static void Open(Window? owner)
    {
        if (owner is not null && !FuncRightGate.Allow(owner, FuncRights.PurchaseOrders))
            return;
        const string key = "ProcurementWindow";
        if (WindowSingleton.TryActivate(key))
            return;
        var window = new ProcurementWindow();
#if !NURANDROID
        if (owner is not null && ModalWindowManager.IsOpenModal(owner))
            ModalWindowManager.Track(window);
#endif
        if (owner != null)
            window.Show(owner);
        else
            window.Show();
        WindowSingleton.Register(key, window);
    }

    // ------------------------------------------------------------------ разметка (общие кирпичики)

    private static T Soft<T>(T c) where T : TextBlock
    {
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushTextSoft"));
        return c;
    }

    private static T Strong<T>(T c) where T : TextBlock
    {
        c.FontWeight = FontWeight.Bold;
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushText"));
        return c;
    }

    private static T Colored<T>(T c, string brush) where T : TextBlock
    {
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable(brush));
        return c;
    }

    private static void PanelLook(Border b)
    {
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("BrushPanel"));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("BrushBorder"));
    }

    /// <summary>Значок-плашка: короткая метка на строке («Скоропорт», «Подорожал на 15 %»); фон и текст — из пары кистей темы.</summary>
    private static Border Pill(string text, string background, string foreground)
    {
        var label = new ThemedText("NurFontCaption") { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable(foreground));
        var pill = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3), Child = label, Margin = new Thickness(0, 0, 6, 4) };
        pill.Bind(Border.BackgroundProperty, pill.GetResourceObservable(background));
        return pill;
    }

    private void BuildLocked()
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Strong(new ThemedText("NurFontSubtitle")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Модуль «ИИ-закупщик» не подключён", "«ИИ-сатып алуучу» модулу туташтырылган эмес", "The “AI buyer” module is not connected", "«Yapay zekâ satın almacı» modülü bağlı değil", "«AI xaridor» moduli ulanmagan"),
        }));
        box.Children.Add(Soft(new ThemedText("NurFontBody")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = T("Подключите его в Маркетплейсе (цену показывает сервер NurCRM). Пока модуль не подключён, «Рекомендуемый заказ» и «Заказ по минимуму» в закупках работают как раньше.",
                "Аны Маркетплейстен туташтырыңыз (баасын NurCRM сервери көрсөтөт). Модуль туташтырылмайынча, сатып алуулардагы «Сунушталган заказ» жана «Минимум боюнча заказ» мурдагыдай иштейт.",
                "Connect it in the Marketplace (the price is shown by the NurCRM server). Until the module is connected, “Recommended order” and “Order by minimum” in Purchases work as before.",
                "Pazaryerinden bağlayın (fiyatı NurCRM sunucusu gösterir). Modül bağlanana kadar satın almadaki «Önerilen sipariş» ve «Asgari stok siparişi» eskisi gibi çalışır.",
                "Marketpleysda ulang (narxni NurCRM serveri ko'rsatadi). Modul ulanmaguncha xaridlardagi «Tavsiya etilgan buyurtma» va «Minimum bo'yicha buyurtma» avvalgidek ishlaydi."),
        }));
        _locked.Child = box;
    }

    // ------------------------------------------------------------------ загрузка

    private async Task LoadAsync(bool force)
    {
        if (_loading)
            return;
        var available = _available();
        _locked.IsVisible = !available;
        _body.IsVisible = available;
        if (!available)
            return;
        _loading = true;
        SetStatus(T("Считаю по остаткам, продажам и приходам… (расчёт идёт в фоне, окно можно двигать)", "Калдыктар, сатуулар жана кирешелер боюнча эсептелүүдө… (эсептөө фондо жүрөт)",
            "Calculating from stock, sales and receipts… (it runs in the background)", "Stok, satış ve girişlerden hesaplanıyor… (arka planda çalışır)", "Qoldiq, sotuv va kirimlar bo'yicha hisoblanmoqda… (fonda ishlaydi)"));
        try
        {
            var snapshot = await _load(force, _closing.Token).ConfigureAwait(true);
            SetSnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-закупщик: план не посчитан ({ex}).", "WARNING");
            SetStatus(T("Не удалось посчитать план: ", "Планды эсептөө мүмкүн болгон жок: ", "The plan could not be calculated: ", "Plan hesaplanamadı: ", "Rejani hisoblab bo'lmadi: ") + ServerOutageMonitor.UserText(ex)); // 2026-12-20: сырой ex.Message кассиру не показываем (храповик RawExceptionTextRatchetTests)
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Показать готовый снимок (после загрузки; тесты вызывают сами).</summary>
    public void SetSnapshot(ProcurementSnapshot snapshot)
    {
        _snapshot = snapshot;
        _sessions = snapshot.CreateSessions();
        _sentNotice = false;
        SetStatus("");
        Render();
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
    }

    private void ShowTab(int index)
    {
        _tab = index;
        UpdateTabButtons();
        Render();
    }

    private void UpdateTabButtons()
    {
        for (var i = 0; i < _tabButtons.Length; i++)
            _tabButtons[i].FontWeight = i == _tab ? FontWeight.Bold : FontWeight.Normal;
    }

    private void Render()
    {
        _content.Children.Clear();
        if (_snapshot is null)
            return;
        switch (_tab)
        {
            case 0: RenderOrders(); break;
            case 1: RenderComparison(); break;
            case 2: RenderPrices(); break;
            default: RenderSettings(); break;
        }
    }

    private static string Q(double v) => v.ToString("0.###", PurchasesWindow.Ru);

    private string Money(double v) => _canSeePurchase() ? MoneyText.Som(v) : "";

    // ------------------------------------------------------------------ наружу для проверок

    public string StatusText => _status.Text ?? "";
    public int SessionCount => _sessions.Count;
    public IReadOnlyList<ProcurementSupplierSession> Sessions => _sessions;
    public void ShowTabForTests(int index) => ShowTab(index);
    public Task ReloadForTests() => LoadAsync(true);
}
