using FluentAssertions;
using NurMarketKassa.Services.Hardware;
using Xunit;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-10 (аудит Android-кассы, п. 3.1): вид аппарата по производителю и модели, а не по диагонали.</summary>
public class PosTerminalPolicyTests
{
    [Theory]
    [InlineData("SUNMI", "T1mini-G")]
    [InlineData("SUNMI", "T2mini")]
    [InlineData("Sunmi", "T2 mini")]
    [InlineData("SUNMI", "T2s")]
    [InlineData("SUNMI", "T2")]
    [InlineData("SUNMI", "D2s")]
    [InlineData("SUNMI", "D3 PRO")]
    [InlineData("SUNMI", "K2")]
    [InlineData("SUNMI", "Sunmi T2mini")]
    [InlineData("iMin", "D4-503")]
    [InlineData("iMin", "Falcon 1")]
    public void Desktop_terminals(string maker, string model) =>
        PosTerminalPolicy.Classify(maker, model).Should().Be(PosTerminalKind.Desktop);

    [Theory]
    [InlineData("SUNMI", "V1s")]
    [InlineData("SUNMI", "V2_PRO")]
    [InlineData("SUNMI", "V2s")]
    [InlineData("SUNMI", "P2")]
    [InlineData("SUNMI", "L2s")]
    [InlineData("SUNMI", "M2")]
    [InlineData("iMin", "Swift 1")]
    [InlineData("iMin", "Swan 2")]
    public void Handheld_devices(string maker, string model) =>
        PosTerminalPolicy.Classify(maker, model).Should().Be(PosTerminalKind.Handheld);

    [Theory]
    [InlineData("samsung", "SM-T510")]   // не Sunmi: «T» в названии планшета ничего не значит
    [InlineData("Xiaomi", "Redmi 12")]
    [InlineData("SUNMI", "")]
    [InlineData("SUNMI", "Unknown1")]
    [InlineData(null, null)]
    public void Unknown_devices_fall_back_to_screen_size(string? maker, string? model)
    {
        PosTerminalPolicy.Classify(maker, model).Should().Be(PosTerminalKind.Unknown);
        PosTerminalPolicy.IsHandheld(maker, model, sizeSaysHandheld: true).Should().BeTrue();
        PosTerminalPolicy.IsHandheld(maker, model, sizeSaysHandheld: false).Should().BeFalse();
    }

    [Fact]
    public void Known_model_overrides_wrong_screen_size()
    {
        PosTerminalPolicy.IsHandheld("SUNMI", "T2mini", sizeSaysHandheld: true).Should().BeFalse("11,6\" с неверной плотностью — всё равно настольный");
        PosTerminalPolicy.IsHandheld("SUNMI", "V2", sizeSaysHandheld: false).Should().BeTrue();
    }
}
