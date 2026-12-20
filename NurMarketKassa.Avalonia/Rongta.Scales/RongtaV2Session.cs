using System.Globalization;
using System.Net;
using System.Text;

namespace Rongta.Scales;

/// <param name="Kg">null: весы ответили не числом.</param>
public readonly record struct RongtaWeight(decimal? Kg, string Raw);

/// <summary>Полная копия весов. Обычный класс, сохраняется в JSON как есть.</summary>
public sealed record RongtaBackup(DateTime Taken, List<byte[]> Goods, List<byte[]> Keys, byte[] Settings, byte[]? LabelMeta, byte[]? LabelBody);

/// <summary>Новые весы (RONGTA_PV2.0). Держите одну открытую сессию: на каждое подключение весы переставляют часы.
/// Каждая запись после себя читает весы и сравнивает. Вернулось без ошибки = на весах точно то, что просили.</summary>
public sealed class RongtaV2Session : IAsyncDisposable
{
    public const int KeyCount = 224;
    private const uint KeysStart = 0x3F8;
    private const int KeyBlocks = 3, KeysPerBlock = 84, KeyBytes = 252;
    private const int RecordsPerBlock = 2, MaxGoods = 4000, PricesPerFrame = 36;

    private readonly RongtaLink _link;

    private RongtaV2Session(RongtaLink link) => _link = link;

    public static async Task<RongtaV2Session> OpenAsync(IPEndPoint address, CancellationToken ct = default)
    {
        var link = new RongtaLink(address);
        try
        {
            var r = await link.ExchangeAsync(RongtaWire.Hello(DateTime.Now), ct: ct).ConfigureAwait(false);
            if (!Encoding.ASCII.GetString(r).Contains(RongtaWire.V2Signature))
                throw new RongtaException("Это весы другого поколения. Сначала узнайте их через RongtaDetector.");
            return new RongtaV2Session(link);
        }
        catch
        {
            link.Dispose();
            throw;
        }
    }

    // ---------- товары ----------

    public async Task<IReadOnlyList<RongtaItem>> ReadGoodsAsync(CancellationToken ct = default) =>
        Items(await ReadGoodsBlocksAsync(ct).ConfigureAwait(false));

    /// <summary>Меняет весь список. Сначала весы очищаются, поэтому обрыв связи оставит их полупустыми: снимите копию до вызова.
    /// 2026-12-19, ЗАПРЕТ ВЛАДЕЛЬЦА «на весах ничего не стирать»: в кассе метод закрыт (internal) — из редактора, окон и любого кода кассы его не вызвать; открыт только тестам
    /// (InternalsVisibleTo). Цены — WritePricesAsync, кнопки — WriteKeysAsync, откат — RestoreSafeAsync.</summary>
    internal async Task WriteGoodsAsync(IReadOnlyList<RongtaItem> items, IReadOnlyList<int> keys, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (items.Count == 0)
            throw new RongtaException("Список товаров пуст. Пустой список на весы не отправляем.");
        if (items.Count > MaxGoods)
            throw new RongtaException($"Слишком много товаров: {items.Count}. Можно {MaxGoods}.");
        if (items.GroupBy(i => i.Lf).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new RongtaException($"Код {twice.Key} стоит у двух товаров.");
        var known = items.Select(i => i.Lf).ToHashSet();
        if (keys.Count > KeyCount || keys.Any(k => k != 0 && !known.Contains(k)))
            throw new RongtaException("На кнопке стоит товар, которого нет в списке.");

        // Всё собираем и проверяем ДО очистки весов.
        var goods = items.Select(i => i.ToV2()).Chunk(RecordsPerBlock).Select(pair =>
        {
            var b = new byte[RongtaWire.BlockLength];
            pair[0].CopyTo(b, 0);
            if (pair.Length > 1)
                pair[1].CopyTo(b, RongtaItem.V2Length);
            else
                b.AsSpan(RongtaItem.V2Length, RongtaItem.V2Length).Fill(0xFF);
            return b;
        }).ToList();
        var keyBlocks = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < keys.Count; i++)
            RongtaWire.PutBcd(keyBlocks[i / KeysPerBlock].AsSpan(i % KeysPerBlock * 3, 3), keys[i]);
        await PutGoodsAsync(goods, keyBlocks, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Только цены: быстро, остальное на весах не трогается.</summary>
    public async Task WritePricesAsync(IReadOnlyDictionary<int, decimal> prices, CancellationToken ct = default)
    {
        if (prices.Any(p => p.Value is < 0 or >= 1_000_000))
            throw new RongtaException("Проверьте цены: есть неправильное число.");
        foreach (var part in prices.Chunk(PricesPerFrame))
        {
            var b = new byte[RongtaWire.BlockLength];
            for (var i = 0; i < part.Length; i++)
            {
                RongtaWire.PutBcd(b.AsSpan(i * 7, 3), part[i].Key);
                RongtaWire.PutBcd(b.AsSpan(i * 7 + 3, 4), RongtaItem.PriceUnits(part[i].Value));
            }
            await WriteAsync(RongtaOp.WritePrices, 0, b, ct).ConfigureAwait(false);
        }
        var now = (await ReadGoodsAsync(ct).ConfigureAwait(false)).ToDictionary(i => i.Lf, i => i.Price);
        var bad = prices.Where(p => !now.TryGetValue(p.Key, out var v) || v != decimal.Round(p.Value, 2, MidpointRounding.AwayFromZero)).Select(p => p.Key).ToList();
        if (bad.Count > 0)
            throw new RongtaException("Цена не поменялась у кодов: " + string.Join(", ", bad.Take(10)));
    }

    /// <summary>2026-12-19: только кнопки (команда 04), товары на весах не очищаются и не меняются. Каждая кнопка — код LF товара, который уже есть на весах, или 0 (пусто).
    /// После записи читает кнопки и сравнивает: вернулось без ошибки = на весах ровно то, что просили. На настоящих весах отдельно (без записи товаров) не проверено.</summary>
    public async Task WriteKeysAsync(IReadOnlyList<int> keys, CancellationToken ct = default)
    {
        if (keys.Count > KeyCount)
            throw new RongtaException($"Кнопок на весах {KeyCount}, а передано {keys.Count}.");
        var known = (await ReadGoodsAsync(ct).ConfigureAwait(false)).Select(i => i.Lf).ToHashSet();
        if (keys.Any(k => k != 0 && !known.Contains(k)))
            throw new RongtaException("На кнопке стоит товар, которого нет на весах.");
        var blocks = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < keys.Count; i++)
            RongtaWire.PutBcd(blocks[i / KeysPerBlock].AsSpan(i % KeysPerBlock * 3, 3), keys[i]);
        await PutKeysAsync(blocks, ct).ConfigureAwait(false);
    }

    private async Task PutKeysAsync(IReadOnlyList<byte[]> blocks, CancellationToken ct)
    {
        for (var i = 0; i < blocks.Count; i++)
            await WriteAsync(RongtaOp.WriteKeys, KeysStart + (uint)i, blocks[i], ct).ConfigureAwait(false);
        var got = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        if (blocks.Where((k, i) => !k.AsSpan(0, KeyBytes).SequenceEqual(got[i].AsSpan(0, KeyBytes))).Any())
            throw new RongtaException("Кнопки записались с ошибкой. Отправьте ещё раз.");
    }

    /// <summary>Коды LF на кнопках, 0 = пусто.</summary>
    public async Task<int[]> ReadKeysAsync(CancellationToken ct = default)
    {
        var b = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        return Enumerable.Range(0, KeyCount).Select(i => (int)(RongtaWire.GetBcd(b[i / KeysPerBlock].AsSpan(i % KeysPerBlock * 3, 3)) ?? 0)).ToArray();
    }

    // ---------- вес ----------

    public async Task<RongtaWeight> ReadWeightAsync(CancellationToken ct = default)
    {
        var r = await ReadAsync(RongtaOp.ReadWeight, 0xFFF, ct).ConfigureAwait(false);
        return ParseWeight(Encoding.ASCII.GetString(r).Split('}')[0]);
    }

    /// <summary>Весы шлют число задом наперёд: «{Wei S=573.0000» это 0000.375.</summary>
    internal static RongtaWeight ParseWeight(string raw)
    {
        var s = new string(raw.Split('=')[^1].Reverse().ToArray()).Trim();
        return new RongtaWeight(decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null, raw);
    }

    // ---------- настройки ----------

    public Task<byte[]> ReadSettingsAsync(CancellationToken ct = default) => ReadAsync(RongtaOp.ReadSettings, 0, ct);

    /// <param name="changes">Смещение → значение. Разрешены только настройки из <see cref="RongtaSettings.All"/>.</param>
    public async Task<byte[]> WriteSettingsAsync(IReadOnlyDictionary<int, int> changes, CancellationToken ct = default)
    {
        foreach (var (offset, value) in changes)
            if (RongtaSettings.All.FirstOrDefault(s => s.Offset == offset) is not { } known || !known.Allows(value))
                throw new RongtaException($"Настройку 0x{offset:X2} = {value} записать нельзя.");
        var body = await ReadSettingsAsync(ct).ConfigureAwait(false);
        foreach (var (offset, value) in changes)
            body[offset] = (byte)value;
        return await PutSettingsAsync(body, ct).ConfigureAwait(false);
    }

    // ---------- этикетка ----------

    /// <param name="slot">0 = этикетка D0 (её печатают обычные товары), 1 = D1.</param>
    public async Task<RongtaLabel?> ReadLabelAsync(int slot = 0, CancellationToken ct = default) =>
        await ReadLabelBlocksAsync(slot, ct).ConfigureAwait(false) is { } b ? RongtaLabel.FromBlocks(b.Meta, b.Body) : null;

    public Task WriteLabelAsync(RongtaLabel label, int slot = 0, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (meta, body) = label.ToBlocks();
        meta[0] += (byte)slot;
        return PutLabelAsync(slot, meta, body, progress, ct);
    }

    // ---------- копии ----------

    public async Task<RongtaBackup> BackupAsync(CancellationToken ct = default)
    {
        var goods = await ReadGoodsBlocksAsync(ct).ConfigureAwait(false);
        var keys = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        var settings = await ReadSettingsAsync(ct).ConfigureAwait(false);
        var label = await ReadLabelBlocksAsync(0, ct).ConfigureAwait(false);
        return new RongtaBackup(DateTime.Now, goods, keys, settings, label?.Meta, label?.Body);
    }

    /// <summary>Возвращает всё, что касса умеет менять, из копии: цены, кнопки, настройки и этикетку. Товары на весах НЕ очищаются, не добавляются и не удаляются:
    /// цена возвращается только у товаров, которые есть и в копии, и на весах; кнопка — только если её товар ещё на весах (иначе кнопка станет пустой).
    /// 2026-12-19: замена полного возврата <see cref="RestoreAsync"/> (он сначала очищает весы и закрыт).</summary>
    public async Task RestoreSafeAsync(RongtaBackup b, CancellationToken ct = default)
    {
        var now = (await ReadGoodsAsync(ct).ConfigureAwait(false)).ToDictionary(i => i.Lf);
        var was = Items(b.Goods);
        var back = was.Where(i => now.TryGetValue(i.Lf, out var n) && n.Price != i.Price).ToDictionary(i => i.Lf, i => i.Price);
        if (back.Count > 0)
            await WritePricesAsync(back, ct).ConfigureAwait(false);
        var keys = b.Keys.Select(k => (byte[])k.Clone()).ToList();
        for (var i = 0; i < KeyCount && i / KeysPerBlock < keys.Count; i++)
            if ((int)(RongtaWire.GetBcd(keys[i / KeysPerBlock].AsSpan(i % KeysPerBlock * 3, 3)) ?? 0) is var lf && lf != 0 && !now.ContainsKey(lf))
                RongtaWire.PutBcd(keys[i / KeysPerBlock].AsSpan(i % KeysPerBlock * 3, 3), 0);
        await PutKeysAsync(keys, ct).ConfigureAwait(false);
        await PutSettingsAsync((byte[])b.Settings.Clone(), ct).ConfigureAwait(false);
        if (b.LabelMeta is { } m && b.LabelBody is { } body)
            await PutLabelAsync(0, m, body, null, ct).ConfigureAwait(false);
    }

    /// <summary>Полный возврат: сначала очищает весы. 2026-12-19: закрыт (internal), в кассе недоступен — запрет владельца «на весах ничего не стирать».</summary>
    internal async Task RestoreAsync(RongtaBackup b, CancellationToken ct = default)
    {
        await PutGoodsAsync(b.Goods, b.Keys, null, ct).ConfigureAwait(false);
        await PutSettingsAsync((byte[])b.Settings.Clone(), ct).ConfigureAwait(false);
        if (b.LabelMeta is { } m && b.LabelBody is { } body)
            await PutLabelAsync(0, m, body, null, ct).ConfigureAwait(false);
    }

    // ---------- внутри ----------

    private async Task PutGoodsAsync(IReadOnlyList<byte[]> goods, IReadOnlyList<byte[]> keys, IProgress<double>? progress, CancellationToken ct)
    {
        var total = goods.Count * 2 + 1.0;
        await WriteAsync(RongtaOp.ClearGoods, 1, default, ct).ConfigureAwait(false);
        await Task.Delay(1000, ct).ConfigureAwait(false);
        for (var i = 0; i < goods.Count; i++)
        {
            await WriteAsync(RongtaOp.WriteGoods, (uint)i, goods[i], ct).ConfigureAwait(false);
            progress?.Report((i + 1) / total);
        }
        for (var i = 0; i < keys.Count; i++)
            await WriteAsync(RongtaOp.WriteKeys, KeysStart + (uint)i, keys[i], ct).ConfigureAwait(false);

        // Весы раскладывают товары в своём порядке, поэтому сверяем по коду LF, а не по месту.
        var want = Records(goods);
        var got = Records(await ReadGoodsBlocksAsync(ct).ConfigureAwait(false));
        var gotKeys = await ReadKeyBlocksAsync(ct).ConfigureAwait(false);
        if (want.Count != got.Count || want.Any(w => !got.TryGetValue(w.Key, out var r) || !r.AsSpan().SequenceEqual(w.Value)))
            throw new RongtaException("Не все товары записались. Отправьте ещё раз или верните копию.");
        if (keys.Where((k, i) => !k.AsSpan(0, KeyBytes).SequenceEqual(gotKeys[i].AsSpan(0, KeyBytes))).Any())
            throw new RongtaException("Кнопки записались с ошибкой. Отправьте ещё раз.");
        progress?.Report(1);
    }

    private static Dictionary<string, byte[]> Records(IEnumerable<byte[]> blocks) =>
        blocks.SelectMany(b => new[] { b[..RongtaItem.V2Length], b[RongtaItem.V2Length..(2 * RongtaItem.V2Length)] })
            .Where(r => r[0] is not (0 or 0xFF)).GroupBy(r => Convert.ToHexString(r, 72, 3)).ToDictionary(g => g.Key, g => g.First());

    private static List<RongtaItem> Items(IEnumerable<byte[]> blocks) =>
        Records(blocks).Values.Select(r => RongtaItem.FromV2(r)).OfType<RongtaItem>().OrderBy(i => i.Lf).ToList();

    private async Task<List<byte[]>> ReadGoodsBlocksAsync(CancellationToken ct)
    {
        var all = new List<byte[]>();
        for (uint n = 0; n < 0x2800; n++)
        {
            var b = await ReadAsync(RongtaOp.ReadGoods, n, ct).ConfigureAwait(false);
            if (b[0] == 0xFF)
                break;
            all.Add(b);
        }
        return all;
    }

    private async Task<List<byte[]>> ReadKeyBlocksAsync(CancellationToken ct)
    {
        var all = new List<byte[]>();
        for (uint i = 0; i < KeyBlocks; i++)
            all.Add(await ReadAsync(RongtaOp.ReadKeys, KeysStart + i, ct).ConfigureAwait(false));
        return all;
    }

    private async Task<byte[]> PutSettingsAsync(byte[] body, CancellationToken ct)
    {
        var t = DateTime.Now;
        int[] clock = { t.Day, t.Month, t.Year % 100, t.Hour, t.Minute };
        for (var i = 0; i < clock.Length; i++)
            RongtaWire.PutBcd(body.AsSpan(i, 1), clock[i]);
        await WriteAsync(RongtaOp.WriteSettings, 0, body, ct).ConfigureAwait(false);
        var now = await ReadSettingsAsync(ct).ConfigureAwait(false);
        for (var i = RongtaSettings.ClockBytes; i < RongtaSettings.Length; i++)
            if (now[i] != body[i])
                throw new RongtaException($"Весы не приняли настройку 0x{i:X2}.");
        return now;
    }

    private async Task<(byte[] Meta, byte[] Body)?> ReadLabelBlocksAsync(int slot, CancellationToken ct)
    {
        var m = await ReadAsync(RongtaOp.ReadLabel, (uint)slot, ct).ConfigureAwait(false);
        if (m[0] == 0xFF)
            return null;
        var n = RongtaLabel.BlockCount(RongtaLabel.HeightOf(m));
        var body = new byte[n * RongtaWire.BlockLength];
        for (var i = 0; i < n; i++)
            (await ReadAsync(RongtaOp.ReadLabelImage, (uint)(slot | i << 8), ct).ConfigureAwait(false)).CopyTo(body, i * RongtaWire.BlockLength);
        return (m, body);
    }

    private async Task PutLabelAsync(int slot, byte[] meta, byte[] body, IProgress<double>? progress, CancellationToken ct)
    {
        await WriteAsync(RongtaOp.WriteLabel, (uint)slot, meta, ct).ConfigureAwait(false);
        var n = body.Length / RongtaWire.BlockLength;
        for (var i = 0; i < n; i++)
        {
            await WriteAsync(RongtaOp.WriteLabelImage, (uint)(slot | i << 8), body.AsMemory(i * RongtaWire.BlockLength, RongtaWire.BlockLength), ct).ConfigureAwait(false);
            progress?.Report((i + 1) / (2.0 * n));
        }
        await Task.Delay(1000, ct).ConfigureAwait(false); // весы пишут в память, сразу отдают старое
        if (await ReadLabelBlocksAsync(slot, ct).ConfigureAwait(false) is not { } now || !now.Meta.AsSpan().SequenceEqual(meta) || !now.Body.AsSpan().SequenceEqual(body))
            throw new RongtaException("Этикетка записалась с ошибкой. Отправьте ещё раз.");
        progress?.Report(1);
    }

    private async Task<byte[]> ReadAsync(RongtaOp op, uint block, CancellationToken ct)
    {
        var frame = RongtaWire.V2(op, block);
        // В ответе весы повторяют команду и номер блока: так отличаем свой ответ от опоздавшего.
        var r = await _link.ExchangeAsync(frame, x => x.Length >= 263 && x.AsSpan(0, 7).SequenceEqual(frame.AsSpan(0, 7)), ct).ConfigureAwait(false);
        if (r.Length >= RongtaWire.V2Length && !RongtaWire.SumOk(r.AsSpan(0, RongtaWire.V2Length)))
            throw new RongtaException("Ответ весов повреждён.");
        return r[7..263];
    }

    private async Task WriteAsync(RongtaOp op, uint block, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        // Подтверждение короткое. Опоздавший ответ на чтение длинный, его пропускаем.
        var r = await _link.ExchangeAsync(RongtaWire.V2(op, block, data.Span), x => x.Length < 259, ct).ConfigureAwait(false);
        if (r.Length == 0 || r[0] != 0x02)
            throw new RongtaException($"Весы отказались выполнить {op}.");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _link.ExchangeAsync(RongtaWire.Bye(true)).ConfigureAwait(false);
        }
        catch (RongtaOfflineException)
        {
            // весы уже выключили
        }
        _link.Dispose();
    }
}
