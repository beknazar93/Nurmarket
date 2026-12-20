using Rongta.Scales;
using Xunit;

namespace NurMarketKassa.Tests.RongtaScales;

/// <summary>2026-12-19: перенесено из Rongta.Tests (редактор весов Rongta от Умара). Эталоны сняты с программы на Python, которая 19.12.2026 проверена на живых RLS1100C.</summary>
public class RongtaScaleWireTests
{
    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    [Fact]
    public void Hello_matches_live_frame()
    {
        var f = RongtaWire.Hello(new DateTime(2026, 12, 19, 16, 5, 9));
        Assert.Equal(261, f.Length);
        Assert.StartsWith("0e0100000012342612191605090000524f4e4754415f5056322e300000000000", Hex(f));
        Assert.EndsWith("2a04", Hex(f));
    }

    [Fact]
    public void Bye_matches_live_frame()
    {
        var f = RongtaWire.Bye(true);
        Assert.Equal(265, f.Length);
        Assert.StartsWith("0e020000001234000000", Hex(f));
        Assert.EndsWith("5600", Hex(f));
    }

    [Fact]
    public void Read_and_clear_match_live_frames()
    {
        Assert.StartsWith("d21a000500000000", Hex(RongtaWire.V2(RongtaOp.ReadGoods, 5)));
        Assert.EndsWith("f100", Hex(RongtaWire.V2(RongtaOp.ReadGoods, 5)));
        Assert.StartsWith("d2010001000000", Hex(RongtaWire.V2(RongtaOp.ClearGoods, 1)));
        Assert.EndsWith("d400", Hex(RongtaWire.V2(RongtaOp.ClearGoods, 1)));
        Assert.StartsWith("d23000ff0f0000", Hex(RongtaWire.V2(RongtaOp.ReadWeight, 0xFFF)));
    }

    [Fact]
    public void Item_matches_live_record()
    {
        var i = new RongtaItem { Name = "Помидоры", Lf = 10, Code = 10, Price = 120.5m, ShelfLifeDays = 15 };
        Assert.Equal("cfeeece8e4eef0fb202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020202020200000100000000010070001205004210000000f000000000000000000000000000000000000000000000000000000000000000000", Hex(i.ToV2()));
    }

    [Fact]
    public void Label_layout_matches_factory_one()
    {
        // Та же заводская разметка 56x40: поля 0..6 на своих местах.
        var label = new RongtaLabel(448, 320, new byte[320 * RongtaLabel.Stride], new RongtaLabelField[]
        {
            new(RongtaField.Barcode, 0x68, 0xE7, 0), new(RongtaField.Name, 0, 15, 2), new(RongtaField.PricePerKg, 10, 157, 2), new(RongtaField.Weight, 13, 92, 2),
            new(RongtaField.Total, 241, 121, 3), new(RongtaField.BestBefore, 317, 81, 2), new(RongtaField.PackedOn, 175, 81, 2),
        });
        Assert.Equal("06c0014001000000016800e70000006e0100000f00020100010a009d000201d0010d005c0002010101f10079000301a0013d01510002010101af005100020101000000000000010100000000000001010000000000000101000000000000010100000000000001020000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101000000000000010100000000000001010000000000000101", Hex(label.ToBlocks().Meta));
    }

    [Fact]
    public void Bcd_refuses_overflow() => Assert.Throws<ArgumentOutOfRangeException>(() => RongtaWire.PutBcd(new byte[2], 10000));

    [Theory]
    [InlineData("{Wei S=573.0000", 0.375)]
    [InlineData("{Wei S=002.0000", 0.2)]
    public void Weight_is_reversed(string raw, double kg) => Assert.Equal((decimal)kg, RongtaV2Session.ParseWeight(raw).Kg);

    [Fact]
    public void Firmware_command_does_not_exist() => Assert.DoesNotContain((byte)0x0F, Enum.GetValues<RongtaOp>().Select(o => (byte)o));
}
