using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-28 (Tovi TQ8 1024×768): брейкпоинты compact/regular (<see cref="ScreenClasses"/>), запас на границе, классы на окне, масштаб программы владельца на таких экранах.</summary>
[Collection("UiScenarios")]
public sealed class ScreenClassTests
{
    [Theory]
    [InlineData(800, ScreenClass.Compact)]
    [InlineData(1024, ScreenClass.Compact)]
    [InlineData(1100, ScreenClass.Compact)]
    [InlineData(1101, ScreenClass.Regular)]
    [InlineData(1280, ScreenClass.Regular)]
    [InlineData(1366, ScreenClass.Regular)]
    [InlineData(1920, ScreenClass.Regular)]
    public void OfWidth_FirstCalculation(double width, ScreenClass expected) =>
        ScreenClasses.OfWidth(width).Should().Be(expected);

    [Fact]
    public void OfWidth_UnknownWidth_KeepsPrevious()
    {
        ScreenClasses.OfWidth(0, ScreenClass.Compact).Should().Be(ScreenClass.Compact);
        ScreenClasses.OfWidth(double.NaN, ScreenClass.Regular).Should().Be(ScreenClass.Regular);
        ScreenClasses.OfWidth(0).Should().Be(ScreenClass.Regular, "без размера и без прежнего значения — обычный экран, ничего не меняем");
    }

    [Fact]
    public void OfWidth_HasHysteresis_NoPingPongOnBoundary()
    {
        // уже «Compact»: до 1124 остаётся; уже «Regular»: до 1100 включительно переходит
        ScreenClasses.OfWidth(1110, ScreenClass.Compact).Should().Be(ScreenClass.Compact);
        ScreenClasses.OfWidth(1124, ScreenClass.Compact).Should().Be(ScreenClass.Compact);
        ScreenClasses.OfWidth(1125, ScreenClass.Compact).Should().Be(ScreenClass.Regular);
        ScreenClasses.OfWidth(1110, ScreenClass.Regular).Should().Be(ScreenClass.Regular);
        ScreenClasses.OfWidth(1100, ScreenClass.Regular).Should().Be(ScreenClass.Compact);
    }

    [Theory]
    [InlineData(600, true)]
    [InlineData(768, true)]
    [InlineData(800, true)]
    [InlineData(801, false)]
    [InlineData(1080, false)]
    public void IsShortHeight(double height, bool expected) => ScreenClasses.IsShortHeight(height).Should().Be(expected);

    [Fact]
    public void OwnerScale_OnToviScreen_Is100Percent_NotShrunkTo90()
    {
        // Tovi TQ8: 1024×768, рабочая область 1024×728 (панель задач 40) → доступно 1000×704 точек (запас 24).
        UiScaleHelper.ComputeScale(100, 1000, 704, ScreenClasses.OwnerDesignWidth, ScreenClasses.OwnerDesignHeight).Should().Be(1.0);
        // раньше «родная» ширина 1180 давала подгонку 0,85 → пол 0,9
        UiScaleHelper.ComputeScale(100, 1000, 704, 1180, 640).Should().BeApproximately(0.9, 0.0001);
        // широкие экраны не меняются: выбор владельца 100 % ограничивает масштаб
        UiScaleHelper.ComputeScale(100, 1342, 744, ScreenClasses.OwnerDesignWidth, ScreenClasses.OwnerDesignHeight).Should().Be(1.0);
        UiScaleHelper.ComputeScale(100, 1896, 1016, ScreenClasses.OwnerDesignWidth, ScreenClasses.OwnerDesignHeight).Should().Be(1.0);
        // 800×600: по-прежнему пол подгонки (читаемость), а не микроскопический шрифт
        UiScaleHelper.ComputeScale(100, 776, 536, ScreenClasses.OwnerDesignWidth, ScreenClasses.OwnerDesignHeight).Should().BeApproximately(UiScaleHelper.FitFloor, 0.0001);
    }

    [AvaloniaFact]
    public void Track_SetsAndClearsClasses_ByActualSize_WithoutTouchingPreferences()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var scale = NurMarketKassa.Services.UserPreferences.Instance.UiScalePercent;
        var collapsed = NurMarketKassa.Services.UserPreferences.Instance.OwnerSidebarCollapsed;
        var changes = new List<(ScreenClass, bool)>();
        var window = new Window { Width = 1366, Height = 768, Content = new Border() };
        try
        {
            window.Show();
            UiShot.Settle(2, 20);
            ScreenClasses.Track(window, (c, s) => changes.Add((c, s)));
            ScreenClasses.IsCompact(window).Should().BeFalse("1366 — обычный экран");
            ScreenClasses.IsShort(window).Should().BeTrue("768 — низкое окно");

            window.Width = 1024;
            UiShot.Settle(3, 20);
            ScreenClasses.IsCompact(window).Should().BeTrue("1024 — моноблок");

            window.Width = 1110; // внутри запаса границы — класс не меняется
            UiShot.Settle(3, 20);
            ScreenClasses.IsCompact(window).Should().BeTrue();

            window.Width = 1400;
            window.Height = 1000;
            UiShot.Settle(3, 20);
            ScreenClasses.IsCompact(window).Should().BeFalse();
            ScreenClasses.IsShort(window).Should().BeFalse();
            changes.Should().NotBeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
        NurMarketKassa.Services.UserPreferences.Instance.UiScalePercent.Should().Be(scale, "брейкпоинты ничего не пишут в настройки");
        NurMarketKassa.Services.UserPreferences.Instance.OwnerSidebarCollapsed.Should().Be(collapsed);
    }
}
