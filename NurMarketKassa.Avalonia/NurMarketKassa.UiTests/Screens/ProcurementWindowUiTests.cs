using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-19 (ТЗ «ИИ-закупщик», этап 1, исполнитель C): окно «ИИ-закупщик» на подставном снимке. (1) Раскладка всех четырёх вкладок на 1024×768, 1366×768 и 1920×1080 на ru/ky/uz/en/tr —
/// поля и подписи не налезают друг на друга, текст не обрезан. (2) Без подключённого модуля цифр нет, только объяснение. (3) Кнопки «Создать черновик заказа» и «Отправить заказ»: черновик ничего
/// не отправляет, отправка — только после подтверждения и открывает WhatsApp с текстом. (4) Без права на закупочные цены цен и сумм в таблице нет. Журнал закупок — во временной папке.</summary>
[Collection("UiScenarios")]
public sealed class ProcurementWindowUiTests : IDisposable
{
    private static readonly UiSize[] Sizes = [new(1024, 768), new(1366, 768), new(1920, 1080)];
    private static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "procurement-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly bool _readOnly = PurchasesStore.ReadOnly;
    private readonly string? _store = PurchasesStore.DataDirOverride;

    public ProcurementWindowUiTests()
    {
        Directory.CreateDirectory(_dir);
        TestHost.Ensure();
        PurchasesStore.ReadOnly = false;
        PurchasesStore.DataDirOverride = _dir;
    }

    public void Dispose()
    {
        PurchasesStore.ReadOnly = _readOnly;
        PurchasesStore.DataDirOverride = _store;
        try { Directory.Delete(_dir, true); } catch (IOException) { /* временная папка */ }
    }

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek, AppLanguage.English, AppLanguage.Turkish }.SelectMany(l => new[] { "data", "empty", "locked" }.Select(s => new object[] { s, l }));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static List<PlannerSale> Daily(string id, double qty, int days) =>
        Enumerable.Range(0, days).Select(d => new PlannerSale(id, qty, Now.Date.AddDays(-d).AddHours(12).ToUniversalTime())).ToList();

    private static ProcurementSnapshot Data()
    {
        var settings = new ProcurementSettings();
        settings.Normalize();
        var sales = Daily("sugar", 3, 28).Concat(Daily("flour", 2, 28)).Concat(Daily("meat", 4.5, 28)).Concat(Daily("tea", 1, 28)).ToList();
        var ctx = new ProcurementContext(Now, sales, Array.Empty<PlannerReceipt>(), new Dictionary<string, double> { ["flour"] = 6 }, settings);
        const string LongName = "Общество с ограниченной ответственностью «Ата-Тех Дистрибьюшн Кыргызстан»";
        var a = new ProcurementSupplier("A", LongName, 2, 7, 12000, "+996700111222");
        var b = new ProcurementSupplier("B", "Сахар-Опт", 1, 7, 0, "");
        var c = new ProcurementSupplier("C", "ИП Бекболотов", 3, 14, 5000, "+996555000111");
        var inputs = new[]
        {
            new ProcurementSupplierInput(a, [
                new ProcurementProduct("sugar", "Сахар-песок «Кант Азык» 50 кг мешок", "шт", false, 10, 100, Rule: new PlannerOrderRule(12, 0)),
                new ProcurementProduct("flour", "Мука высший сорт", "шт", false, 8, 60, MinQuantity: 20),
                new ProcurementProduct("tea", "Чай чёрный", "шт", false, 3, 0)]),
            new ProcurementSupplierInput(c, [new ProcurementProduct("meat", "Говядина охлаждённая", "кг", true, 5, 520, ShelfLife: new ProcurementShelfLife(4))]),
        };
        var plans = ProcurementPlanner.Plan(ctx, inputs);
        var book = new SupplierPriceBook();
        book.SetManual("sugar", "Сахар-песок «Кант Азык» 50 кг мешок", "B", "Сахар-Опт", 70, Now.AddDays(-2));
        var rises = new List<PriceRiseAlert> { new("flour", "Мука высший сорт", "A", LongName, 52, 60, 15.4, false, true, false, 0, 0, Now.AddDays(-1)) };
        var markups = new Dictionary<string, MarkupAdvice> { ["flour"] = new(60, 65, 8.3, 20, 72) };
        return new ProcurementSnapshot(Now, plans, settings, book, rises, rises, markups, ["Продаж за 28 дней достаточно для расчёта."], 4, [a, b, c]);
    }

    private static ProcurementSnapshot Empty()
    {
        var settings = new ProcurementSettings();
        settings.Normalize();
        return new ProcurementSnapshot(Now, [], settings, new SupplierPriceBook(), [], []);
    }

    private static ProcurementWindow Create(string state, Action<string?, string>? whatsapp = null, bool canSeePurchase = true, Func<string, string, Task<bool>>? confirm = null) => new(
        (_, _) => Task.FromResult(state == "empty" ? Empty() : Data()),
        () => state != "locked",
        whatsapp ?? ((_, _) => { }),
        () => canSeePurchase,
        confirm ?? ((_, _) => Task.FromResult(true)));

    private static List<string> Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    private static Button? ButtonByName(Window w, string name) => w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && b.Content is string s && s == name);

    /// <summary>Поздно отправленный заказ — чтобы вкладка «Заказы» показала напоминание «не привезли».</summary>
    private static void SeedLateOrder()
    {
        var late = new PurchaseOrder { SupplierId = "A", SupplierName = "Ата-Тех", SupplierPhone = "+996700111222", Status = "draft", Author = "ИИ-закупщик" };
        late.Lines.Add(new PurchaseOrderLine { ProductId = "sugar", Name = "Сахар", Unit = "шт", Qty = 24, Price = 100 });
        var saved = PurchasesStore.SaveOrder(late);
        PurchasesStore.SetOrderStatus(saved.Id, "sent");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public void Window_FitsWithoutOverlapOrClipping(string state, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var found = new List<string>();
        foreach (var size in Sizes)
        {
            var window = Create(state);
            try
            {
                using (UiShot.Render(window, size)) { }
                UiShot.Settle(8);
                var tabs = state == "data" ? new[] { 0, 1, 2, 3 } : new[] { 0 };
                foreach (var tab in tabs)
                {
                    window.ShowTabForTests(tab);
                    UiShot.Settle(6);
                    var scope = $"procurement-{state}-tab{tab}|{size.Width}x{size.Height}";
                    found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                    found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
                }
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан (" + state + ", " + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    [AvaloniaFact]
    public void Late_order_banner_does_not_overlap_on_the_orders_tab()
    {
        SeedLateOrder();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var found = new List<string>();
        foreach (var size in Sizes)
        {
            var window = Create("data");
            try
            {
                using (UiShot.Render(window, size)) { }
                UiShot.Settle(8);
                found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, $"procurement-late|{size.Width}x{size.Height}").Select(v => v.Detail));
                found.AddRange(TextClipChecker.Find(window, $"procurement-late|{size.Width}x{size.Height}", "ru").Select(v => v.Detail));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty(string.Join("\n", found.Take(20)));
    }

    [AvaloniaFact]
    public void Without_the_module_only_the_explanation_is_shown()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("locked");
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            var texts = Texts(window);
            texts.Should().Contain(t => t.Contains("не подключён"));
            texts.Should().NotContain(t => t.Contains("Ата-Тех"), "без модуля цифр и поставщиков нет");
            ButtonByName(window, "Создать черновик заказа").Should().BeNull();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Suppliers_are_shown_with_sum_and_criticals_and_hint_is_available()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            window.SessionCount.Should().BeGreaterThan(1, "у двух поставщиков есть что заказать");
            var texts = Texts(window);
            texts.Should().Contain(t => t.Contains("Сахар-песок"));
            texts.Should().Contain(t => t.Contains("Говядина"));
            ButtonByName(window, "Почему столько?").Should().NotBeNull("у каждой строки есть расчёт");
            ButtonByName(window, "Создать черновик заказа").Should().NotBeNull();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Draft_button_saves_a_draft_and_sends_nothing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var opened = new List<string>();
        var window = Create("data", (phone, text) => opened.Add(text));
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            var button = ButtonByName(window, "Создать черновик заказа")!;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(10);
            var drafts = PurchasesStore.Orders();
            drafts.Should().NotBeEmpty("черновик создан");
            drafts.Should().OnlyContain(o => o.Status == "draft" && o.SentAt == null, "кнопка «Создать черновик» ничего не отправляет");
            opened.Should().BeEmpty("WhatsApp не открывался");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Send_asks_first_then_opens_whatsapp_and_marks_the_order_sent()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var opened = new List<(string? Phone, string Text)>();
        var asked = 0;
        var window = Create("data", (phone, text) => opened.Add((phone, text)), confirm: (_, _) => { asked++; return Task.FromResult(true); });
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            var button = ButtonByName(window, "Отправить заказ")!;
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(12);
            asked.Should().Be(1, "перед отправкой спрашиваем владельца");
            opened.Should().ContainSingle().Which.Text.Should().Contain("Поставщику:").And.Contain("Сумма по закупочным ценам"); // первая карточка — крупнейший заказ (мясо ИП Бекболотова)
            PurchasesStore.Orders().Should().Contain(o => o.Status == "sent" && o.SentAt != null);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Declined_confirmation_sends_nothing()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var opened = 0;
        var window = Create("data", (_, _) => opened++, confirm: (_, _) => Task.FromResult(false));
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            ButtonByName(window, "Отправить заказ")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(12);
            opened.Should().Be(0);
            PurchasesStore.Orders().Should().NotContain(o => o.Status == "sent");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Without_purchase_right_prices_and_sums_are_hidden()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("data", canSeePurchase: false);
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            var texts = Texts(window);
            texts.Should().NotContain(t => t == "Цена" || t == "Сумма", "колонок цены и суммы нет");
            texts.Should().NotContain(t => t.Contains("520") && t.Contains("сом"), "закупочные цены скрыты");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
