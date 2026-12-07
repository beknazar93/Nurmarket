using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (владелец: «в маркетплейс верни отображение наверху суммы кассы»): функция «Сумма кассы наверху» — по умолчанию выключена; включённая показывает
/// «Касса: N сом» в шапке целиком и без наезда на соседние кнопки (узкое и широкое окно, обычная и сенсорная тема, компактный вид); неизвестный остаток и закрытая пустая
/// смена не показывают «0»; при слепом пересчёте сумма скрыта; на вертикальном телефоне строки нет.</summary>
[Collection("UiScenarios")]
public sealed class HeaderCashUiTests : IDisposable
{
    private readonly bool _enabled = UserPreferences.Instance.HeaderCashEnabled;
    private readonly bool _blind = UserPreferences.Instance.BlindCashCount;
    private readonly string? _shift = NurMarketKassa.PosApp.ActiveShiftId;

    public HeaderCashUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        UserPreferences.Instance.BlindCashCount = false;
    }

    public void Dispose()
    {
        UserPreferences.Instance.HeaderCashEnabled = _enabled;
        UserPreferences.Instance.BlindCashCount = _blind;
        SetShift(_shift);
    }

    private static void SetShift(string? id)
    {
        NurMarketKassa.PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = id;
    }

    private static void Update(MainWindow main, decimal? balance)
    {
        typeof(MainWindow).GetField("_shiftCashBalance", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(main, balance);
        typeof(MainWindow).GetMethod("UpdateShiftBalanceUi", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);
        UiShot.Settle(6, 40);
    }

    private static TextBlock Line(MainWindow main) => main.FindControl<TextBlock>("HeaderCashText")!;

    private static Rect On(Visual visual, Visual root) => new(visual.TranslatePoint(default, root)!.Value, visual.Bounds.Size);

    private static async Task WithMainAsync(UiTheme theme, AppLanguage language, UiSize size, bool shiftOpen, Action<MainWindow> check)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, language);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        SetShift(shiftOpen ? Guid.NewGuid().ToString() : null);
        var main = TestHost.Services.GetRequiredService<MainWindow>();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (UiShot.Render(main, size)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            check(main);
        }
        finally
        {
            UserPreferences.Instance.HeaderCashEnabled = false;
            Update(main, null);
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // не Close: после него тестовый хост Headless зависает
            UiShot.Pump();
        }
    }

    [Fact]
    public void Feature_IsOffByDefault() => new UserPreferences().HeaderCashEnabled.Should().BeFalse("у клиентов само ничего не меняется");

    [AvaloniaTheory]
    [InlineData(1024, 640, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 640, UiTheme.Light, AppLanguage.Uzbek)]
    [InlineData(1024, 768, UiTheme.Touch, AppLanguage.Kyrgyz)]
    [InlineData(1280, 800, UiTheme.Touch, AppLanguage.Russian)]
    [InlineData(1366, 768, UiTheme.Dark, AppLanguage.Turkish)]
    [InlineData(1920, 1080, UiTheme.Light, AppLanguage.English)]
    public async Task Enabled_ShowsTheWholeAmount_WithoutOverlapping(int width, int height, UiTheme theme, AppLanguage language)
    {
        await WithMainAsync(theme, language, new UiSize(width, height), true, main =>
        {
            UserPreferences.Instance.HeaderCashEnabled = true;
            Update(main, 1234567.5m);

            var line = Line(main);
            line.IsEffectivelyVisible.Should().BeTrue();
            line.Text.Should().EndWith(MoneyText.Som(1234567.5m));
            var rect = On(line, main);
            rect.Width.Should().BeGreaterThanOrEqualTo(line.DesiredSize.Width - line.Margin.Left - line.Margin.Right - 0.5, "строка не обрезана");
            rect.Right.Should().BeLessThanOrEqualTo(main.Bounds.Width + 0.5);
            rect.Left.Should().BeGreaterThanOrEqualTo(0);
            var covered = main.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0)
                .Where(b => { var o = On(b, main).Intersect(rect); return o.Width > 1 && o.Height > 1; })
                .Select(b => b.Name ?? b.Content?.ToString() ?? "?").ToList();
            covered.Should().BeEmpty("сумма не наезжает на кнопки шапки");
        });
    }

    [AvaloniaFact]
    public async Task Disabled_ShowsNothing_AndUnknownOrEmptyClosedShift_NeverShowsZero()
    {
        await WithMainAsync(UiTheme.Light, AppLanguage.Russian, UiSize.Large, false, main =>
        {
            UserPreferences.Instance.HeaderCashEnabled = false;
            Update(main, 500m);
            Line(main).IsEffectivelyVisible.Should().BeFalse("функция выключена");

            UserPreferences.Instance.HeaderCashEnabled = true;
            Update(main, 0m);
            Line(main).IsEffectivelyVisible.Should().BeFalse("смена закрыта, в ящике пусто — «0» не показываем");

            Update(main, 500m);
            Line(main).Text.Should().Be("Касса: " + MoneyText.Som(500m) + " (смена закрыта)");

            UserPreferences.Instance.BlindCashCount = true;
            SetShift(Guid.NewGuid().ToString());
            Update(main, 500m);
            Line(main).Text.Should().Be("Касса: скрыто", "слепой пересчёт");
        });
    }

    [AvaloniaFact]
    public async Task PortraitPhone_HidesTheLine()
    {
        await WithMainAsync(UiTheme.Touch, AppLanguage.Russian, new UiSize(600, 960), true, main =>
        {
            // Поворот экрана окно слушает только на Android — в тесте раскладку применяем вручную.
            main.Width = 600;
            main.Height = 960;
            UiShot.Settle(6, 40);
            var apply = typeof(MainWindow).GetMethod("ApplyPortraitLayout", BindingFlags.NonPublic | BindingFlags.Instance)!;
            apply.Invoke(main, null);
            try
            {
                typeof(MainWindow).GetField("_portraitLayout", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main).Should().Be(true, "узкое высокое окно — телефонная раскладка");
                UserPreferences.Instance.HeaderCashEnabled = true;
                Update(main, 500m);
                Line(main).IsEffectivelyVisible.Should().BeFalse();
            }
            finally
            {
                // окно кассы в тестах общее — возвращаем горизонтальную раскладку
                main.Width = 1280;
                main.Height = 800;
                UiShot.Settle(6, 40);
                apply.Invoke(main, null);
            }
        });
    }
}
