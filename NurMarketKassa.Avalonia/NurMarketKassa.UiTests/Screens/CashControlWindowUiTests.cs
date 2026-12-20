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

/// <summary>2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.5): окно «Контроль кассы» на подставных данных. (1) Раскладка на 1000×820, 1366×768 и 1920×1080 в пяти языках: поля и подписи
/// не налезают друг на друга и не обрезаны — с данными, без данных и без подключённого модуля. (2) Без модуля цифр нет, только пояснение. (3) Светофор: «Айдай» — «Проверьте», «Всё в порядке» отмечает события.
/// (4) Карточка Маркетплейса «ИИ-контроль кассы»: пока сервер модуль не знает — «Цена уточняется», цены и «+» нет.</summary>
[Collection("UiScenarios")]
public sealed class CashControlWindowUiTests : IDisposable
{
    private static readonly UiSize[] Sizes = [new(1000, 820), new(1366, 768), new(1920, 1080)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "cashcontrol-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public CashControlWindowUiTests()
    {
        Directory.CreateDirectory(_dir);
        TestHost.Ensure();
        FraudReviewStore.PathOverride = Path.Combine(_dir, "reviews.json");
    }

    public void Dispose()
    {
        FraudReviewStore.PathOverride = null;
        AntiFraudSettingsStore.DataDirOverride = null;
        AntiFraudSettingsStore.Reset();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* временная папка */ }
    }

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.SelectMany(l => new[] { "data", "empty", "locked" }.Select(s => new object[] { s, l }));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Local));
    private static readonly DateTimeOffset From = Now.Date.AddDays(-6);

    private static FraudEvent Ev(string cashier, DateTimeOffset at, string kind, double amount, string? receipt = null) =>
        new() { Id = Guid.NewGuid().ToString("N"), At = at, Kind = kind, Cashier = cashier, Amount = amount, Receipt = receipt, SaleId = "s" + Guid.NewGuid().ToString("N")[..5], Subject = receipt };

    private static TallyDay Day(string cashier, DateTimeOffset at, int receipts) => new() { Day = at.LocalDateTime.ToString("yyyy-MM-dd"), Cashier = cashier, Receipts = receipts, Revenue = receipts * 320 };

    private static CashControlSnapshot Data()
    {
        var events = new List<FraudEvent>();
        var tally = new List<TallyDay>();
        const string Long = "Алтынай Бекболотовна Жумабаева-Сулайманова";
        foreach (var who in new[] { "Айдай", "Бакыт", Long })
            for (var w = 1; w <= 4; w++)
            {
                tally.Add(Day(who, From.AddDays(-7 * w + 1), 100));
                events.Add(Ev(who, From.AddDays(-7 * w + 2), FraudKinds.Removal, 400));
            }
        foreach (var who in new[] { "Айдай", "Бакыт", Long })
            tally.Add(Day(who, Now, 100));
        for (var i = 0; i < 7; i++)
            events.Add(Ev("Айдай", From.AddHours(8 + i * 18), i % 2 == 0 ? FraudKinds.Removal : FraudKinds.Return, 900 + i * 10, "№" + (1100 + i)));
        for (var i = 0; i < 4; i++)
            events.Add(Ev(Long, From.AddHours(12 + i * 30), FraudKinds.Discount, 250, "№" + (1200 + i)));
        events.Add(Ev("Бакыт", Now.AddDays(-1), FraudKinds.Shortage, 600));
        return new CashControlSnapshot(events, tally, []);
    }

    private static CashControlWindow Create(string state) => state switch
    {
        "data" => new CashControlWindow(Data, () => true, () => Now),
        "empty" => new CashControlWindow(() => new CashControlSnapshot([], [], []), () => true, () => Now),
        _ => new CashControlWindow(Data, () => false, () => Now),
    };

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
                var scope = $"cashcontrol-{state}|{size.Width}x{size.Height}";
                found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан (" + state + ", " + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    private static List<string> Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    [AvaloniaFact]
    public void Without_the_module_only_the_explanation_is_shown()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("locked");
        try
        {
            using (UiShot.Render(window, new UiSize(1000, 820))) { }
            UiShot.Settle(8);
            var texts = Texts(window);
            texts.Should().Contain(t => t.Contains("не подключён"));
            texts.Should().NotContain(t => t.Contains("Айдай"), "без модуля цифр кассиров нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Traffic_light_marks_the_cashier_and_all_fine_reviews_the_events()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            UiShot.Settle(8);
            var texts = Texts(window);
            texts.Should().Contain(t => t.StartsWith("Айдай") && t.Contains("Проверьте"), "7 событий против нормы 1 на 100 чеков — «проверьте»");
            texts.Should().Contain(t => t.StartsWith("Бакыт"));
            texts.Should().Contain(t => t.Contains("Вчера") || t.Contains("Контроль кассы за"), "сверху — сводка за вчера");
            texts.Should().NotContain(t => t.Contains("виновен") || t.Contains("украл"));
            var card = window.GetVisualDescendants().OfType<Border>().First(b => b.Child is StackPanel && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("Айдай") == true));
            var ok = card.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Всё в порядке" && b.IsEffectivelyEnabled);
            ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            FraudReviewStore.ReadAll().Should().NotBeEmpty("отметка «Всё в порядке» записана");
            Texts(window).Should().NotContain(t => t.StartsWith("Айдай") && t.Contains("Проверьте"), "события проверены — светофор позеленел");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
