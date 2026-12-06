#nullable enable
using System.Text;
using System.Text.Json;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Fiscal;

namespace NurMarketKassa.Services;

// 2026-12-04 (владелец подтвердил): при повторной печати из «Истории чеков» выходил только нефискальный «Товарный чек». Теперь у продажи и возврата,
// пробитых в eKassa, можно напечатать копию фискального чека с крупной пометкой «КОПИЯ». Только чтение (два GET): ничего не пробивается, в eKassa
// не отправляется и на сервере не меняется. Реквизиты и суммы — только с сервера; чека нет или сервер не ответил — не печатается ничего.

/// <summary>Копия фискального чека eKassa.</summary>
public static class EkassaReceiptCopy
{
    /// <summary>Знак после <see cref="FiscalServerReceipt.Marker"/>: это копия, а не первая печать.</summary>
    public const string Flag = "\u0001COPY\n";

    /// <summary>Пометка на бумаге (чек eKassa — по-русски).</summary>
    public const string Word = "КОПИЯ";

    /// <summary>Что можно напечатать копией: <paramref name="ReturnId"/> null — чек продажи, иначе фискальный возврат (<paramref name="Fd"/> — его ФД).</summary>
    public sealed record Doc(string? ReturnId, long Fd);

    /// <summary>По карточке продажи <c>pos/sales/{id}/</c>: что пробито в eKassa. Пусто — копировать нечего.</summary>
    public static IReadOnlyList<Doc> Available(JsonElement sale)
    {
        sale = Unwrap(sale);
        var list = new List<Doc>();
        if (sale.ValueKind != JsonValueKind.Object)
            return list;
        var returns = FiscalServerReceipt.ParseReturns(sale).Where(r => IsOk(r.Status)).OrderBy(r => r.Fd).ToList();
        var own = sale.TryGetProperty("ekassa_fiscal", out var ef) && ef.ValueKind == JsonValueKind.Object
                  && ef.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && IsOk(st.GetString());
        // Фискальный возврат бывает только у фискальной продажи.
        if (own || returns.Count > 0 || FiscalRequisites.Parse(sale).Status == FiscalStatus.Accepted)
            list.Add(new Doc(null, 0));
        list.AddRange(returns.Select(r => new Doc(r.Id, r.Fd)));
        return list;
    }

    /// <summary>Берёт чек с сервера и готовит текст копии на печать. Text null — печатать нечего, Problem — что сказать кассиру.</summary>
    public static async Task<(string? Text, string? Problem)> LoadAsync(string saleId, Doc doc, CancellationToken ct = default)
    {
        try
        {
            if (PosApp.SalesApi is not SalesApiService api)
                return (null, NoServerText);
            if (doc.ReturnId is null)
            {
                var answer = await ReceiptAnswerAsync(api, saleId, ct).ConfigureAwait(false);
                return FromSaleAnswer(answer) is { } sale ? (sale, null) : (null, NoReceiptText);
            }

            // Возврат: готовый текст сервера — в карточке продажи (ekassa_fiscal.returns), поля для компактного вида — в ответе receipt/.
            var card = await ServerAnswerWait.ForegroundAsync("pos/sales/get", t => api.PosSaleGetAsync(saleId, t), ct).ConfigureAwait(false);
            var found = FiscalServerReceipt.ParseReturns(card)
                .FirstOrDefault(r => string.Equals(r.Id, doc.ReturnId, StringComparison.OrdinalIgnoreCase));
            if (found.Id is null || !IsOk(found.Status) || string.IsNullOrWhiteSpace(found.Text)
                || found.Text.Contains(FiscalServerReceipt.NotReceived, StringComparison.OrdinalIgnoreCase))
                return (null, NoReceiptText);

            JsonElement fields = default;
            if (ReceiptStyle.IsCompact)
            {
                try
                {
                    fields = await ReceiptAnswerAsync(api, saleId, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    PosLogger.Log($"eKassa: поля фискального чека возврата по продаже {saleId} не получены ({ex.Message}) — копия текстом сервера.", "PRINTER");
                }
            }
            return (AsCopy(EkassaCompactReceipt.Compose(found.Text, fields, found.Id, found.Fd)), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ApiException ex) when (ex.StatusCode == 404)
        {
            PosLogger.Log($"eKassa: копия фискального чека продажи {saleId}: на сервере не найден ({ex.Message}).", "WARNING");
            return (null, NoReceiptText);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: копия фискального чека продажи {saleId} не получена: {ex.Message}", "WARNING");
            return (null, NoServerText + " " + (ex is ServerNotAnsweringException ? ServerOutageMonitor.FriendlyError(ex) : ServerOutageMonitor.UserText(ex)));
        }
    }

    /// <summary>Копия чека продажи из ответа receipt/; null — пробитого чека в ответе нет (обычный текст чека за фискальный не выдаётся).</summary>
    internal static string? FromSaleAnswer(JsonElement answer)
    {
        var text = FiscalServerReceipt.ParseReady(answer, out var status);
        if (text is null)
            return null;
        var root = Unwrap(answer);
        var hasBlock = root.TryGetProperty("ekassa_print", out var block) && block.ValueKind == JsonValueKind.Object;
        return IsOk(status) || (status is null && hasBlock) ? AsCopy(EkassaCompactReceipt.Compose(text, answer)) : null;
    }

    /// <summary>Фискальный текст первой печати → текст копии: пометка внутри компактного вида и знак <see cref="Flag"/> для серверного текста.</summary>
    internal static string AsCopy(string fiscalText)
    {
        var body = fiscalText[FiscalServerReceipt.Marker.Length..];
        if (EkassaCompactReceipt.TrySplit(body, out var compact, out var serverText))
            body = MarkCompact(compact) + EkassaCompactReceipt.FallbackSeparator + serverText;
        return FiscalServerReceipt.Marker + Flag + body;
    }

    /// <summary>Снимает знак копии с фискального текста (после <see cref="FiscalServerReceipt.Marker"/>).</summary>
    internal static bool TryUnflag(ref string body)
    {
        if (!body.StartsWith(Flag, StringComparison.Ordinal))
            return false;
        body = body[Flag.Length..];
        return true;
    }

    /// <summary>Графический режим: копия картинкой. Компактный не строится — текст сервера; своего QR и QR витрины на фискальном чеке нет.</summary>
    internal static byte[] BuildGraphicPayload(string body, GraphicReceiptSettings settings)
    {
        var serverText = body;
        if (EkassaCompactReceipt.TrySplit(body, out var compact, out var fallback))
        {
            if (ReceiptPrintService.TryBuildGraphicFiscal(compact, settings) is { } bytes)
                return bytes;
            serverText = fallback;
        }
        settings.ShowQrCode = false;
        var paper = settings.PaperWidthPixels > 0 ? settings.PaperWidthPixels : ReceiptLayout.RasterWidthPixels;
        return CompactReceiptRaster.BuildGraphicPayload(ServerTextForRaster(serverText, paper), settings, null, null);
    }

    /// <summary>Строки receipt_text дословно для растра, с пометкой сверху и снизу; строка «QR&lt;TAB&gt;ссылка» — QR (не помещается — ссылка текстом).</summary>
    internal static string ServerTextForRaster(string serverText, int paperDots)
    {
        var sb = new StringBuilder(serverText.Length + 64);
        foreach (var raw in serverText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (!raw.StartsWith("QR\t", StringComparison.Ordinal))
            {
                sb.Append(raw).Append('\n');
                continue;
            }
            var url = raw[3..].Trim();
            if (EkassaCompactReceipt.QrFitsUrl(url, paperDots))
                sb.Append(CompactReceipt.RequisiteMark).Append(CompactReceipt.QrLabel).Append('\t').Append(url).Append('\n');
            else
                foreach (var part in url.Chunk(Math.Max(8, ReceiptLayout.CharWidth)))
                    sb.Append(part).Append('\n');
        }
        return MarkCompact(ReceiptLineStyle.LaidOut.ToString() + CompactReceipt.Mark + sb.ToString().TrimEnd('\n') + "\n");
    }

    /// <summary>Крупная «КОПИЯ» первой и последней строкой компактного текста (остальное — как было).</summary>
    private static string MarkCompact(string compact)
    {
        var mark = ReceiptLineStyle.Prefix(true, 3) + ReceiptLineLayout.Center(Word, ReceiptLayout.CharWidth / 2) + "\n";
        return compact[..2] + mark + compact[2..].TrimEnd('\n') + "\n" + mark;
    }

    private static Task<JsonElement> ReceiptAnswerAsync(SalesApiService api, string saleId, CancellationToken ct) =>
        ServerAnswerWait.ForegroundAsync("pos/sales/receipt", t => api.PosFiscalReceiptAsync(saleId, t), ct);

    private static bool IsOk(string? status) => FiscalRequisites.FromEkassaStatus(status) == FiscalStatus.Accepted;

    private static JsonElement Unwrap(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : root;

    private static string NoReceiptText => Tr.T(
        "На сервере нет пробитого фискального чека — копия не напечатана.",
        "Серверде урулган фискалдык чек жок — көчүрмөсү басылган жок.",
        "The server has no issued fiscal receipt — the copy was not printed.",
        "Sunucuda kesilmiş mali fiş yok — kopya yazdırılmadı.",
        "Serverda urilgan fiskal chek yo'q — nusxa chop etilmadi.");

    private static string NoServerText => Tr.T(
        "Не удалось получить фискальный чек с сервера — копия не напечатана.",
        "Фискалдык чекти серверден алуу мүмкүн болгон жок — көчүрмөсү басылган жок.",
        "Could not get the fiscal receipt from the server — the copy was not printed.",
        "Mali fiş sunucudan alınamadı — kopya yazdırılmadı.",
        "Fiskal chekni serverdan olib bo'lmadi — nusxa chop etilmadi.");
}
