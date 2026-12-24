using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Как принята оплата долга. Unknown — сервер способ не назвал или назвал такой, который не разделить на наличные и безнал:
/// в наличные такое НЕ записывается.</summary>
public enum DebtPayWay { Cash, NonCash, Unknown }

/// <summary>Откуда цифры: отчёт сервера (все кассы), журнал этой кассы (сервер не ответил) или данных нет.</summary>
public enum DebtRepaySource { Server, TillJournal, None }

/// <param name="Client">Журнал кассы — имя клиента; сервер — название движения денег как есть.</param>
public sealed record DebtRepayRow(DateTime? At, string Client, decimal Amount, DebtPayWay Way, string Method);

/// <summary>06.12.2026 (просьба владельца: «в аналитике оплата долга показать наличными или без наличными оплатили»). Оплаты долгов за период
/// с разделением по способу — для экрана аналитики и выгрузок. Только показ: смену, ящик и выручку этот расчёт не меняет.
///
/// Суммы — отчёт сервера «Финансы» (GET api/main/analytics/finance/ → debt_repayments {total, by_method}), список — движения денег
/// source_kind=debt_repayment (GET api/construction/cashflows/). Сервер не ответил — журнал событий этой кассы с подписью «только эта касса»;
/// в программе владельца журнала оплат нет — тогда «нет данных», а не ноль. Оплаты, ждущие отправки, к суммам сервера не прибавляются
/// (в журнале кассы они уже есть) — дважды не считаются.</summary>
public sealed class DebtRepaymentsReport
{
    public DebtRepaySource Source { get; init; } = DebtRepaySource.None;
    public decimal Cash { get; init; }
    public decimal NonCash { get; init; }
    public decimal Unknown { get; init; }
    public decimal Total => Cash + NonCash + Unknown;

    /// <summary>Сами оплаты, новые сверху; null — список получить не удалось.</summary>
    public IReadOnlyList<DebtRepayRow>? Rows { get; init; }

    /// <summary>Список обрезан пределом страниц сервера.</summary>
    public bool RowsCut { get; init; }

    /// <summary>Оплаты этой кассы за период, ещё не отправленные (или ждущие проверки). При <see cref="DebtRepaySource.Server"/> в суммы не входят,
    /// при <see cref="DebtRepaySource.TillJournal"/> — уже внутри них.</summary>
    public decimal PendingCash { get; init; }
    public decimal PendingNonCash { get; init; }

    public decimal RowsTotal => Rows?.Sum(r => r.Amount) ?? 0m;

    /// <summary>Список сервера не сходится с его же итогом — выдавать его за полный нельзя.</summary>
    public bool ListMismatch => Rows is not null && Math.Abs(RowsTotal - Total) > 0.01m;

    private const int MaxPages = 20;

    public static DebtPayWay WayOf(string? method)
    {
        var key = (method ?? "").Trim().ToLowerInvariant();
        if (key is "cash" or "наличные" or "наличными" or "нал")
            return DebtPayWay.Cash;
        if (key is "transfer" or "card" or "qr" or "elqr" or "noncash" or "non_cash" or "non-cash" or "cashless" or "bank" or "terminal"
                or "mbank" or "optima" or "obank" or "bakai" or "mkassa"
            || key.StartsWith("безнал", StringComparison.Ordinal))
            return DebtPayWay.NonCash;
        return DebtPayWay.Unknown;
    }

    /// <summary>Суммы из ответа analytics/finance; null — блока debt_repayments с итогом в ответе нет. Всё, что по способам не разложилось
    /// (незнакомый способ, разница с итогом), — «способ не указан».</summary>
    public static (decimal Cash, decimal NonCash, decimal Unknown)? ParseTotals(JsonElement finance)
    {
        if (finance.ValueKind != JsonValueKind.Object || !finance.TryGetProperty("debt_repayments", out var debt)
            || debt.ValueKind != JsonValueKind.Object || Dec(debt, "total") is not { } total)
            return null;
        decimal cash = 0m, nonCash = 0m;
        if (debt.TryGetProperty("by_method", out var byMethod) && byMethod.ValueKind == JsonValueKind.Object)
        {
            foreach (var method in byMethod.EnumerateObject())
            {
                var value = Number(method.Value) ?? Dec(method.Value, "total") ?? Dec(method.Value, "amount") ?? 0m;
                switch (WayOf(method.Name))
                {
                    case DebtPayWay.Cash: cash += value; break;
                    case DebtPayWay.NonCash: nonCash += value; break;
                }
            }
        }
        var unknown = total - cash - nonCash;
        return (cash, nonCash, Math.Abs(unknown) < 0.005m ? 0m : unknown);
    }

    /// <summary>Строки списка из движений денег. Вид, тип, статус и дата проверяются ещё раз (сервер может проигнорировать фильтр).</summary>
    public static List<DebtRepayRow> ParseFlows(IEnumerable<JsonElement> rows, DateTime from, DateTime to)
    {
        var result = new List<DebtRepayRow>();
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object
                || !string.Equals(Str(row, "source_kind"), "debt_repayment", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Str(row, "type"), "expense", StringComparison.OrdinalIgnoreCase)
                || Str(row, "status")?.ToLowerInvariant() is "rejected" or "cancelled" or "canceled"
                || !DateTimeOffset.TryParse(Str(row, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                || at.LocalDateTime.Date < from.Date || at.LocalDateTime.Date > to.Date
                || Dec(row, "amount") is not { } amount || amount <= 0m)
                continue;
            var method = Str(row, "payment_method") ?? "";
            result.Add(new DebtRepayRow(at.LocalDateTime, Str(row, "name") ?? "", amount, WayOf(method), method));
        }
        return result;
    }

    /// <summary>Отчёт за дни [from; to]. Не бросает исключений, кроме отмены.</summary>
    public static async Task<DebtRepaymentsReport> LoadAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        if (!OfflineModeHelper.SellLocally && !ServerOutageMonitor.IsOutage
            && NurCrmReportsApi.ClientResolver?.Invoke() is { AccessToken.Length: > 0 } api
            && await FetchServerAsync(api, from.Date, to.Date, ct).ConfigureAwait(false) is { } server)
            return server;
        ct.ThrowIfCancellationRequested();
        return Local(from, to);
    }

    /// <summary>Без сервера: в кассе — журнал этой кассы, в программе владельца оплат в журнале нет — «нет данных».</summary>
    public static DebtRepaymentsReport Local(DateTime from, DateTime to) =>
        AppMode.IsOwner ? new DebtRepaymentsReport() : FromJournal(from, to);

    public static DebtRepaymentsReport FromJournal(DateTime from, DateTime to)
    {
        var events = ShiftEventsStore.ListBetween(
            [ShiftEventsStore.KindDebtPayment, ShiftEventsStore.KindDebtPaymentNonCash],
            from.Date.ToUniversalTime(), to.Date.AddDays(1).ToUniversalTime());
        if (events is null)
            return new DebtRepaymentsReport(); // журнал не прочитан — это не «оплат не было»
        var rows = events
            .Select(e =>
            {
                var nonCash = e.Kind == ShiftEventsStore.KindDebtPaymentNonCash;
                return new DebtRepayRow(e.CreatedAt.ToLocalTime(), (e.Note ?? "").Trim(), Math.Round((decimal)e.Amount, 2, MidpointRounding.AwayFromZero), /* 2026-12-24 (аудит владельца №12, п. 3): копейки «от нуля», как касса */
                    nonCash ? DebtPayWay.NonCash : DebtPayWay.Cash, nonCash ? DebtPaymentSettings.MethodTransfer : DebtPaymentSettings.MethodCash);
            })
            .OrderByDescending(r => r.At)
            .ToList();
        var (pendingCash, pendingNonCash) = Pending(from, to);
        return new DebtRepaymentsReport
        {
            Source = DebtRepaySource.TillJournal,
            Cash = rows.Where(r => r.Way == DebtPayWay.Cash).Sum(r => r.Amount),
            NonCash = rows.Where(r => r.Way == DebtPayWay.NonCash).Sum(r => r.Amount),
            Rows = rows,
            PendingCash = pendingCash,
            PendingNonCash = pendingNonCash,
        };
    }

    private static (decimal Cash, decimal NonCash) Pending(DateTime from, DateTime to)
    {
        try
        {
            var ops = OfflineOperationsStore.LoadAll()
                .Where(o => o.Kind == OfflineOperationEntry.KindDebtPayment && o.Status != OfflineOperationEntry.Synced
                            && o.LastError != OfflineOperationsStore.CanceledMarker
                            && o.CreatedAt.LocalDateTime.Date >= from.Date && o.CreatedAt.LocalDateTime.Date <= to.Date)
                .ToList();
            return (ops.Where(o => WayOf(o.Method) == DebtPayWay.Cash).Sum(o => o.Amount),
                ops.Where(o => WayOf(o.Method) != DebtPayWay.Cash).Sum(o => o.Amount));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Оплаты долгов: очередь неотправленных не прочитана: {ex.Message}", "WARNING");
            return (0m, 0m);
        }
    }

    private static async Task<DebtRepaymentsReport?> FetchServerAsync(NurMarketApiClient api, DateTime from, DateTime to, CancellationToken ct)
    {
        Dictionary<string, string> Query() => new()
        {
            ["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

        (decimal Cash, decimal NonCash, decimal Unknown) totals;
        try
        {
            var query = Query();
            query["operations"] = "0";
            var finance = await api.RequestAsync(HttpMethod.Get, "api/main/analytics/finance/", null, query, ct, TimeSpan.FromSeconds(30))
                .ConfigureAwait(false);
            if (ParseTotals(finance) is not { } parsed)
                return null;
            totals = parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Оплаты долгов: отчёт сервера (analytics/finance) не получен: {ex.Message}", "WARNING");
            return null;
        }

        List<DebtRepayRow>? rows = new();
        var cut = false;
        try
        {
            for (var page = 1; ; page++)
            {
                var query = Query();
                query["source_kind"] = "debt_repayment";
                query["type"] = "income";
                query["page_size"] = "500";
                query["page"] = page.ToString(CultureInfo.InvariantCulture);
                var data = await api.RequestAsync(HttpMethod.Get, "api/construction/cashflows/", null, query, ct, TimeSpan.FromSeconds(30))
                    .ConfigureAwait(false);
                rows.AddRange(ParseFlows(NurMarketApiClient.UnwrapList(data), from, to));
                if (!(data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String))
                    break;
                if (page >= MaxPages)
                {
                    cut = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Оплаты долгов: список (движения денег) не получен: {ex.Message}", "WARNING");
            rows = null;
        }

        var (pendingCash, pendingNonCash) = Pending(from, to);
        return new DebtRepaymentsReport
        {
            Source = DebtRepaySource.Server,
            Cash = totals.Cash,
            NonCash = totals.NonCash,
            Unknown = totals.Unknown,
            Rows = rows?.OrderByDescending(r => r.At).ToList(),
            RowsCut = cut,
            PendingCash = pendingCash,
            PendingNonCash = pendingNonCash,
        };
    }

    // ------------------------------------------------------------------ подписи (экран и выгрузки)

    public static string Title => Tr.T("Оплаты долгов за период", "Мезгилдеги карыз төлөмдөрү", "Debt payments for the period", "Dönemdeki borç ödemeleri", "Davr bo'yicha qarz to'lovlari");
    public static string CashLabel => Tr.T("Наличными", "Накталай", "In cash", "Nakit", "Naqd");
    public static string NonCashLabel => Tr.T("Безналом", "Накталай эмес", "Non-cash", "Nakitsiz", "Naqdsiz");
    public static string UnknownLabel => Tr.T("Способ не указан", "Төлөө ыкмасы көрсөтүлгөн эмес", "Method not specified", "Yöntem belirtilmemiş", "To'lov usuli ko'rsatilmagan");
    public static string TotalLabel => Tr.T("Всего", "Баары", "Total", "Toplam", "Jami");

    public static string NoDataText => Tr.T(
        "Сервер не ответил — сколько долгов оплатили за период, сейчас неизвестно (это не ноль). Нажмите «Обновить» позже.",
        "Сервер жооп берген жок — мезгилде канча карыз төлөнгөнү азыр белгисиз (бул нөл эмес). Кийинчерээк «Жаңыртуу» басыңыз.",
        "The server did not respond — how much debt was paid in the period is unknown right now (this is not zero). Press “Refresh” later.",
        "Sunucu yanıt vermedi — dönemde ne kadar borç ödendiği şu an bilinmiyor (bu sıfır değil). Daha sonra «Yenile»ye basın.",
        "Server javob bermadi — davrda qancha qarz to'langani hozircha noma'lum (bu nol emas). Keyinroq «Yangilash»ni bosing.");

    public string SourceText => Source switch
    {
        DebtRepaySource.Server => Tr.T(
            "Суммы — из отчёта сервера NurCRM «Финансы», а не только этой кассы. Оплата долга — приход денег, а не новая выручка.",
            "Суммалар — NurCRM серверинин «Каржы» отчётунан, ушул кассаныкы гана эмес. Карыз төлөмү — акча кириши, жаңы түшүм эмес.",
            "Totals come from the NurCRM server “Finance” report, not just this till. A debt payment is money received, not new revenue.",
            "Toplamlar NurCRM sunucusunun «Finans» raporundan, yalnızca bu kasanın değil. Borç ödemesi para girişidir, yeni ciro değil.",
            "Summalar NurCRM serverining «Moliya» hisobotidan, faqat shu kassaniki emas. Qarz to'lovi — pul kirimi, yangi tushum emas."),
        DebtRepaySource.TillJournal => Tr.T(
            "Только эта касса: сервер не ответил. Оплаты с других касс, сайта и программы владельца сюда не входят.",
            "Ушул касса гана: сервер жооп берген жок. Башка кассалардын, сайттын жана ээсинин программасынын төлөмдөрү бул жерге кирбейт.",
            "This till only: the server did not respond. Payments from other tills, the website and the owner app are not included.",
            "Yalnızca bu kasa: sunucu yanıt vermedi. Diğer kasalardan, siteden ve sahip programından yapılan ödemeler dahil değil.",
            "Faqat shu kassa: server javob bermadi. Boshqa kassalar, sayt va egasi dasturidagi to'lovlar bu yerga kirmaydi."),
        _ => NoDataText,
    };

    /// <summary>Строка про ждущие отправки оплаты; пусто — таких нет.</summary>
    public string PendingText
    {
        get
        {
            if (PendingCash <= 0m && PendingNonCash <= 0m)
                return "";
            var cash = MoneyText.Som(PendingCash);
            var nonCash = MoneyText.Som(PendingNonCash);
            return Source == DebtRepaySource.Server
                ? Tr.T($"Ждут отправки или проверки на этой кассе: наличными {cash}, безналом {nonCash} — к суммам сервера не прибавлены.",
                    $"Ушул кассада жөнөтүүнү же текшерүүнү күтүп жатат: накталай {cash}, накталай эмес {nonCash} — сервердин суммаларына кошулган эмес.",
                    $"Waiting to be sent or checked on this till: cash {cash}, non-cash {nonCash} — not added to the server totals.",
                    $"Bu kasada gönderilmeyi veya kontrolü bekleyen: nakit {cash}, nakitsiz {nonCash} — sunucu toplamlarına eklenmedi.",
                    $"Shu kassada yuborilishini yoki tekshirilishini kutmoqda: naqd {cash}, naqdsiz {nonCash} — server summalariga qo'shilmagan.")
                : Tr.T($"Из них ещё не отправлены на сервер: наличными {cash}, безналом {nonCash} (уже входят в суммы выше).",
                    $"Алардын ичинен серверге али жөнөтүлбөгөнү: накталай {cash}, накталай эмес {nonCash} (жогорудагы суммаларга кирген).",
                    $"Of these, not yet sent to the server: cash {cash}, non-cash {nonCash} (already included above).",
                    $"Bunlardan sunucuya henüz gönderilmeyen: nakit {cash}, nakitsiz {nonCash} (yukarıdaki toplamlara dahil).",
                    $"Shulardan serverga hali yuborilmagani: naqd {cash}, naqdsiz {nonCash} (yuqoridagi summalarga kiritilgan).");
        }
    }

    /// <summary>Что не так со списком самих оплат; пусто — список полный.</summary>
    public string ListWarning
    {
        get
        {
            if (Source != DebtRepaySource.Server)
                return "";
            if (Rows is null)
                return Tr.T("Список самих оплат сервер не отдал — показаны только суммы.", "Төлөмдөрдүн тизмесин сервер берген жок — суммалар гана көрсөтүлдү.",
                    "The server did not return the list of payments — only totals are shown.", "Sunucu ödeme listesini vermedi — yalnızca toplamlar gösteriliyor.",
                    "Server to'lovlar ro'yxatini bermadi — faqat summalar ko'rsatildi.");
            if (!ListMismatch && !RowsCut)
                return "";
            var list = MoneyText.Som(RowsTotal);
            var total = MoneyText.Som(Total);
            return Tr.T($"Список неполный или расходится с итогом: в списке {list}, в отчёте сервера {total}.",
                $"Тизме толук эмес же жыйынтык менен дал келбейт: тизмеде {list}, сервердин отчётунда {total}.",
                $"The list is incomplete or differs from the total: {list} in the list, {total} in the server report.",
                $"Liste eksik veya toplamla uyuşmuyor: listede {list}, sunucu raporunda {total}.",
                $"Ro'yxat to'liq emas yoki jami bilan mos emas: ro'yxatda {list}, server hisobotida {total}.");
        }
    }

    /// <summary>Строки выгрузки Excel/Word: наличные и безнал отдельно. Value == null — данных нет.</summary>
    public IReadOnlyList<(string Label, decimal? Value)> ExportLines()
    {
        var debts = Tr.T("Оплата долгов", "Карыздарды төлөө", "Debt payments", "Borç ödemeleri", "Qarz to'lovlari");
        if (Source == DebtRepaySource.None)
            return [(debts + " — " + Tr.T("нет данных, сервер не ответил", "маалымат жок, сервер жооп берген жок", "no data, the server did not respond",
                "veri yok, sunucu yanıt vermedi", "ma'lumot yo'q, server javob bermadi"), null)];
        var tail = Source == DebtRepaySource.TillJournal
            ? " (" + Tr.T("только эта касса", "ушул касса гана", "this till only", "yalnızca bu kasa", "faqat shu kassa") + ")"
            : "";
        var lines = new List<(string, decimal?)>
        {
            (debts + " — " + CashLabel.ToLowerInvariant() + tail, Cash),
            (debts + " — " + NonCashLabel.ToLowerInvariant() + tail, NonCash),
        };
        if (Unknown != 0m)
            lines.Add((debts + " — " + UnknownLabel.ToLowerInvariant() + tail, Unknown));
        lines.Add((debts + " — " + TotalLabel.ToLowerInvariant() + tail, Total));
        if (Source == DebtRepaySource.Server && (PendingCash > 0m || PendingNonCash > 0m))
        {
            var waiting = Tr.T("Ждут отправки с этой кассы, не входят", "Ушул кассадан жөнөтүүнү күтөт, кирбейт", "Waiting to be sent from this till, not included",
                "Bu kasadan gönderilmeyi bekliyor, dahil değil", "Shu kassadan yuborilishini kutmoqda, kirmaydi");
            lines.Add((waiting + " — " + CashLabel.ToLowerInvariant(), PendingCash));
            lines.Add((waiting + " — " + NonCashLabel.ToLowerInvariant(), PendingNonCash));
        }
        return lines;
    }

    // ------------------------------------------------------------------ разбор JSON

    private static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static decimal? Dec(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? Number(v) : null;

    private static decimal? Number(JsonElement v)
    {
        var text = v.ValueKind switch
        {
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.String => v.GetString(),
            _ => null,
        };
        return decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
