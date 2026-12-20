using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса в мясных магазинах»): окна «Туша → разделить на категории» (CarcassSplitDialog), «Туши» (CarcassesWindow) и карточка туши (CarcassCardDialog).
/// Поля, подписи и кнопки не налезают и не обрезаются: 1024×600 и 1366×768, обычная и сенсорная тема, ru / ky / uz / en / tr; разделение применяется к строкам приёмки; кассир не видит денег;
/// расход добавляется в журнал и пересчитывает прибыль; кнопки в приёмке есть, только когда включён модуль «Выход мяса». Журнал — во временном файле, продажи подменены.</summary>
[Collection("UiScenarios")]
public sealed class CarcassMeatUiTests : IDisposable
{
    private static readonly DateTime D1 = new(2026, 12, 1, 9, 0, 0);
    private readonly bool _flag = UserPreferences.Instance.CarcassYieldEnabled;
    private readonly bool _legacy = CarcassYieldFeature.LegacyVisible; // 2026-12-19: старая модель скрыта у всех, тесты её кода включают явно
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;
    private readonly ICarcassStore _store = CarcassJournal.Store;
    private readonly Func<bool>? _money = CarcassesWindow.MoneyProbe;
    private readonly Func<bool>? _open = QuickReceiptAccess.OpenProbe;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "carcass-meat-ui-" + Guid.NewGuid().ToString("N")[..8]);

    public CarcassMeatUiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        CarcassYieldFeature.LegacyVisible = true;
        UserPreferences.Instance.CarcassYieldEnabled = true;
        UserPreferences.Instance.LastDataAccountKey = null;
        CompanyModules.ResetForTests();
        CarcassJournal.Store = new LocalCarcassStore(Path.Combine(_dir, "carcasses.json"));
        CarcassesWindow.MoneyProbe = () => true;
        QuickReceiptAccess.OpenProbe = () => true;
    }

    public void Dispose()
    {
        UserPreferences.Instance.CarcassYieldEnabled = _flag;
        CarcassYieldFeature.LegacyVisible = _legacy;
        UserPreferences.Instance.LastDataAccountKey = _account;
        CompanyModules.ResetForTests();
        CarcassJournal.Store = _store;
        CarcassesWindow.MoneyProbe = _money;
        QuickReceiptAccess.OpenProbe = _open;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    /// <summary>1024×600 и 1366×768 × обычная/сенсорная тема × ru, ky, uz (длинные подписи), en и tr.</summary>
    public static IEnumerable<object[]> Matrix() =>
        from s in new[] { new UiSize(1024, 600), new UiSize(1366, 768) }
        from v in new (UiTheme Theme, AppLanguage Lang)[]
        {
            (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz), (UiTheme.Touch, AppLanguage.Uzbek),
            (UiTheme.Light, AppLanguage.English), (UiTheme.Light, AppLanguage.Turkish),
        }
        select new object[] { s.Width, s.Height, v.Theme, v.Lang };

    private static T ById<T>(Visual root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => AutomationProperties.GetAutomationId(c) == id);

    private static T? ByIdOrNull<T>(Visual root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id);

    private static ReceivingLineVm Kg(string name, double qty = 0) => new() { ProductName = name, Unit = "кг", Quantity = qty, Source = ReceivingSource.Warehouse, IsWeight = true };

    private static List<ReceivingLineVm> Lines() =>
    [
        Kg("Вырезка говяжья"), Kg("Рёбра говяжьи"), Kg("Мякоть говяжья"),
        new() { ProductName = "Стейк рибай порционный", Unit = "шт", Quantity = 0, Source = ReceivingSource.Warehouse },
    ];

    private static async Task Fill(Window window, params (string Id, string Text)[] values)
    {
        foreach (var (id, text) in values)
            UiDrive.Type(window, ById<TextBox>(window, id), text);
        UiShot.Settle(4);
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ окно «Туша → разделить»

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SplitDialog_Filled_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var lines = Lines();
        await NewWindowCheck.Check(() => new CarcassSplitDialog(lines, hasSupplier: true), "carcass-split", theme, lang, new UiSize(w, h), after: async window =>
        {
            await Fill(window, ("carcass-split-gross", "250"), ("carcass-split-price", "800"), ("carcass-split-weight-0", "20"), ("carcass-split-weight-1", "40"), ("carcass-split-weight-2", "150"));
            ById<CheckBox>(window, "carcass-split-pick-3").IsChecked = true;
            UiShot.Settle(4);
            await Fill(window, ("carcass-split-weight-3", "17,3"), ("carcass-split-piece-3", "0,5"));
            ((CarcassSplitDialog)window).BalanceText.Should().NotBeEmpty();
            // 2026-12-18 (ТЗ, кусок B): вид «Другое» со своим текстом, длинное название и дата поступления — поля не налезают друг на друга
            ById<ComboBox>(window, "carcass-split-kind").SelectedIndex = CarcassKinds.Codes.Length; // «Другое» — последний пункт после «Не указан»
            UiShot.Settle(4);
            await Fill(window, ("carcass-split-kind-text", new string('К', 40)), ("carcass-split-name", new string('Н', 64)));
            ById<CalendarDatePicker>(window, "carcass-split-date").SelectedDate = new DateTime(2026, 12, 10);
            UiShot.Settle(4);
        }, sized: false);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task SplitDialog_EmptyReceiving_AndWithError_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => new CarcassSplitDialog(new List<ReceivingLineVm>(), hasSupplier: false), "carcass-split-empty", theme, lang, new UiSize(w, h));
        var withError = Lines();
        await NewWindowCheck.Check(() => new CarcassSplitDialog(withError, hasSupplier: true), "carcass-split-error", theme, lang, new UiSize(w, h), after: async window =>
        {
            await Fill(window, ("carcass-split-gross", "100"), ("carcass-split-price", "800"), ("carcass-split-weight-0", "70"), ("carcass-split-weight-1", "40")); // 110 > 100
            ((CarcassSplitDialog)window).ErrorText.Should().NotBeEmpty("сумма весов больше веса туши");
        });
    }

    [AvaloniaFact]
    public async Task SplitDialog_TzExample_AppliesWeightsAndCostToTheLines()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var lines = Lines();
        var dialog = new CarcassSplitDialog(lines, hasSupplier: true);
        try
        {
            using var shot = UiShot.Render(dialog, new UiSize(1366, 768));
            // 2026-12-13 (решение владельца): галочка «Отходы входят в цену категорий» по умолчанию включена; пример ТЗ (закупка 800, приход 168 000) — со снятой галочкой.
            ById<CheckBox>(dialog, "carcass-split-waste-in-price").IsChecked = false;
            UiShot.Settle(3);
            await Fill(dialog, ("carcass-split-gross", "250"), ("carcass-split-price", "800"), ("carcass-split-weight-0", "20"), ("carcass-split-weight-1", "40"), ("carcass-split-weight-2", "150"));
            ById<TextBlock>(dialog, "carcass-split-total").Text.Should().Be(MoneyText.Som(200_000m));
            dialog.BalanceText.Should().Be("Куплено 250 кг · разделено 210 кг · отходы 40 кг (16 %)");
            dialog.ReceiptText.Should().Contain(MoneyText.Som(168_000m)).And.Contain("210 кг × 800,00 сом/кг");
            UiDrive.Click(dialog, ById<Button>(dialog, "carcass-split-apply"));
            UiShot.Settle(4);
            dialog.Applied.Should().BeTrue();
            lines[0].Quantity.Should().Be(20);
            lines[2].Quantity.Should().Be(150);
            lines.Take(3).Should().OnlyContain(l => l.PurchasePrice == 800 && l.CarcassSplit != null && l.CarcassSplit.Gross == 250m && l.CarcassSplit.Number >= 1);
            lines.Take(3).Select(l => l.CarcassSplit!.CarcassId).Distinct().Should().ContainSingle("все категории связаны с одной тушей");
            lines[3].CarcassSplit.Should().BeNull("штучный товар не отмечен");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-13 (решение владельца): по умолчанию «Отходы входят в цену категорий» включена — приход ровно 200 000, себестоимость категорий ≈ 952,38 (в ТЗ без галочки — 800 и 168 000, см. тест выше).</summary>
    [AvaloniaFact]
    public async Task SplitDialog_WasteInPrice_IsOnByDefault_ReceiptEqualsPurchaseTotal()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var lines = Lines();
        var dialog = new CarcassSplitDialog(lines, hasSupplier: true);
        try
        {
            using var shot = UiShot.Render(dialog, new UiSize(1366, 768));
            ById<CheckBox>(dialog, "carcass-split-waste-in-price").IsChecked.Should().BeTrue("по умолчанию отходы входят в цену категорий");
            await Fill(dialog, ("carcass-split-gross", "250"), ("carcass-split-price", "800"), ("carcass-split-weight-0", "20"), ("carcass-split-weight-1", "40"), ("carcass-split-weight-2", "150"));
            ById<TextBlock>(dialog, "carcass-split-total").Text.Should().Be(MoneyText.Som(200_000m));
            dialog.ReceiptText.Should().Contain(MoneyText.Som(200_000m), "2026-12-13 (аудит Т-3): остаток копеек добирает последняя строка — приход ровно на сумму закупки").And.Contain("952,38");
            UiDrive.Click(dialog, ById<Button>(dialog, "carcass-split-apply"));
            UiShot.Settle(4);
            dialog.Applied.Should().BeTrue();
            lines.Take(3).Should().OnlyContain(l => Math.Abs(l.PurchasePrice - 952.38) < 0.01 && l.CarcassSplit != null && l.CarcassSplit.WasteInPrice);
            lines.Take(3).Sum(l => l.Quantity * l.PurchasePrice).Should().BeApproximately(200_000d, 1d);
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SplitDialog_PieceProduct_NeedsPieceWeight_AndWithoutSupplier_IsRefused()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var lines = Lines();
        var dialog = new CarcassSplitDialog(lines, hasSupplier: false);
        try
        {
            using var shot = UiShot.Render(dialog, new UiSize(1366, 768));
            ById<CheckBox>(dialog, "carcass-split-pick-3").IsChecked = true;
            ById<CheckBox>(dialog, "carcass-split-pick-1").IsChecked = false;
            ById<CheckBox>(dialog, "carcass-split-pick-2").IsChecked = false;
            UiShot.Settle(3);
            await Fill(dialog, ("carcass-split-gross", "30"), ("carcass-split-price", "800"), ("carcass-split-weight-0", "10"), ("carcass-split-weight-3", "17,3"));
            dialog.ErrorText.Should().Contain("вес одной штуки");
            await Fill(dialog, ("carcass-split-piece-3", "0,5"));
            dialog.ErrorText.Should().BeEmpty();
            dialog.BalanceText.Should().Contain("разделено 27 кг").And.Contain("отходы 3 кг");
            UiDrive.Click(dialog, ById<Button>(dialog, "carcass-split-apply"));
            UiShot.Settle(3);
            dialog.Applied.Should().BeFalse("поставщика в приёмке нет — туша не попадёт в журнал");
            dialog.ErrorText.Should().Contain("поставщика");
            lines.Should().OnlyContain(l => l.CarcassSplit == null);
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ «Туши» и карточка

    private static CarcassDoc Doc(string id, int number, DateTime at, params (string Product, decimal Weight)[] lines) => new()
    {
        Id = id, Number = number, At = at, Kind = number == 1 ? "cow" : CarcassKinds.Other, KindText = number == 1 ? "" : "Кулан", Name = number == 1 ? "Алай-Мясо, партия для длинного названия туши" : "",
        ArrivedAt = number == 1 ? at.Date.AddDays(-1) : null, Gross = 250m, PricePerKg = 800m, Total = 200_000m, SupplierName = "Мясокомбинат «Алай-Мясо» Бишкек", ReceiptNumber = "ПР-2026-00000" + number,
        Lines = lines.Select(l => new CarcassLine { ProductId = "p-" + l.Product, Name = l.Product + " говяжья (высший сорт)", Unit = "кг", Weight = l.Weight, Qty = l.Weight, CostPerKg = 800m }).ToList(),
    };

    private static Func<CancellationToken, Task<CarcassReport>> Loader(bool soldOutFirst = true) => ct =>
    {
        var docs = CarcassJournal.Store.Load();
        var sales = new Dictionary<string, IReadOnlyList<CarcassSale>>(StringComparer.OrdinalIgnoreCase)
        {
            ["p-Вырезка"] = new[] { new CarcassSale(D1.AddDays(1), soldOutFirst ? 20m : 5m, 1_500m) },
            ["p-Мякоть"] = new[] { new CarcassSale(D1.AddDays(1), 60m, 1_100m) },
        };
        return Task.FromResult(new CarcassReport(CarcassCalc.Analyze(docs, sales), true, ""));
    };

    private static void Seed()
    {
        CarcassJournal.Store.Save(Doc("A", 1, D1, ("Вырезка", 20m), ("Мякоть", 150m), ("Рёбра", 40m)));
        CarcassJournal.Store.Save(Doc("B", 2, D1.AddDays(3), ("Вырезка", 18m), ("Мякоть", 120m)));
        CarcassJournal.AddExpense("A", 3_000m, "разделка");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task CarcassesWindow_List_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Seed();
        await NewWindowCheck.Check(() => new CarcassesWindow(Loader()), "carcasses", theme, lang, new UiSize(w, h), after: async window =>
        {
            await ((CarcassesWindow)window).LoadAsync();
            ((CarcassesWindow)window).Report!.Stats.Should().HaveCount(2);
        });
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task CarcassCard_WithMoneyAndExpenses_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Seed();
        var report = await Loader()(CancellationToken.None);
        var stat = report.Stats.First(s => s.Doc.Id == "A");
        await NewWindowCheck.Check(() => new CarcassCardDialog("A", async ct => (await Loader()(ct)).Stats.First(s => s.Doc.Id == "A"), stat, "Неполные данные: только продажи этого компьютера (нет связи с сервером)."),
            "carcass-card", theme, lang, new UiSize(w, h));
    }

    [AvaloniaFact]
    public async Task CarcassesWindow_ShowsStatuses_AndHidesMoneyFromTheCashier()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new CarcassesWindow(Loader());
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            window.StatusText.Should().Contain("Туш: 2");
            var all = UiDrive.AllText(window);
            all.Should().Contain("Туша №1").And.Contain("Туша №2").And.Contain("В продаже").And.Contain("Закупка");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_SeesWeightsOnly_NoMoney()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        CarcassesWindow.MoneyProbe = () => false;
        var window = new CarcassesWindow(Loader());
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(8, 30);
            var all = UiDrive.AllText(window);
            all.Should().Contain("Продано").And.Contain("остаток");
            all.ToLowerInvariant().Should().NotContain("сом", "суммы денег кассиру не показываем");
            ByIdOrNull<TextBlock>(window, "carcass-profit-1").Should().BeNull();

            var stat = window.Report!.Stats.First(s => s.Doc.Id == "A");
            var card = new CarcassCardDialog("A", ct => Task.FromResult<CarcassStat?>(stat), stat, "");
            using var shot2 = UiShot.Render(card, new UiSize(1366, 768));
            var text = UiDrive.AllText(card).ToLowerInvariant();
            text.Should().Contain("вырезка").And.NotContain("сом").And.NotContain("дополнительные расходы");
            ByIdOrNull<Button>(card, "carcass-expense-add").Should().BeNull("расходы пишет только владелец и администратор");
            card.Close();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Card_AddingAnExpense_WritesTheJournal_AndRecountsProfit()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var stat = (await Loader()(CancellationToken.None)).Stats.First(s => s.Doc.Id == "A");
        var card = new CarcassCardDialog("A", async ct => (await Loader()(ct)).Stats.First(s => s.Doc.Id == "A"), stat, "");
        try
        {
            using var shot = UiShot.Render(card, new UiSize(1366, 768));
            UiShot.Settle(6);
            ById<TextBlock>(card, "carcass-money-purchase").Text.Should().Be(MoneyText.Som(200_000m));
            ById<TextBlock>(card, "carcass-money-expenses").Text.Should().Be(MoneyText.Som(3_000m));
            // выручка: вырезка 20 кг × 1500 (старшая туша) + мякоть 60 кг × 1100 = 30 000 + 66 000
            ById<TextBlock>(card, "carcass-money-revenue").Text.Should().Be(MoneyText.Som(96_000m));
            ById<TextBlock>(card, "carcass-money-cogs").Text.Should().Be(MoneyText.Som(80m * 800m));
            ById<TextBlock>(card, "carcass-money-current").Text.Should().Be(MoneyText.Som(96_000m - 64_000m - 3_000m));
            ById<TextBlock>(card, "carcass-money-net").Text.Should().Be(MoneyText.Som(96_000m - 200_000m - 3_000m));

            UiDrive.Type(card, ById<TextBox>(card, "carcass-expense-amount"), "2 500,5");
            UiDrive.Type(card, ById<TextBox>(card, "carcass-expense-comment"), "доставка");
            UiDrive.Click(card, ById<Button>(card, "carcass-expense-add"));
            UiShot.Settle(10, 30);
            CarcassJournal.Store.Load().Single(d => d.Id == "A").Expenses.Should().HaveCount(2);
            ById<TextBlock>(card, "carcass-money-expenses").Text.Should().Be(MoneyText.Som(5_500.5m));
            ById<TextBlock>(card, "carcass-money-current").Text.Should().Be(MoneyText.Som(96_000m - 64_000m - 5_500.5m));

            // пустая сумма — ошибка у формы, журнал не меняется
            UiDrive.Type(card, ById<TextBox>(card, "carcass-expense-amount"), "0");
            UiDrive.Click(card, ById<Button>(card, "carcass-expense-add"));
            UiShot.Settle(4);
            card.ErrorText.Should().NotBeEmpty();
            CarcassJournal.Store.Load().Single(d => d.Id == "A").Expenses.Should().HaveCount(2);
        }
        finally
        {
            card.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-18 (ТЗ, кусок B): в списке и карточке — «Туша №N · Вид · Название»; владелец правит вид, название и дату в карточке — журнал и заголовок обновляются; кассир этих полей не видит.</summary>
    [AvaloniaFact]
    public async Task Card_ShowsKindAndName_AndTheOwnerEditsThemAndTheArrivalDate()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var list = new CarcassesWindow(Loader());
        try
        {
            using var shotList = UiShot.Render(list, new UiSize(1366, 768));
            await list.LoadAsync();
            UiShot.Settle(8, 30);
            UiDrive.AllText(list).Should().Contain("Туша №1 · Корова · Алай-Мясо").And.Contain("Туша №2 · Кулан").And.Contain("30.11.2026", "дата поступления выбрана вручную — показана вместо времени прихода");
        }
        finally
        {
            list.Close();
            UiShot.Pump();
        }
        var stat = (await Loader()(CancellationToken.None)).Stats.First(s => s.Doc.Id == "A");
        var card = new CarcassCardDialog("A", async ct => (await Loader()(ct)).Stats.First(s => s.Doc.Id == "A"), stat, "");
        try
        {
            using var shot = UiShot.Render(card, new UiSize(1366, 768));
            UiShot.Settle(6);
            card.Title.Should().StartWith("Туша №1 · Корова · Алай-Мясо");
            ById<ComboBox>(card, "carcass-card-kind").SelectedIndex.Should().Be(2, "корова — второй код после «Не указан»");
            ById<TextBox>(card, "carcass-card-name").Text.Should().StartWith("Алай-Мясо");
            ById<CalendarDatePicker>(card, "carcass-card-date").SelectedDate.Should().Be(new DateTime(2026, 11, 30));

            ById<ComboBox>(card, "carcass-card-kind").SelectedIndex = 3; // телёнок
            UiDrive.Type(card, ById<TextBox>(card, "carcass-card-name"), "Серый");
            ById<CalendarDatePicker>(card, "carcass-card-date").SelectedDate = new DateTime(2026, 12, 2);
            UiDrive.Click(card, ById<Button>(card, "carcass-info-save"));
            UiShot.Settle(10, 30);
            var saved = CarcassJournal.Store.Load().Single(d => d.Id == "A");
            (saved.Kind, saved.Name, saved.ArrivedAt).Should().Be(("calf", "Серый", (DateTime?)new DateTime(2026, 12, 2)));
            card.Title.Should().Be("Туша №1 · Телёнок · Серый");
            saved.Expenses.Should().HaveCount(1, "правка вида не трогает расходы");
        }
        finally
        {
            card.Close();
            UiShot.Pump();
        }

        CarcassesWindow.MoneyProbe = () => false;
        var stat2 = (await Loader()(CancellationToken.None)).Stats.First(s => s.Doc.Id == "A");
        var cashier = new CarcassCardDialog("A", ct => Task.FromResult<CarcassStat?>(stat2), stat2, "");
        try
        {
            using var shot = UiShot.Render(cashier, new UiSize(1366, 768));
            UiShot.Settle(4);
            ByIdOrNull<ComboBox>(cashier, "carcass-card-kind").Should().BeNull("править вид и дату — владелец и администратор");
            cashier.Title.Should().Contain("Телёнок");
        }
        finally
        {
            cashier.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task EmptyJournal_ShowsAHint()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = new CarcassesWindow(Loader());
        try
        {
            using var shot = UiShot.Render(window, new UiSize(1366, 768));
            await window.LoadAsync();
            UiShot.Settle(6, 30);
            ById<TextBlock>(window, "carcasses-empty").Text.Should().Contain("Туша → разделить");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ------------------------------------------------------------------ кнопки в приёмке и включение по модулю

    private static (WarehouseWindow window, WarehouseViewModel vm) OpenWarehouse(int w, int h, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        using var _ = UiShot.Render(window, new UiSize(w, h));
        UiDrive.Find<TabControl>(window, "WarehouseTabs").SelectedItem = UiDrive.Find<TabItem>(window, "ReceivingTabItem");
        UiShot.Settle(10);
        var vm = (WarehouseViewModel)window.DataContext!;
        vm.ReceivingLines.Clear();
        return (window, vm);
    }

    [AvaloniaFact]
    public async Task ReceivingButtons_AreHiddenForEveryone_ByTheOwnerDecision()
    {
        // 2026-12-19: старая локальная модель мяса скрыта у всех клиентов, даже если признак в настройках включён
        await TestHost.WarmAsync();
        CarcassYieldFeature.LegacyVisible = false;
        var (window, vm) = OpenWarehouse(1366, 768, AppLanguage.Russian);
        try
        {
            ById<Button>(window, "carcass-split-button").IsVisible.Should().BeFalse("«Туша → разделить» скрыта у всех");
            var meat = new ReceivingLineVm { Barcode = "2000000000011", ProductName = "Говядина", Source = ReceivingSource.Warehouse, Quantity = 10, PurchasePrice = 800, SalePrice = 1200, Unit = "кг" };
            vm.ReceivingLines.Add(meat);
            UiShot.Settle(10);
            meat.CarcassAllowed.Should().BeFalse("«Выход мяса» скрыт у всех");
            RcvCards.Expand(RcvCards.Card(window, meat));
            ByIdOrNull<Button>(RcvCards.Card(window, meat), "carcass-toggle")?.IsEffectivelyVisible.Should().NotBe(true);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task ReceivingButtons_FollowTheModule_AndTheTaggedLineHidesMeatYield()
    {
        await TestHost.WarmAsync();
        var (window, vm) = OpenWarehouse(1366, 768, AppLanguage.Russian);
        try
        {
            var split = ById<Button>(window, "carcass-split-button");
            split.IsVisible.Should().BeTrue("модуль «Выход мяса» включён");
            ((string)split.Content!).Should().Be("Туша");

            var meat = new ReceivingLineVm { Barcode = "2000000000011", ProductName = "Говядина", Source = ReceivingSource.Warehouse, Quantity = 10, PurchasePrice = 800, SalePrice = 1200, Unit = "кг" };
            vm.ReceivingLines.Add(meat);
            UiShot.Settle(10);
            meat.CarcassAllowed.Should().BeTrue();
            var tagged = new ReceivingLineVm { Barcode = "2000000000028", ProductName = "Вырезка", Source = ReceivingSource.Warehouse, Quantity = 10, PurchasePrice = 800, SalePrice = 1200, Unit = "кг" };
            tagged.CarcassSplit = new CarcassSplitTag("T1", 4, 250m, 800m, false, 800m, 0m);
            vm.ReceivingLines.Add(tagged); // как после восстановления черновика: строка приходит уже с меткой
            UiShot.Settle(8);
            tagged.CarcassAllowed.Should().BeFalse("категория туши — «Выход мяса» не включается");
            RcvCards.Expand(RcvCards.Card(window, tagged));
            ByIdOrNull<Button>(RcvCards.Card(window, tagged), "carcass-toggle")?.IsEffectivelyVisible.Should().NotBe(true);
            ((string)ById<Button>(window, "carcass-split-button").Content!).Should().Be("Туша №4 · категорий: 1");
            ((string)split.Content!).Length.Should().BeLessThan(26, "кнопка короткая — панель «Параметры» на малом экране не растёт");

            UserPreferences.Instance.CarcassYieldEnabled = false; // модуль выключили в Маркетплейсе
            TariffGate.RaisePacksChanged();
            UiShot.Settle(8);
            ById<Button>(window, "carcass-split-button").IsVisible.Should().BeFalse("модуль выключен — кнопок нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
