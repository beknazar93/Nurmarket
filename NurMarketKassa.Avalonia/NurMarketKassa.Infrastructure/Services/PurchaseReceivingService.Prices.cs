using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    /// <summary>2026-10-30: строки прихода — по одной (degree ≤ 1, как раньше) или по несколько сразу. Строки с одним ключом (штрихкод / товар) идут друг за другом:
    /// остаток пишется абсолютным числом «прочитанное + принятое», две такие записи параллельно потеряли бы одну прибавку. Пока сервер просит паузу (429) — ждём её.</summary>
    private static async Task ForEachLineAsync(IReadOnlyList<ReceivingLineVm> items, int degree, Func<ReceivingLineVm, string> key, CancellationToken ct, Func<ReceivingLineVm, Task> body)
    {
        if (degree <= 1 || items.Count <= 1)
        {
            foreach (var item in items)
                await body(item).ConfigureAwait(false);
            return;
        }
        var groups = items.GroupBy(key, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        await Parallel.ForEachAsync(groups, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = ct }, async (group, token) =>
        {
            foreach (var item in group)
            {
                var block = ApiThrottle.RemainingBlock;
                if (block > TimeSpan.Zero)
                    await Task.Delay(block, token).ConfigureAwait(false);
                await body(item).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>2026-10-22 (закупки как в вебе): цены продажи товаров на сервере (GET товара, до 4 запросов сразу). Не прочитанные —
    /// не в словаре (проверки после прихода для них не будет, только журнал).</summary>
    private async Task<Dictionary<string, double>> ReadSalePricesAsync(IEnumerable<string> productIds, CancellationToken ct)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = productIds.Distinct(StringComparer.OrdinalIgnoreCase).Select(async id =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (await Api.ProductsDetailAsync(id, ct).ConfigureAwait(false) is { ValueKind: JsonValueKind.Object } c && c.TryGetProperty("price", out _))
                    lock (result)
                        result[id] = Num(c, "price");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Приход: цена продажи товара {id} до прихода не прочитана: {ex.Message}", "WARNING");
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result;
    }

    /// <summary>2026-10-22 (закупки как в вебе): после прихода от поставщика — цена продажи каждого принятого товара на сервере
    /// (GET товара, до 4 запросов сразу). Отличается от нужной (поправленной в приёмке или прежней) — сервер пересчитал её сам
    /// (наценка от новой цены закупки): PATCH нужной цены и запись в журнал. Не прочитать — предупреждение (приход уже проведён).</summary>
    public async Task<int> RestoreSalePricesAsync(IReadOnlyList<(ReceivingLineVm Line, double Target)> targets, List<string>? errors, CancellationToken ct = default,
        IReadOnlySet<ReceivingLineVm>? priceBeforeTargets = null, bool announce = false)
    {
        var restored = 0;
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = targets.Where(x => !string.IsNullOrWhiteSpace(x.Line.ProductId) && x.Target > 0).Select(async x =>
        {
            var line = x.Line;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var current = await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false);
                if (current is not { } c || c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("price", out _))
                    return;
                var serverPrice = Num(c, "price");
                if (Math.Abs(serverPrice - x.Target) <= 0.004)
                    return;
                // 2026-10-27 (ревью Ск-7): цель — цена «до прихода», а не выбор кассира. Возвращаем её, только если цену мог пересчитать сам сервер (закупка реально изменилась,
                // цена сдвинулась в ту же сторону). Закупка не менялась или цена пошла в другую сторону — её поменяли на сайте/в программе владельца за время приёма: не затираем.
                if (priceBeforeTargets is not null && priceBeforeTargets.Contains(line) && !ServerCouldHaveRecalculated(line, x.Target, serverPrice))
                {
                    PosLogger.Log($"PRICE_SYNC: у товара {line.ProductId} цена на сервере {serverPrice:0.##} отличается от «до прихода» {x.Target:0.##}, но не из-за новой закупки ({line.OriginalPurchasePrice:0.##} → {line.PurchasePrice:0.##}) — цену не возвращаем.", "PRICE_SYNC");
                    return;
                }
                // 2026-11-07: вместе с ценой уходит и наценка ({price, markup_percent}, как карточка товара) — иначе на сервере оставались пересчитанные «20 %» от прошлой наценки.
                var restoreFields = new Dictionary<string, object?> { ["price"] = x.Target };
                if (ReceivingPricing.MarkupPercent(line.CardCost, x.Target) is { } restoreMarkup)
                    restoreFields["markup_percent"] = restoreMarkup;
                line.ApplyAllows(restoreFields); // 2026-12-05
                var restoreResponse = await Api.PatchProductFieldsAsync(line.ProductId!, restoreFields, ct).ConfigureAwait(false);
                Interlocked.Increment(ref restored);
                PosLogger.Log($"Приход: у товара {line.ProductId} цена продажи после прихода {serverPrice:0.##} вместо {x.Target:0.##} (сервер пересчитал от цены закупки {line.PurchasePrice:0.##}) — возвращена {x.Target:0.##}.", "STOCK");
                // 2026-11-07: владельцу — «Сервер изменил цену продажи с 60 на 48 — исправлено / не удалось» (ответ PATCH сверяется с целью).
                if (announce && errors is not null)
                {
                    var after = CardPrice(restoreResponse) ?? x.Target;
                    var to = x.Target.ToString("0.##");
                    var from = serverPrice.ToString("0.##");
                    var done = Math.Abs(after - x.Target) <= 0.004;
                    lock (gate)
                        errors.Add(done
                            ? Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from} — исправлено, цена {to}.",
                                $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү — оңдолду, баасы {to}.",
                                $"{line.ProductName}: the server changed the selling price from {to} to {from} — fixed, the price is {to}.",
                                $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi — düzeltildi, fiyat {to}.",
                                $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi — to'g'rilandi, narx {to}.")
                            : Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from}, вернуть не удалось (сейчас {after:0.##}) — поправьте цену в карточке товара.",
                                $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү, кайтаруу мүмкүн болгон жок (азыр {after:0.##}) — баасын товар карточкасынан оңдоңуз.",
                                $"{line.ProductName}: the server changed the selling price from {to} to {from} and it could not be restored (now {after:0.##}) — fix the price in the product card.",
                                $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi ve geri alınamadı (şu an {after:0.##}) — fiyatı ürün kartında düzeltin.",
                                $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi, qaytarib bo'lmadi (hozir {after:0.##}) — narxni mahsulot kartasida to'g'rilang."));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                PosLogger.Log($"Приход: цена продажи товара {line.ProductId} после прихода не проверена: {ex.Message}", "WARNING");
                lock (gate)
                    errors?.Add(Tr.T($"{line.ProductName}: принят; проверьте цену продажи в карточке — сервер мог пересчитать её от цены закупки ({ex.Message}).",
                        $"{line.ProductName}: кабыл алынды; карточкадан сатуу баасын текшериңиз — сервер аны сатып алуу баасынан кайра эсептеши мүмкүн ({ex.Message}).",
                        $"{line.ProductName}: received; check the selling price in the card — the server may have recalculated it from the purchase price ({ex.Message}).",
                        $"{line.ProductName}: kabul edildi; karttaki satış fiyatını kontrol edin — sunucu onu alış fiyatından yeniden hesaplamış olabilir ({ex.Message}).",
                        $"{line.ProductName}: qabul qilindi; kartadagi sotuv narxini tekshiring — server uni xarid narxidan qayta hisoblagan bo'lishi mumkin ({ex.Message})."));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return restored;
    }

    /// <summary>2026-10-27 (Ск-7): цена на сервере после прихода отличается от «до прихода» — могла ли её пересчитать сам сервер от новой закупки: закупка реально изменилась
    /// и цена сдвинулась в ту же сторону. Иначе цену поменял кто-то другой.</summary>
    public static bool ServerCouldHaveRecalculated(ReceivingLineVm line, double priceBefore, double serverPrice)
    {
        var purchaseDelta = line.PurchasePrice - line.OriginalPurchasePrice;
        if (Math.Abs(purchaseDelta) <= 0.004)
            return false;
        var priceDelta = serverPrice - priceBefore;
        return purchaseDelta > 0 ? priceDelta > 0 : priceDelta < 0;
    }

    // ------------------------------------------------------------------ 2026-10-24 (Б0): «Обновить цены продажи» (расчёт — ReceivingPricing)

    /// <summary>Сколько строк может поправить «Обновить цены продажи (N)»: закупка подорожала, цену продажи не трогали.</summary>
    public static int CountRaisableSalePrices(IEnumerable<ReceivingLineVm> lines) => ReceivingPricing.CountRaisable(lines);

    /// <summary>Превью кнопки «Обновить цены продажи»: закупка было → стало, продажа было → станет, наценка. Ничего не меняет, на сервер не ходит.</summary>
    public static List<SalePriceUpdateRow> PreviewSalePriceUpdate(IEnumerable<ReceivingLineVm> lines, SalePriceRaiseMode mode) =>
        ReceivingPricing.PreviewRaise(lines, mode);

    /// <summary>«Применить к N строкам»: новая цена продажи — в строки приёмки (на сервер уходит только при PostAsync, вместе с markup_percent).</summary>
    public static int ApplySalePriceUpdate(IEnumerable<SalePriceUpdateRow> rows) => ReceivingPricing.ApplyRaise(rows);

    /// <summary>Перед «Провести»: товары, у которых цена продажи изменится («Цена продажи изменится у K товаров»).</summary>
    public static List<ReceivingLineVm> SalePriceChanges(IEnumerable<ReceivingLineVm> lines) => ReceivingPricing.SalePriceChanges(lines);

    /// <summary>Название и единица, поправленные в приёмке у товара со склада, — в карточку.</summary>
    private static void AddNameAndUnit(ReceivingLineVm line, Dictionary<string, object?> fields)
    {
        if (!line.NameOrUnitChanged)
            return;
        if (!string.IsNullOrWhiteSpace(line.ProductName))
            fields["name"] = line.ProductName.Trim();
        fields["unit"] = line.Unit;
    }

    // ------------------------------------------------------------------ история закупок

    /// <summary>2026-11-07: закупка строки изменилась против карточки — только в этом случае сервер (Н-04) мог пересчитать цену продажи сам.</summary>
    private static bool PurchaseDiffers(ReceivingLineVm l) => !l.IsNew && Math.Abs(l.PurchasePrice - l.OriginalPurchasePrice) > 0.00005;

    /// <summary>2026-11-07: цена продажи из ответа сервера (товар верхнего уровня или вложенный product/data); null — в ответе цены нет.</summary>
    private static double? CardPrice(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
            return null;
        if (response.TryGetProperty("price", out var direct) && JsonNumericReader.TryToDouble(direct, out var d))
            return d;
        foreach (var key in new[] { "product", "data" })
            if (response.TryGetProperty(key, out var nested) && nested.ValueKind == JsonValueKind.Object
                && nested.TryGetProperty("price", out var inner) && JsonNumericReader.TryToDouble(inner, out var d2))
                return d2;
        return null;
    }

    /// <summary>2026-11-07, жалоба владельца «закупка 40, продажа 60, после сохранения программа ставит 20 % и показывает 48»: сверка цены продажи с ответом сервера.
    /// Сервер ответил ценой, отличной от введённой (<paramref name="target"/>) — второй запрос {price, markup_percent} возвращает введённую цену и наценку, ответ сверяется ещё раз;
    /// в итог приёмки пишется «Сервер изменил цену продажи с 60 на 48 — исправлено / не удалось». В ответе цены нет — null (сверит последующая проверка).
    /// true — цена на сервере равна введённой. Исключений не бросает (приход / остаток к этому моменту уже записаны), кроме отмены.</summary>
    private async Task<bool?> EnsureSalePriceAsync(ReceivingLineVm line, double target, double costBase, JsonElement response, List<string> errors, CancellationToken ct)
    {
        if (target <= 0 || CardPrice(response) is not { } got)
            return null;
        if (Math.Abs(got - target) <= 0.004)
            return true;
        var fields = new Dictionary<string, object?> { ["price"] = target };
        if (ReceivingPricing.MarkupPercent(costBase, target) is { } markup)
            fields["markup_percent"] = markup;
        line.ApplyAllows(fields); // 2026-12-05
        double? after = null;
        string? failure = null;
        try
        {
            ServerPriceContract.Observe(response);
            var patched = await Api.PatchProductFieldsAsync(line.ProductId!, fields, ct).ConfigureAwait(false);
            after = CardPrice(patched);
            if (after is null && await Api.ProductsDetailAsync(line.ProductId!, ct).ConfigureAwait(false) is { ValueKind: JsonValueKind.Object } card)
                after = CardPrice(card);
        }
        catch (Exception ex)
        {
            failure = ex.Message; // отмена тоже: приход/товар уже записаны, остальное доделают следующие шаги
        }
        var fixedNow = after is { } a && Math.Abs(a - target) <= 0.004;
        PosLogger.Log($"PRICE_SYNC: у товара {line.ProductId} после приёма цена продажи {got:0.##} вместо введённой {target:0.##} (сервер пересчитал по своей наценке) — "
                      + (fixedNow ? "возвращена введённая." : $"вернуть не удалось ({failure ?? (after is { } z ? z.ToString("0.##") : "нет ответа")}).") , "PRICE_SYNC");
        var from = got.ToString("0.##");
        var to = target.ToString("0.##");
        var shown = (after ?? got).ToString("0.##");
        lock (errors)
            errors.Add(fixedNow
                ? Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from} — исправлено, цена {to}.",
                    $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү — оңдолду, баасы {to}.",
                    $"{line.ProductName}: the server changed the selling price from {to} to {from} — fixed, the price is {to}.",
                    $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi — düzeltildi, fiyat {to}.",
                    $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi — to'g'rilandi, narx {to}.")
                : Tr.T($"{line.ProductName}: сервер изменил цену продажи с {to} на {from}, вернуть не удалось (сейчас {shown}) — поправьте цену в карточке товара.",
                    $"{line.ProductName}: сервер сатуу баасын {to} дан {from} га өзгөрттү, кайтаруу мүмкүн болгон жок (азыр {shown}) — баасын товар карточкасынан оңдоңуз.",
                    $"{line.ProductName}: the server changed the selling price from {to} to {from} and it could not be restored (now {shown}) — fix the price in the product card.",
                    $"{line.ProductName}: sunucu satış fiyatını {to} değerinden {from} değerine değiştirdi ve geri alınamadı (şu an {shown}) — fiyatı ürün kartında düzeltin.",
                    $"{line.ProductName}: server sotuv narxini {to} dan {from} ga o'zgartirdi, qaytarib bo'lmadi (hozir {shown}) — narxni mahsulot kartasida to'g'rilang."));
        return fixedNow;
    }

    // ------------------------------------------------------------------ JSON
}
