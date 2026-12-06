using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>06.12.2026 (владелец: «в аналитике оплата долга показать наличными или без наличными оплатили»): блок оплат долгов в аналитике кассы и
/// программы владельца. Что проверяется: суммы сервера показаны отдельно наличными, безналом, «способ не указан» и всего; сервер без отчёта — в кассе
/// подпись «только эта касса», у владельца «нет данных» без нулей; строки и поля блока не налезают друг на друга и не обрезаются на 1366×768 и 1024×600
/// (русский и кыргызский, длинное название записи).</summary>
[Collection("UiScenarios")]
public sealed class DebtRepaymentsUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly Func<NurMarketApiClient?>? _savedResolver = NurCrmReportsApi.ClientResolver;

    public DebtRepaymentsUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        NurCrmReportsApi.ClientResolver = _savedResolver;
    }

    public static IEnumerable<object[]> Cases() =>
        new[] { (1366, 768), (1024, 600) }.SelectMany(s => new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }
            .SelectMany(l => new[] { false, true }.Select(owner => new object[] { s.Item1, s.Item2, l, owner })));

    private static void StubServer()
    {
        var now = DateTimeOffset.Now.ToString("O");
        UiFake.Server.Json("GET", "/api/main/analytics/finance/", 200,
            "{\"debt_repayments\":{\"total\":\"13456789.50\",\"by_method\":{\"cash\":\"12000000.00\",\"transfer\":\"1456000.00\",\"mixed\":\"789.50\"}}}");
        UiFake.Server.Json("GET", "/api/construction/cashflows/", 200,
            "{\"next\":null,\"results\":["
            + "{\"source_kind\":\"debt_repayment\",\"type\":\"income\",\"status\":\"approved\",\"amount\":\"12000000.00\",\"payment_method\":\"cash\",\"created_at\":\"" + now + "\","
            + "\"name\":\"Погашение долга: Абдырахманова Гүлзада Токтогуловна, оптовый покупатель с очень длинным названием записи\"},"
            + "{\"source_kind\":\"debt_repayment\",\"type\":\"income\",\"status\":\"approved\",\"amount\":\"1456000.00\",\"payment_method\":\"transfer\",\"created_at\":\"" + now + "\",\"name\":\"Долг\"},"
            + "{\"source_kind\":\"debt_repayment\",\"type\":\"income\",\"status\":\"approved\",\"amount\":\"789.50\",\"payment_method\":\"mixed\",\"created_at\":\"" + now + "\",\"name\":\"\"}"
            + "]}");
    }

    private static async Task PrepareAsync(AppLanguage lang, bool owner)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        NurCrmReportsApi.ClientResolver = () => TestHost.Services.GetRequiredService<NurMarketApiClient>();
        IsOwnerProp.SetValue(null, owner);
    }

    private sealed class Opened(Window window, Window? shell, IDisposable? frame) : IDisposable
    {
        public Window Window => window;

        public void Dispose()
        {
            window.Close();
            shell?.Close();
            frame?.Dispose();
            UiShot.Pump();
        }
    }

    /// <summary>Касса — окно «Финансы»; владелец — раздел «Аналитика» внутри оболочки программы владельца (с её меню слева — раздел уже окна).</summary>
    private static Opened OpenAnalytics(bool owner, int width, int height)
    {
        FinanceWindow Create() => TestHost.Services.GetService<FinanceWindow>() ?? Activator.CreateInstance<FinanceWindow>();
        if (!owner)
        {
            var finance = Create();
            return new Opened(finance, null, UiShot.Render(finance, new UiSize(width, height)));
        }
        var shell = new OwnerShellWindow { Width = width, Height = height };
        shell.Show();
        UiShot.Settle(3, 30);
        Window? section = null;
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
        open.Invoke(shell, ["analytics", (Func<Window>)(() => section = Create().AsAnalyticsSection())]);
        UiShot.Settle(8, 30);
        return new Opened(section!, shell, null);
    }

    private static DebtRepaymentsView WaitBlock(Window window, string textBlockName)
    {
        var tabs = window.FindControl<TabControl>("FinanceTabs") ?? window.GetVisualDescendants().OfType<TabControl>().First();
        tabs.SelectedItem = window.FindControl<TabItem>("AnalyticsTab");
        for (var i = 0; i < 150; i++)
        {
            UiShot.Settle(2, 20);
            var found = window.GetVisualDescendants().OfType<DebtRepaymentsView>().FirstOrDefault();
            if (found != null && found.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == textBlockName))
                return found;
        }
        var view = window.GetVisualDescendants().OfType<DebtRepaymentsView>().FirstOrDefault();
        throw new InvalidOperationException("блок оплат долгов не показал " + textBlockName + ": "
            + (view == null ? "блока нет" : string.Join(" | ", view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text))));
    }

    private static string TextOf(Control view, string name) => view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name).Text!;

    private static void AssertNoOverlapOrClip(Window window, DebtRepaymentsView view, string label, AppLanguage lang)
    {
        view.BringIntoView();
        UiShot.Settle(3, 20);
        OverlapProbe.Find(view).Should().BeEmpty($"{label}: поля и строки не налезают");
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!).ToList();
        var clipped = TextClipChecker.Find(window, "debt-pay", lang == AppLanguage.Kyrgyz ? "ky" : "ru")
            .Where(v => texts.Any(t => v.Detail.Contains("«" + (t.Length > 60 ? t[..60] : t))))
            .Select(v => v.Detail).ToList();
        clipped.Should().BeEmpty($"{label}: подписи блока не обрезаны");
        view.Bounds.Width.Should().BeGreaterThan(400, label);
        if (AppMode.IsOwner)
            window.ClientSize.Width.Should().BeGreaterThan(500, label);
        // Суммы плиток лежат в Viewbox (уменьшаются целиком) — у них проверяется сам Viewbox, а не несжатые границы текста.
        var boxes = view.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible
            && (c is Viewbox || (c is TextBlock && !c.GetVisualAncestors().OfType<Viewbox>().Any())));
        foreach (var c in boxes)
        {
            var p = c.TranslatePoint(default, view)!.Value;
            (p.X + c.Bounds.Width).Should().BeLessThanOrEqualTo(view.Bounds.Width + 1.5, $"{label}: «{(c as TextBlock)?.Text ?? "сумма плитки"}» не выходит за блок");
        }
    }

    private static void Shot(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        if (frame is null)
            return;
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        frame.Save(Path.Combine(dir, name + ".png"));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Server_CashAndNonCashShown_NothingOverlaps(int width, int height, AppLanguage lang, bool owner)
    {
        await PrepareAsync(lang, owner);
        StubServer();
        using var opened = OpenAnalytics(owner, width, height);
        var window = opened.Window;
        var view = WaitBlock(window, "debt-pay-total");
        TextOf(view, "debt-pay-cash").Should().Be(MoneyText.Som(12000000m));
        TextOf(view, "debt-pay-noncash").Should().Be(MoneyText.Som(1456000m));
        TextOf(view, "debt-pay-unknown").Should().Be(MoneyText.Som(789.50m), "смешанный способ не записан в наличные");
        TextOf(view, "debt-pay-total").Should().Be(MoneyText.Som(13456789.50m));
        view.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => (t.Text ?? "").Contains("Абдырахманова"), "сами оплаты в списке");
        AssertNoOverlapOrClip(window, view, $"{width}x{height} {lang} owner={owner}", lang);
        Shot(window, $"debt-pay-{width}x{height}-{lang}-{(owner ? "owner" : "kassa")}");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerWithoutReport_TillOnlyForCashier_NoDataForOwner(bool owner)
    {
        await PrepareAsync(AppLanguage.Russian, owner);
        UiFake.Server.Json("GET", "/api/main/analytics/finance/", 403, "{\"detail\":\"нет доступа\"}");
        using var opened = OpenAnalytics(owner, 1024, 600);
        var window = opened.Window;
        var view = WaitBlock(window, "debt-pay-source");
        if (owner)
        {
            TextOf(view, "debt-pay-source").Should().Be(DebtRepaymentsReport.NoDataText);
            view.GetVisualDescendants().OfType<TextBlock>().Should().NotContain(t => t.Name == "debt-pay-total", "неизвестное — не ноль");
        }
        else
        {
            TextOf(view, "debt-pay-source").Should().StartWith("Только эта касса");
        }
        AssertNoOverlapOrClip(window, view, "без сервера owner=" + owner, AppLanguage.Russian);
    }
}
