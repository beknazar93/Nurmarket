using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.PrinterSetup;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-05 (жалоба владельца: касса не видит встроенный принтер моноблока по LPT): поиск LPT с любым номером, пункты «выбрать вручную»,
/// понятная ошибка. Настоящие порты ПК не нужны: имена устройств и реестр — подменные, запись — в заведомо несуществующий порт.</summary>
public sealed class LptPortsTests
{
    [Fact]
    public void Scan_FindsAnyNumber_AndKeepsRegistryOnlyPortsForManualChoice()
    {
        var scan = PrinterDiscoveryService.ScanLpt(
            ["C:", "COM1", "LPT12", "LPT3", "NOTLPT7", "PhysicalDrive0"],
            [@"\Device\Parallel0 = \DosDevices\LPT5", @"\Device\Parallel1 = \DosDevices\LPT3"],
            port => port is "LPT3" or "LPT12");

        scan.Detected.Should().Equal("LPT3", "LPT12");
        scan.RegistryOnly.Should().Equal("LPT5");
        scan.Report.Should().Contain("LPT3, LPT12").And.Contain("Parallel0").And.Contain("LPT1, LPT2, LPT4, LPT5");
    }

    [Fact]
    public void Scan_NothingThere_ReportsWhyPortsWereDropped()
    {
        var scan = PrinterDiscoveryService.ScanLpt([], [], _ => false);

        scan.Detected.Should().BeEmpty();
        scan.RegistryOnly.Should().BeEmpty();
        scan.Report.Should().Contain("найдено — нет").And.Contain("отброшены (QueryDosDevice их не видит) — LPT1, LPT2, LPT3, LPT4");
    }

    [Fact]
    public void ManualEntries_OfferLpt1To3AndSavedPorts_OnlyWhenNotFound()
    {
        var found = new[] { new DiscoveredPrinter("🔌 LPT1 (параллельный порт)", "LPT1") };

        var manual = PrinterDiscoveryService.ManualLptEntries(found, ["LPT1", "COM3", "lpt7:", "XP-58", null]);

        manual.Select(x => x.DevicePath).Should().Equal("LPT2", "LPT3", "LPT7");
        manual.Should().OnlyContain(x => x.NotDetected && x.Label.Contains("не обнаружен") && !x.IsVirtual);
    }

    [Fact]
    public void Wizard_PutsNotDetectedPortsLast()
    {
        var others = new[]
        {
            new DiscoveredPrinter("🔌 LPT2 — выбрать вручную (не обнаружен)", "LPT2") { NotDetected = true },
            new DiscoveredPrinter("🔌 COM3 (последовательный порт)", "COM3"),
        };

        var list = PrinterInventoryBuilder.Build([], [], others);

        list.Select(x => x.DevicePath).Should().Equal("COM3", "LPT2");
        list[1].NotDetected.Should().BeTrue();
    }

    [Fact]
    public void Write_ToMissingPort_FailsWithAdvice_NotSilently()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var send = () => PrinterPortService.SendRawBytes("LPT987", [0x1B, 0x40], retries: 1);

        send.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("LPT987").And.Contain("Диспетчере устройств").And.Contain("не найден в системе");
    }
}
