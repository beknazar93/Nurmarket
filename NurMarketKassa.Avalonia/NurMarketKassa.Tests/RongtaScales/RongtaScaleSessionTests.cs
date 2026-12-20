using System.Net;
using Rongta.Scales;
using Xunit;

namespace NurMarketKassa.Tests.RongtaScales;

/// <summary>2026-12-19: перенесено из Rongta.Tests (редактор весов Rongta от Умара). Тест с настоящими весами (RONGTA_LIVE) НЕ перенесён: касса его не запускает.
/// Методы WriteGoodsAsync и RestoreAsync (они очищают весы) в кассе закрыты (internal), их видят только эти тесты; добавлены проверки безопасных WriteKeysAsync и RestoreSafeAsync.</summary>
public class RongtaScaleSessionTests
{
    private static RongtaItem[] Goods(int n) => Enumerable.Range(1, n).Select(i => new RongtaItem { Name = "Товар " + i, Lf = i, Code = i, Price = i + 0.25m }).ToArray();

    [Fact]
    public async Task Detects_both_generations()
    {
        using var v1 = new RongtaSimulator(RongtaGeneration.V1);
        using var v2 = new RongtaSimulator();
        var a = await RongtaDetector.ProbeAsync(v1.Address);
        var b = await RongtaDetector.ProbeAsync(v2.Address);
        Assert.Equal((RongtaGeneration.V1, "LB1.00"), (a!.Generation, a.Firmware));
        Assert.Equal((RongtaGeneration.V2, "RONGTA_PV2.0"), (b!.Generation, b.Firmware));
        Assert.False(a.Can.HasFlag(RongtaCan.Settings));
        Assert.True(b.Can.HasFlag(RongtaCan.Settings));
    }

    [Fact]
    public async Task Nobody_home_is_null() =>
        Assert.Null(await RongtaDetector.ProbeAsync(new IPEndPoint(IPAddress.Loopback, 9), TimeSpan.FromMilliseconds(100)));

    [Fact]
    public async Task V1_reads_goods()
    {
        using var sim = new RongtaSimulator(RongtaGeneration.V1);
        await using var s = await RongtaV1Session.OpenAsync(sim.Address);
        var g = Assert.Single(await s.ReadGoodsAsync());
        Assert.Equal(("Apple", 5, 99.5m), (g.Name, g.Lf, g.Price));
    }

    [Fact]
    public async Task Goods_and_keys_survive_packet_loss()
    {
        using var sim = new RongtaSimulator { Loss = 0.1 };
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await s.WriteGoodsAsync(Goods(31), new[] { 3, 0, 1 });
        var back = await s.ReadGoodsAsync();
        Assert.Equal(31, back.Count);
        Assert.Equal("Товар 31", back[^1].Name);
        Assert.Equal(new[] { 3, 0, 1 }, (await s.ReadKeysAsync())[..3]);
    }

    [Fact]
    public async Task Bad_list_is_refused_before_clearing()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(4));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await Assert.ThrowsAsync<RongtaException>(() => s.WriteGoodsAsync(new[] { Goods(1)[0], Goods(1)[0] }, Array.Empty<int>()));
        await Assert.ThrowsAsync<RongtaException>(() => s.WriteGoodsAsync(new[] { Goods(1)[0] with { Name = " " } }, Array.Empty<int>()));
        Assert.Equal(4, (await s.ReadGoodsAsync()).Count);
    }

    [Fact]
    public async Task Prices_change_alone()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(80));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await s.WritePricesAsync(Enumerable.Range(1, 50).ToDictionary(i => i, _ => 7.77m));
        var g = await s.ReadGoodsAsync();
        Assert.Equal(50, g.Count(i => i.Price == 7.77m));
        await Assert.ThrowsAsync<RongtaException>(() => s.WritePricesAsync(new Dictionary<int, decimal> { [999] = 1 }));
    }

    [Fact]
    public async Task Settings_only_from_the_list()
    {
        using var sim = new RongtaSimulator();
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        var now = await s.WriteSettingsAsync(new Dictionary<int, int> { [0x26] = 4, [0x6D] = 15 });
        Assert.Equal((4, 15), (now[0x26], now[0x6D]));
        foreach (var (k, v) in new[] { (0x06, 5), (0x12, 1), (0x1B, 1), (0x3C, 1), (0x26, 8), (0x09, 0) })
            await Assert.ThrowsAsync<RongtaException>(() => s.WriteSettingsAsync(new Dictionary<int, int> { [k] = v }));
    }

    [Fact]
    public async Task Label_and_backup_round_trip()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(5));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        var image = new byte[240 * RongtaLabel.Stride];
        new Random(5).NextBytes(image);
        await s.WriteLabelAsync(new RongtaLabel(320, 240, image, new[] { new RongtaLabelField(RongtaField.Name, 0, 4, 2) }));
        var copy = System.Text.Json.JsonSerializer.Deserialize<RongtaBackup>(System.Text.Json.JsonSerializer.Serialize(await s.BackupAsync()))!;
        await s.WriteGoodsAsync(Goods(1), Array.Empty<int>());
        await s.WriteLabelAsync(new RongtaLabel(448, 320, new byte[320 * RongtaLabel.Stride], Array.Empty<RongtaLabelField>()));
        await s.RestoreAsync(copy);
        Assert.Equal(5, (await s.ReadGoodsAsync()).Count);
        var l = (await s.ReadLabelAsync())!;
        Assert.Equal((320, 240), (l.Width, l.Height));
        Assert.Equal(image, l.Image);
    }

    [Fact]
    public async Task Offline_is_a_clear_error()
    {
        var sim = new RongtaSimulator();
        var s = await RongtaV2Session.OpenAsync(sim.Address);
        sim.Dispose();
        await Assert.ThrowsAsync<RongtaOfflineException>(() => s.ReadWeightAsync());
    }

    [Fact]
    public async Task Keys_are_written_without_touching_goods()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(5));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await s.WriteKeysAsync(new[] { 3, 0, 1 });
        Assert.Equal(new[] { 3, 0, 1 }, (await s.ReadKeysAsync())[..3]);
        Assert.Equal(5, (await s.ReadGoodsAsync()).Count);
        // товара нет на весах: кнопку не ставим, прежние остаются
        await Assert.ThrowsAsync<RongtaException>(() => s.WriteKeysAsync(new[] { 99 }));
        Assert.Equal(new[] { 3, 0, 1 }, (await s.ReadKeysAsync())[..3]);
    }

    [Fact]
    public async Task Safe_restore_returns_prices_keys_settings_and_label_but_never_clears_goods()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(5));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await s.WriteKeysAsync(new[] { 2, 4 });
        var image = new byte[240 * RongtaLabel.Stride];
        new Random(7).NextBytes(image);
        await s.WriteLabelAsync(new RongtaLabel(320, 240, image, new[] { new RongtaLabelField(RongtaField.Name, 0, 4, 2) }));
        await s.WriteSettingsAsync(new Dictionary<int, int> { [0x26] = 2 });
        var copy = System.Text.Json.JsonSerializer.Deserialize<RongtaBackup>(System.Text.Json.JsonSerializer.Serialize(await s.BackupAsync()))!;

        // потом на весах всё поменялось, и появился шестой товар, которого в копии нет
        sim.Fill(Goods(6).Select(g => g with { Price = g.Price * 2 }).ToList());
        await s.WriteKeysAsync(new[] { 6, 5 });
        await s.WriteSettingsAsync(new Dictionary<int, int> { [0x26] = 6 });
        await s.WriteLabelAsync(new RongtaLabel(448, 320, new byte[320 * RongtaLabel.Stride], Array.Empty<RongtaLabelField>()));

        await s.RestoreSafeAsync(copy);

        var goods = await s.ReadGoodsAsync();
        Assert.Equal(6, goods.Count); // шестой товар на месте: ничего не стёрто
        Assert.Equal(1.25m, goods.First(g => g.Lf == 1).Price);
        Assert.Equal(5.25m, goods.First(g => g.Lf == 5).Price);
        Assert.Equal(12.5m, goods.First(g => g.Lf == 6).Price); // его цену копия не знает, не трогаем
        Assert.Equal(new[] { 2, 4 }, (await s.ReadKeysAsync())[..2]);
        Assert.Equal(2, (await s.ReadSettingsAsync())[0x26]);
        var label = (await s.ReadLabelAsync())!;
        Assert.Equal((320, 240), (label.Width, label.Height));
    }

    [Fact]
    public async Task Safe_restore_empties_a_key_whose_goods_are_gone()
    {
        using var sim = new RongtaSimulator();
        sim.Fill(Goods(5));
        await using var s = await RongtaV2Session.OpenAsync(sim.Address);
        await s.WriteKeysAsync(new[] { 5, 1 });
        var copy = await s.BackupAsync();
        sim.Fill(Goods(4).Append(Goods(6)[5]).ToList()); // товара с кодом 5 на весах больше нет, вместо него код 6
        await s.RestoreSafeAsync(copy);
        Assert.Equal(new[] { 0, 1 }, (await s.ReadKeysAsync())[..2]);
        Assert.Equal(new[] { 1, 2, 3, 4, 6 }, (await s.ReadGoodsAsync()).Select(g => g.Lf).ToArray());
    }
}
