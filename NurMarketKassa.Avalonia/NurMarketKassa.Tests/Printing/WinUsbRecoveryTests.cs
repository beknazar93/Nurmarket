using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Printing;

/// <summary>2026-12-28 (XP-N160II): канал WinUSB сбрасывается только после неудачной записи, после сброса начало чека не теряется.</summary>
public sealed class WinUsbRecoveryTests
{
    private static readonly byte[] Receipt = [0x1B, 0x40, 0x1C, 0x2E, 0x1B, 0x74, 17, (byte)'A', 0x0A];

    private static (WinUsbPrinterPort.WriteResult Result, List<byte[]> Sent, int Resets) Run(
        bool resetFirst, bool resetOk, params (bool Ok, int Error, bool Partial)[] answers)
    {
        var sent = new List<byte[]>();
        var resets = 0;
        var result = WinUsbPrinterPort.WriteWithRecovery(Receipt, 64, resetFirst,
            buffer =>
            {
                var a = answers[sent.Count];
                sent.Add(buffer);
                return (a.Ok, a.Ok ? (uint)(a.Partial ? 1 : buffer.Length) : 0u, a.Error);
            },
            () => { resets++; return resetOk; });
        return (result, sent, resets);
    }

    [Fact]
    public void Ordinary_send_does_not_reset_and_sends_payload_as_is()
    {
        var (result, sent, resets) = Run(false, true, (true, 0, false));
        result.Sent.Should().BeTrue();
        resets.Should().Be(0);
        sent.Should().ContainSingle().Which.Should().Equal(Receipt);
    }

    [Fact]
    public void Failed_write_resets_and_resends_whole_receipt_after_blank_packet()
    {
        var (result, sent, resets) = Run(false, true, (false, 31, false), (true, 0, false));
        result.Sent.Should().BeTrue();
        result.AfterReset.Should().BeTrue();
        resets.Should().Be(1);
        sent[1].Should().HaveCount(64 + Receipt.Length);
        sent[1].Take(64).Should().OnlyContain(b => b == 0);
        sent[1].Skip(64).Should().Equal(Receipt, "принтер выбрасывает первые 64 байта после сброса — ESC @ и таблица должны остаться");
    }

    [Fact]
    public void Previous_failure_resets_before_sending()
    {
        var (result, sent, resets) = Run(true, true, (true, 0, false));
        result.Sent.Should().BeTrue();
        resets.Should().Be(1);
        sent.Should().ContainSingle().Which.Skip(64).Should().Equal(Receipt);
    }

    [Fact]
    public void Timeout_is_not_retried()
    {
        var (result, sent, resets) = Run(false, true, (false, 121, false));
        result.Sent.Should().BeFalse();
        result.Error.Should().Be(121);
        resets.Should().Be(0);
        sent.Should().ContainSingle();
    }

    [Fact]
    public void Reset_failure_and_partial_write_are_reported()
    {
        Run(false, false, (false, 31, false)).Result.Error.Should().Be(31);
        var partial = Run(false, true, (true, 0, true));
        partial.Result.Sent.Should().BeFalse();
        partial.Sent.Should().ContainSingle();
    }

    [Fact]
    public void Label_padding_ends_with_line_break()
    {
        var tspl = "SIZE 58 mm,40 mm\r\n"u8.ToArray();
        var padded = WinUsbPrinterPort.PadAfterReset(tspl, 64);
        padded[62].Should().Be((byte)'\r');
        padded[63].Should().Be((byte)'\n');
        padded.Skip(64).Should().Equal(tspl);
    }
}
