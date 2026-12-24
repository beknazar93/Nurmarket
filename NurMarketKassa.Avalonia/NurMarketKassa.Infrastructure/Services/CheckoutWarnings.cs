using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Одно предупреждение сервера из ответа pos/checkout: <c>warnings: [{code, index, ...}]</c>.</summary>
/// 2026-12-19: CarcassId — carcass_id предупреждения carcass_fallback (туша, которую выбрал кассир).
public sealed record CheckoutWarning(string Code, int? Index, string? ProductId, decimal? Price, decimal? PurchasePrice, int? Into, decimal? Expected = null, decimal? Server = null, string? CarcassId = null);

/// <summary>2026-11-05 (сервер ceba67c): ответ pos/checkout может нести <c>warnings</c> — продажа при этом проведена (201/200).
/// lines_merged {index, into} — одинаковые строки сервер сложил в одну; below_cost {index, product_id, price, purchase_price} — позиция из очереди продана ниже закупки;
/// negative_stock — остатка не хватало (досылка из очереди, как и раньше проводится). Разбор терпим к любой форме: нет поля / не массив — пусто.</summary>
public static class CheckoutWarnings
{
    public const string LinesMerged = "lines_merged";
    public const string BelowCost = "below_cost";
    public const string NegativeStock = "negative_stock";
    /// <summary>2026-12-18 (ответ сервера 18.12): досылка из очереди теперь отвечает 201 + warnings[{code:"total_mismatch", expected, server}] вместо отказа.</summary>
    public const string TotalMismatch = "total_mismatch";
    /// <summary>2026-12-19 (ответ Умара 18–19.12, «Учёт мяса по тушам»): warnings[{code:"carcass_fallback", index, carcass_id}] — на выбранной туше не хватило, строка целиком списана по FIFO (количества в предупреждении нет). Продажа проведена.</summary>
    public const string CarcassFallback = "carcass_fallback";
    /// <summary>2026-12-22 (ответ Умара #0010a): warnings[{code:"variant_missing", index}] — офлайн-чек, вариант на сервере не найден/не указан: списано с товара, в строке ответа variant = null.</summary>
    public const string VariantMissing = "variant_missing";

    public static IReadOnlyList<CheckoutWarning> Parse(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("warnings", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<CheckoutWarning>();
        var list = new List<CheckoutWarning>();
        foreach (var w in arr.EnumerateArray())
        {
            string? code = null;
            if (w.ValueKind == JsonValueKind.String)
                code = w.GetString();
            else if (w.ValueKind == JsonValueKind.Object && w.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String)
                code = c.GetString();
            if (string.IsNullOrWhiteSpace(code))
                continue;
            code = code.Trim().ToLowerInvariant();
            if (code == "stock_negative")
                code = NegativeStock; // 2026-11-19 (ответ Умара 19.11, п. 8): сервер шлёт negative_stock; stock_negative — старое имя, принимаем оба
            list.Add(w.ValueKind == JsonValueKind.Object
                ? new CheckoutWarning(code, Int(w, "index"), Str(w, "product_id"), ServerErrorCodes.Number(w, "price"), ServerErrorCodes.Number(w, "purchase_price"), Int(w, "into"), ServerErrorCodes.Number(w, "expected"), ServerErrorCodes.Number(w, "server"), Str(w, "carcass_id"))
                : new CheckoutWarning(code.Trim().ToLowerInvariant(), null, null, null, null, null));
        }
        return list;
    }

    private static int? Int(JsonElement o, string name) =>
        ServerErrorCodes.Number(o, name) is { } n ? (int)n : null;

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null) : null;

    public static bool Has(IReadOnlyList<CheckoutWarning> warnings, string code) => warnings.Any(w => w.Code == code);

    /// <summary>Короткий текст для журнала: «lines_merged(1→0), below_cost(2)».</summary>
    public static string Describe(IReadOnlyList<CheckoutWarning> warnings) =>
        string.Join(", ", warnings.Select(w => w.Code + (w.Index is { } i ? "(" + i + (w.Into is { } into ? "→" + into : "") + (w.CarcassId is { } carcass ? ", туша " + carcass : "") + ")" : "")));

    /// <summary>2026-12-19: текст для кассира по carcass_fallback — «Туша №12: строка 2 списана по FIFO (на туше не хватило)»; до трёх предупреждений через пробел. null — таких предупреждений нет.</summary>
    public static string? CarcassFallbackNote(IReadOnlyList<CheckoutWarning> warnings)
    {
        var rows = warnings.Where(w => w.Code == CarcassFallback).ToList();
        if (rows.Count == 0)
            return null;
        var parts = rows.Take(3).Select(w =>
        {
            var number = ServerCarcasses.NumberOf(w.CarcassId);
            var line = (w.Index ?? 0) + 1;
            return Tr.T(
                // 2026-12-22 (аудит, удобство): вместо «FIFO» — «с других туш по очереди прихода»
                $"Туша №{number}: на туше не хватило — строка {line} списана с других туш по очереди прихода.",
                $"Союш №{number}: союшта жетишпеди — {line}-сап башка союштардан келген кезек боюнча чыгарылды.",
                $"Carcass No. {number}: the carcass had not enough — line {line} was taken from other carcasses in delivery order.",
                $"Karkas no. {number}: karkasta yetmedi — {line}. satır diğer karkaslardan giriş sırasıyla düşüldü.",
                $"Tusha №{number}: tushada yetmadi — {line}-qator boshqa tushalardan kirim navbati bo'yicha chiqarildi.");
        });
        return string.Join(" ", parts) + (rows.Count > 3 ? " …" : "");
    }

    /// <summary>2026-12-23 (выкатка сервера 24.12): продажа ниже закупки больше не отказ 400 price_below_cost, а проведённый чек с warnings[below_cost].
    /// Это НЕ ошибка: чек прошёл, не повторяется и не уходит в «нерешённые» — кассиру мягкая подсказка. null — такого предупреждения нет.</summary>
    public static string? BelowCostToast(IReadOnlyList<CheckoutWarning> warnings)
    {
        var count = warnings.Count(w => w.Code == BelowCost);
        if (count == 0)
            return null;
        return count == 1
            ? Tr.T("Чек проведён. Товар продан ниже закупочной цены — проверьте цену.", "Чек өткөрүлдү. Товар сатып алуу баасынан төмөн сатылды — баасын текшериңиз.",
                "Receipt posted. An item was sold below the purchase price — check the price.", "Fiş işlendi. Ürün alış fiyatının altında satıldı — fiyatı kontrol edin.",
                "Chek o'tkazildi. Tovar xarid narxidan past sotildi — narxni tekshiring.")
            : Tr.T($"Чек проведён. Позиций ниже закупочной цены: {count} — проверьте цены.", $"Чек өткөрүлдү. Сатып алуу баасынан төмөн позициялар: {count} — бааларды текшериңиз.",
                $"Receipt posted. Items below the purchase price: {count} — check the prices.", $"Fiş işlendi. Alış fiyatının altındaki kalem: {count} — fiyatları kontrol edin.",
                $"Chek o'tkazildi. Xarid narxidan past pozitsiyalar: {count} — narxlarni tekshiring.");
    }

    private static string Num(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "?";

    /// <summary>Текст записи «Некорректные чеки»: чек из очереди проведён с предупреждением «ниже закупки».</summary>
    public static string BelowCostNote(IReadOnlyList<CheckoutWarning> warnings, string? saleId)
    {
        var rows = warnings.Where(w => w.Code == BelowCost).ToList();
        var details = string.Join("; ", rows.Take(5).Select(w =>
        {
            var n = (w.Index ?? 0) + 1;
            return Tr.T(
                $"позиция {n}: цена {Num(w.Price)}, закупка {Num(w.PurchasePrice)}",
                $"позиция {n}: баасы {Num(w.Price)}, сатып алуу {Num(w.PurchasePrice)}",
                $"line {n}: price {Num(w.Price)}, cost {Num(w.PurchasePrice)}",
                $"satır {n}: fiyat {Num(w.Price)}, maliyet {Num(w.PurchasePrice)}",
                $"qator {n}: narx {Num(w.Price)}, xarid {Num(w.PurchasePrice)}");
        }));
        var sale = string.IsNullOrWhiteSpace(saleId) ? "" : " " + saleId;
        return Tr.T(
            $"Чек из очереди{sale} проведён с предупреждением сервера: продано ниже закупочной цены ({details}). Продажа записана — проверьте цену.",
            $"Кезектеги чек{sale} сервердин эскертүүсү менен өткөрүлдү: сатып алуу баасынан төмөн сатылды ({details}). Сатуу жазылды — баасын текшериңиз.",
            $"The queued receipt{sale} was posted with a server warning: sold below the purchase price ({details}). The sale is recorded — check the price.",
            $"Kuyruktaki fiş{sale} sunucu uyarısıyla işlendi: alış fiyatının altında satıldı ({details}). Satış kaydedildi — fiyatı kontrol edin.",
            $"Navbatdagi chek{sale} server ogohlantirishi bilan o'tkazildi: xarid narxidan past sotildi ({details}). Sotuv yozildi — narxni tekshiring.");
    }

    /// <summary>Досылка из очереди: ответ сервера с предупреждениями — в журнал; «ниже закупки» — ещё и в «Некорректные чеки» (владелец видит). Сбой записи досылку не ломает.</summary>
    /// <summary>2026-12-18 (аудит 18.12): итог продажи из ответа сервера (<c>total</c> в корне, в <c>sale</c> или <c>data</c>); нет поля — null.</summary>
    public static decimal? ServerTotal(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
            return null;
        if (ServerErrorCodes.Number(response, "total") is { } total)
            return total;
        foreach (var nest in new[] { "sale", "data" })
            if (response.TryGetProperty(nest, out var n) && n.ValueKind == JsonValueKind.Object && ServerErrorCodes.Number(n, "total") is { } inner)
                return inner;
        return null;
    }

    /// <summary>2026-12-18 (аудит 18.12): допуск сверки итога кассы и сервера, сом (как у expected_total сервера).</summary>
    public const decimal TotalTolerance = 0.01m;

    /// <summary>2026-12-18: итог сервера после досылки отличается от суммы, взятой кассой, — текст для журнала; null — совпало или сервер итог не прислал.</summary>
    public static string? TotalDifferenceNote(string entryId, string? saleId, decimal? serverTotal, double sentTotal)
    {
        if (serverTotal is not { } server)
            return null;
        var sent = (decimal)sentTotal;
        if (Math.Abs(server - sent) <= TotalTolerance)
            return null;
        return $"OFFLINE replay: чек {entryId}, продажа {saleId ?? "—"} — итог сервера {server.ToString("0.00", CultureInfo.InvariantCulture)} ≠ итог кассы {sent.ToString("0.00", CultureInfo.InvariantCulture)} "
               + $"(разница {(server - sent).ToString("+0.00;-0.00", CultureInfo.InvariantCulture)}): цена/акция на сайте поменялась, пока чек ждал связи. Чек проведён по ответу сервера; сверьте Z-отчёт смены.";
    }

    /// <summary>2026-12-18 (ответ сервера 18.12): досылка отвечает 201 + warnings[total_mismatch {expected, server}] — цифры сервера важнее нашего локального расчёта (<paramref name="sentTotal"/>); без такого предупреждения — прежняя сверка по <c>total</c>.</summary>
    public static string? ReplayDifferenceNote(string entryId, string? saleId, JsonElement response, double? sentTotal)
    {
        if (Parse(response).FirstOrDefault(w => w.Code == TotalMismatch && w.Expected is not null && w.Server is not null) is { } mismatch)
            return TotalDifferenceNote(entryId, saleId, mismatch.Server, (double)mismatch.Expected!.Value);
        return sentTotal is { } sent ? TotalDifferenceNote(entryId, saleId, ServerTotal(response), sent) : null;
    }

    public static void HandleReplayResponse(string entryId, string? saleId, JsonElement response, double? sentTotal = null)
    {
        // 2026-12-18 (аудит 18.12): досылка идёт без expected_total — отказа 409 нет, но если сервер записал другой итог, чем взяла касса, пишем в журнал (WARNING), чтобы владелец увидел разницу в Z-отчёте.
        if (ReplayDifferenceNote(entryId, saleId, response, sentTotal) is { } difference)
            PosLogger.Log(difference, "WARNING");
        var warnings = Parse(response);
        // 2026-11-19 (ответ Умара 19.11, п. 4): below_cost / negative_stock / stock_negative — пометка «Отправлено, но…» в «Неотправленном» (только показ, ничего не блокируется).
        OutboxSentNotes.Record(entryId, saleId, response);
        if (warnings.Count == 0)
            return;
        PosLogger.Log($"OFFLINE replay: чек {entryId}, продажа {saleId ?? "—"} — предупреждения сервера: {Describe(warnings)}.", "OFFLINE");
        if (!Has(warnings, BelowCost))
            return;
        try
        {
            IrregularReceiptsStore.Append(new IrregularReceiptEntry
            {
                Tag = IrregularReceiptEntry.SoldBelowCost,
                CashierName = PosApp.CurrentUserDisplayName,
                Note = BelowCostNote(warnings, saleId),
                CartJson = "{}",
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"OFFLINE replay: предупреждение «ниже закупки» не записано в «Некорректные чеки»: {ex.Message}", "WARNING");
        }
    }
}
