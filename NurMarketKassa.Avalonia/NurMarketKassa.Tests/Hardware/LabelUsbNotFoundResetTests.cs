using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-21 (приёмка Fable, Н-5): после сбоя USB-принтера этикеток печать на принтер Windows, которого нет, не показывает «Проверьте кабель USB (VID_…)».</summary>
public sealed class LabelUsbNotFoundResetTests
{
    [Fact]
    public void MissingSpoolerPrinter_AfterUsbFailure_TextIsNotAboutUsb()
    {
        if (!OperatingSystem.IsWindows())
            return; // спулер Windows есть только на Windows
        typeof(BarcodeLabelService).GetProperty(nameof(BarcodeLabelService.LastUsbNotFound))!.SetValue(null, "VID_1FC9&PID_2016");

        var result = BarcodeLabelService.Print(new LabelPrintRequest("Товар", "4870000000017", "10 сом", 1,
            "nm-test-no-printer-" + Guid.NewGuid().ToString("N")[..8], LabelTemplate.CreateDefault()));

        result.Should().NotBe(LabelPrintResult.Success, "такого принтера нет"); // без службы печати результат может быть другим (проверка Fable) — главное ниже
        BarcodeLabelService.LastUsbNotFound.Should().BeNull("новое задание — прежний «USB не найден» устарел");
        BarcodeLabelService.UsbNotFoundOr("Принтер не найден").Should().Be("Принтер не найден");
    }
}
