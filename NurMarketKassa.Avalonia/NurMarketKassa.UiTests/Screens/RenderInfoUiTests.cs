using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (оптимизация под слабые моноблоки «3 в 1»): строка журнала о реальной отрисовке и видеокарте, порог свободного места, вопрос «Лёгкий интерфейс» при программной отрисовке.</summary>
[Collection("UiScenarios")]
public sealed class RenderInfoUiTests
{
    [Theory]
    [InlineData(0L, false)]
    [InlineData(1L * 1024 * 1024 * 1024, true)]
    [InlineData(3L * 1024 * 1024 * 1024 - 1, true)]
    [InlineData(3L * 1024 * 1024 * 1024, false)]
    [InlineData(60L * 1024 * 1024 * 1024, false)]
    public void IsDiskLow_Threshold_3GB(long free, bool low) => RenderInfo.IsDiskLow(free).Should().Be(low);

    [Fact]
    public void Line_SaysActualRenderAndGpu()
    {
        RenderInfo.Line("Авто", true, "Intel(R) HD Graphics", 5L * 1024 * 1024 * 1024).Should().Contain("ПРОГРАММНАЯ").And.Contain("Intel(R) HD Graphics").And.Contain("5.0 ГБ");
        RenderInfo.Line("Авто", false, "", 0).Should().Contain("видеокарта (ANGLE/OpenGL)").And.Contain("«—»");
        RenderInfo.Line("Авто", null, "x", 1L * 1024 * 1024 * 1024).Should().Contain("не определено");
    }

    [AvaloniaFact]
    public void LowDiskMessage_OnFiveLanguages_AllDifferent()
    {
        TestHost.Ensure();
        var seen = new HashSet<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            var m = RenderInfo.LowDiskMessage(2L * 1024 * 1024 * 1024);
            m.Should().Contain("2.0");
            seen.Add(m).Should().BeTrue("текст на каждом языке свой");
        }
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
    }

    [Fact]
    public void WeakPcAdvisor_SoftwareRender_AsksOnUpTo8GbEvenWithManyCores()
    {
        const long gb = 1024L * 1024 * 1024;
        // 8 ГБ и 4 ядра: обычно не слабый, но при программной отрисовке спрашиваем
        WeakPcAdvisor.ShouldAsk(false, false, 8 * gb, 4).Should().BeFalse();
        WeakPcAdvisor.ShouldAsk(false, false, 8 * gb, 4, softwareRender: true).Should().BeTrue();
        // 16 ГБ — мощный ПК, не спрашиваем и при программной отрисовке
        WeakPcAdvisor.ShouldAsk(false, false, 16 * gb, 8, softwareRender: true).Should().BeFalse();
        // уже спрашивали / режим уже включён — молчим
        WeakPcAdvisor.ShouldAsk(true, false, 4 * gb, 4, softwareRender: true).Should().BeFalse();
        WeakPcAdvisor.ShouldAsk(false, true, 4 * gb, 4, softwareRender: true).Should().BeFalse();
    }
}
