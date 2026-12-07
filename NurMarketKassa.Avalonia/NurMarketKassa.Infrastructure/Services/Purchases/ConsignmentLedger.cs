using System.Globalization;
using System.Text.Json.Serialization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-06 (ТЗ «склад лучше UMAG», волна 5): консигнация — товар от поставщика «на реализацию». 2026-12-07: у прихода появился признак consignment (читаем и его); метка в комментарии остаётся для старых касс и сайта:
//   • приход помечается в комментарии прихода — «[Консигнация]» (его видно на всех кассах и на сайте), долг при приёмке НЕ записывается (метка, не долг);
//   • в журнале закупок этого ПК (PurchasesStore.Consignments) для каждого такого прихода лежит ConsignmentDoc: что и по какой цене получено, какие начисления долга
//     за проданное (метка consign:<приход>-<n>) и какие возвраты непроданного уже сделаны — этим защищается от задвоения при повторе и обрыве.
// Здесь — только чистые правила (без сети и экрана): метка, модели журнала, расчёт «продано из этого прихода» по FIFO, суммы «к начислению» и «непроданное».

/// <summary>Правила консигнации: метка в комментарии прихода, метка долга за проданное, срок долга.</summary>
public static class ConsignmentRules
{
    /// <summary>Метка в комментарии прихода: по ней приход узнают все кассы и сайт.</summary>
    public const string Marker = "[Консигнация]";

    /// <summary>Срок оплаты долга за проданное (дней от дня начисления) — как «1 месяц» сайта.</summary>
    public const int DebtDays = 30;

    /// <summary>Допуск при сравнении количеств (3 знака после запятой — как у сервера).</summary>
    public const double Eps = 0.0005;

    public static bool HasMarker(string? comment) => !string.IsNullOrEmpty(comment) && comment.Contains(Marker, StringComparison.OrdinalIgnoreCase);

    /// <summary>Комментарий кассира с меткой впереди: «[Консигнация] привезли до пятницы». Пустой комментарий — одна метка.</summary>
    public static string WithMarker(string? userComment) => string.IsNullOrWhiteSpace(userComment) ? Marker : Marker + " " + userComment.Trim();

    /// <summary>Метка сделки-долга за проданное: «consign:&lt;id прихода&gt;-&lt;n&gt;» — по ней SupplierDebtRecorder находит свой долг при повторе и не создаёт второй.</summary>
    public static string DebtMarker(string receiptId, int n) => "consign:" + receiptId.Trim() + "-" + n.ToString(CultureInfo.InvariantCulture);

    /// <summary>Читаемый номер начисления «КН-&lt;приход&gt;-&lt;n&gt;» (для экрана и журнала).</summary>
    public static string ChargeNumber(string receiptNumber, int n) => "КН-" + receiptNumber + "-" + n.ToString(CultureInfo.InvariantCulture);

    /// <summary>Приход на реализации: признак consignment или метка в комментарии на сервере, или подпись «consignment» в журнале этого ПК.</summary>
    public static bool IsConsignment(SupplierReceipt r, PurchaseReceiptNote? note) => note?.PayKind == "consignment" || r.Consignment || HasMarker(r.Comment);

    public static double R3(double v) => Math.Round(v, 3, MidpointRounding.AwayFromZero);

    /// <summary>2026-12-07 (аудит 07.12, дыра №4): штук в упаковке по товару — из каталога кассы (поштучная продажа из упаковки, как в приёмке); 0 — штучный или неизвестно.
    /// Подменяется только в тестах.</summary>
    public static Func<string, double> PackSizeResolver { get; set; } = FromCatalog;

    public static double PackSizeOf(string productId)
    {
        try { return PackSizeResolver(productId) is > 1 and var size && size < 1e9 ? size : 0; }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) { return 0; }
    }

    private static double FromCatalog(string productId) =>
        string.IsNullOrWhiteSpace(productId) ? 0
        : CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase))?.PieceOption is { QuantityInPackage: > 0 } option ? option.QuantityInPackage : 0;

    /// <summary>2026-12-06 (ревью денег, п. 1): допуск по деньгам — копейка округления между частями одного начисления.</summary>
    public const double MoneyEps = 0.011;

    /// <summary>2026-12-06 (ревью денег, п. 1): начисления долга за проданное из прихода <paramref name="receiptId"/>, которые УЖЕ лежат на сервере: сделки-долги поставщика
    /// с меткой «consign:&lt;приход&gt;-&lt;n&gt;» (метка целиком, «consign:A-1» не часть «consign:A-10»). Это единственный источник «уже начислено» — журнал этого ПК
    /// другой кассы не знает.</summary>
    public static List<ConsignmentServerCharge> ServerCharges(IEnumerable<SupplierDeal> deals, string receiptId)
    {
        var result = new List<ConsignmentServerCharge>();
        if (string.IsNullOrWhiteSpace(receiptId))
            return result;
        var rx = new System.Text.RegularExpressions.Regex(@"(?<![\w:-])consign:" + System.Text.RegularExpressions.Regex.Escape(receiptId.Trim()) + @"-(\d+)(?![\w-])",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        foreach (var d in deals.Where(d => d.IsDebt))
        {
            var m = rx.Match(d.Note + " " + d.Title);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                result.Add(new ConsignmentServerCharge(n, Math.Round(d.Amount, 2, MidpointRounding.AwayFromZero), d.Id));
        }
        return result;
    }

    /// <summary>Номер следующего начисления: больше и номеров журнала этого ПК (метка не повторяется — иначе журнал долгов скажет «уже записан»), и номеров на сервере (другая касса),
    /// и номеров в журнале записи долгов (<paramref name="queued"/>): при потере purchases.json там остаются строки «consign:X-n» — номер не должен повторяться (2026-12-06, второе ревью, п. 4).</summary>
    public static int NextChargeNumber(ConsignmentDoc doc, IReadOnlyList<ConsignmentServerCharge>? server, IEnumerable<int>? queued = null) =>
        Math.Max(Math.Max(doc.Charges.Select(c => c.N).DefaultIfEmpty(0).Max(), server?.Select(c => c.N).DefaultIfEmpty(0).Max() ?? 0), queued?.DefaultIfEmpty(0).Max() ?? 0) + 1;

    /// <summary>Не законченное начисление журнала, чья метка уже есть на сервере, но на ДРУГУЮ сумму (другая касса начислила своё под тем же номером, либо владелец поправил сделку на сайте): null — таких нет.
    /// 2026-12-06 (второе ревью, п. 1): законченные (Done) начисления сюда не входят — «уже начислено» берётся с сервера, и сумма, поправленная на сайте, их не блокирует; а у не законченного
    /// есть выход — «Сверить с сервером» (принять серверную сумму) или «Отменить начисление».</summary>
    public static (ConsignmentCharge Local, ConsignmentServerCharge Server)? FindConflict(ConsignmentDoc doc, IReadOnlyList<ConsignmentServerCharge> server)
    {
        foreach (var c in doc.Charges.Where(c => !c.Done))
        {
            var same = server.Where(s => s.N == c.N).ToList();
            if (same.Count > 0 && same.All(s => Math.Abs(s.Amount - c.Amount) >= 0.01))
                return (c, same[0]);
        }
        return null;
    }

    /// <summary>2026-12-06 (ревью денег, п. 4): правка накладной не должна стереть метку «[Консигнация]» из комментария прихода — по ней приход находят все кассы. Если в исходном комментарии
    /// метка была, а в новом нет — она возвращается впереди. null (комментарий не менялся) остаётся null.</summary>
    public static string? KeepMarker(string? original, string? edited) =>
        edited is not null && HasMarker(original) && !HasMarker(edited) ? WithMarker(edited) : edited;

    /// <summary>2026-12-06 (ревью денег, п. 4): правка прихода на реализации меняет деньги (сумма прихода или способ оплаты) — сервер по такому приходу долга не вёл, и пересчёт «в долг» создал бы
    /// или списал долг, которого нет. Такая правка закрыта; правка без денег (цена продажи, номер и дата накладной, комментарий) разрешена.</summary>
    public static bool EditTouchesMoney(double totalBefore, double totalAfter, string? payType, double? paid) =>
        Math.Abs(totalAfter - totalBefore) > 0.004 || !string.IsNullOrWhiteSpace(payType) || paid is not null;

    /// <summary>Чем была «покупка» в карточке поставщика: обычный приход, приход на реализации или «не определили, какой это приход».</summary>
    public enum PurchaseCheck { Ordinary, Consignment, Unknown }

    /// <summary>2026-12-06 (ревью денег, п. 7): «Записать долг» на всю сумму можно предлагать только для обычного прихода. Приход ищется по времени (±3 с) среди загруженных приходов поставщика (до
    /// <paramref name="receiptsLimit"/>); не нашли — смотрим журнал этого ПК. Не нашли нигде, а список приходов обрезан по лимиту и закупка старше самого раннего загруженного прихода — это «неизвестно»:
    /// долг на всю сумму молча не предлагаем.</summary>
    public static PurchaseCheck Classify(DateTime purchaseAt, IReadOnlyList<SupplierReceipt> receipts, IReadOnlyList<ConsignmentDoc> journal, int receiptsLimit)
    {
        var found = receipts.Where(r => r.CreatedAt is { } at && Math.Abs((at - purchaseAt).TotalSeconds) <= 3).OrderBy(r => Math.Abs((r.CreatedAt!.Value - purchaseAt).TotalSeconds)).FirstOrDefault();
        if (found is not null)
            return found.Consignment || HasMarker(found.Comment) || journal.Any(c => string.Equals(c.Id, found.Id, StringComparison.OrdinalIgnoreCase)) ? PurchaseCheck.Consignment : PurchaseCheck.Ordinary;
        if (journal.Any(c => c.ReceivedAt is { } at && Math.Abs((at - purchaseAt).TotalSeconds) <= 3))
            return PurchaseCheck.Consignment;
        var oldest = receipts.Where(r => r.CreatedAt.HasValue).Select(r => r.CreatedAt!.Value).DefaultIfEmpty(DateTime.MaxValue).Min();
        return receipts.Count >= receiptsLimit && purchaseAt <= oldest.AddSeconds(3) ? PurchaseCheck.Unknown : PurchaseCheck.Ordinary;
    }
}

/// <summary>Начисление за проданное, найденное на сервере: номер из метки, сумма сделки-долга и её id.</summary>
public sealed record ConsignmentServerCharge(int N, double Amount, string DealId);

/// <summary>Строка прихода на реализации. Qty / Returned — как на сервере (Returned — «возвращено поставщику» по строке, обновляется при каждом чтении).</summary>
public sealed class ConsignmentLine
{
    public string ProductId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Qty { get; set; }
    public double Price { get; set; }
    public string ReceiptLineId { get; set; } = "";
    public double Returned { get; set; }

    /// <summary>2026-12-07 (аудит 07.12, дыра №4): штук в упаковке, если товар склада ведётся УПАКОВКАМИ (приёмка и сервер хранят <see cref="Qty"/> и <see cref="Price"/> за упаковку, а продают и пишут в историю штуками).
    /// 0 — штучный товар. Не хранится в журнале: определяется при каждом чтении по карточке товара (<see cref="ConsignmentRules.PackSizeOf"/>).</summary>
    [JsonIgnore] public double PackSize { get; set; }

    /// <summary>Во сколько штук превращается единица сервера (упаковка) — множитель к <see cref="Qty"/>/<see cref="Returned"/>; 1 — штучный товар.</summary>
    [JsonIgnore] public double Factor => PackSize > 1 ? PackSize : 1;

    /// <summary>Цена за ШТУКУ (по правилам приёмки: цена упаковки ÷ штук, 4 знака).</summary>
    [JsonIgnore] public double PiecePrice => PackSize > 1 ? ReceivingPacks.PiecePrice(Price, PackSize) : Price;
}

/// <summary>Сколько проданного (по товару) входит в начисление или возврат.</summary>
public sealed class ConsignmentQty
{
    public string ProductId { get; set; } = "";
    public double Qty { get; set; }
}

/// <summary>Начисление долга за проданное. Запись создаётся и ПРОВЕРЯЕТСЯ в журнале ДО денег; Done — долг поставщику записан (метка Marker найдена в сделке или записана журналом долгов).
/// Не законченное начисление (Done = false) повторяется с теми же Marker и Amount — второй долг не создаётся.</summary>
public sealed class ConsignmentCharge
{
    public int N { get; set; }
    public string Marker { get; set; } = "";
    public double Amount { get; set; }
    public DateTime At { get; set; }
    public List<ConsignmentQty> Lines { get; set; } = new();
    public bool Done { get; set; }
    public string DealId { get; set; } = "";
    public string Error { get; set; } = "";
}

/// <summary>Строка возврата непроданного: что вернуть и сколько уже было возвращено по строке прихода ДО отправки (по нему повтор узнаёт, что возврат уже прошёл).</summary>
public sealed class ConsignmentReturnLine
{
    public string ProductId { get; set; } = "";
    public string ReceiptLineId { get; set; } = "";
    public double Qty { get; set; }
    public double Price { get; set; }
    public double BaseReturned { get; set; }
}

/// <summary>Возврат непроданного поставщику. Key — ключ повтора (Idempotency-Key), заводится один раз при создании записи и хранится в журнале: повтор после обрыва уходит с тем же ключом.</summary>
public sealed class ConsignmentReturnOp
{
    public int N { get; set; }
    public string Key { get; set; } = "";
    public DateTime At { get; set; }
    public List<ConsignmentReturnLine> Lines { get; set; } = new();
    public bool Done { get; set; }
    public string ReturnId { get; set; } = "";
    public string Error { get; set; } = "";
}

/// <summary>Приход на реализации в журнале закупок этого ПК. Id — id прихода на сервере.</summary>
public sealed class ConsignmentDoc
{
    public string Id { get; set; } = "";
    public string CompanyId { get; set; } = "";
    public string SupplierId { get; set; } = "";
    public string SupplierName { get; set; } = "";
    public string Number { get; set; } = "";
    public DateTime? ReceivedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<ConsignmentLine> Lines { get; set; } = new();
    public List<ConsignmentCharge> Charges { get; set; } = new();
    public List<ConsignmentReturnOp> Returns { get; set; } = new();

    [JsonIgnore] public bool HasPendingCharge => Charges.Any(c => !c.Done);
    [JsonIgnore] public bool HasPendingReturn => Returns.Any(r => !r.Done);

    /// <summary>Сколько проданного по товару уже учтено начислениями (законченными и ещё нет — незаконченное «занимает» количество, второе начисление на него не создаётся).</summary>
    public double ChargedQty(string productId) =>
        ConsignmentRules.R3(Charges.SelectMany(c => c.Lines).Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Qty));

    /// <summary>Сколько по товару уже возвращено поставщику (только законченные возвраты этого журнала).</summary>
    public double ReturnedLocalQty(string productId) =>
        ConsignmentRules.R3(Returns.Where(r => r.Done).SelectMany(r => r.Lines).Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Qty));

    /// <summary>Отпечаток состояния для проверки записи в журнале: номера и отметки шагов денег.</summary>
    public string Signature() =>
        string.Join(";", Charges.OrderBy(c => c.N).Select(c => $"c{c.N}:{(c.Done ? 1 : 0)}:{c.Amount.ToString("0.00", CultureInfo.InvariantCulture)}"))
        + "|" + string.Join(";", Returns.OrderBy(r => r.N).Select(r => $"r{r.N}:{(r.Done ? 1 : 0)}:{r.Key}"));

    /// <summary>Документ по приходу сервера (без начислений и возвратов). Строки без товара или без количества пропускаются.</summary>
    public static ConsignmentDoc FromReceipt(SupplierReceipt r) => new()
    {
        Id = r.Id, SupplierId = r.SupplierId, SupplierName = r.SupplierName, Number = NumberOf(r), ReceivedAt = r.CreatedAt,
        Lines = LinesOf(r),
    };

    public static string NumberOf(SupplierReceipt r) =>
        r.NumberDisplay.Length > 0 ? r.NumberDisplay : r.ServerNumber.Length > 0 ? r.ServerNumber : DocumentNumbering.ShortCode(r.Id);

    public static List<ConsignmentLine> LinesOf(SupplierReceipt r) =>
        r.Lines.Where(l => l.ProductId.Length > 0 && l.Qty > ConsignmentRules.Eps)
            .Select(l => new ConsignmentLine { ProductId = l.ProductId, Name = l.ProductName, Unit = l.Unit, Qty = l.Qty, Price = l.PurchasePrice, ReceiptLineId = l.Id, Returned = Math.Max(0, l.ReturnedQty) })
            .ToList();
}

/// <summary>Продажа (Delta &gt; 0) или возврат покупателем (Delta &lt; 0) товара в момент At.</summary>
/// <summary>2026-12-07 (аудит 07.12, дыра №3): <paramref name="StockBefore"/> — остаток товара ДО этой продажи по журналу сервера (штуки); null — сервер его не прислал.</summary>
public readonly record struct ConsignmentSaleEvent(DateTime At, double Delta, double? StockBefore = null);

/// <summary>Приход-«партия» одного товара для распределения проданного: Capacity — сколько из него ещё можно продать (получено минус возвращено поставщику).</summary>
public readonly record struct ConsignmentLot(string DocId, DateTime At, double Capacity);

/// <summary>Распределение проданного по приходам консигнации (решение владельца 06.12: FIFO по приходам — продано списывается с самых ранних консигнационных приходов).
/// События идут по времени: продажа берёт товар из самых ранних приходов, уже пришедших к этому моменту (то, что не уместилось, — свой товар, консигнации не касается);
/// возврат покупателем возвращает товар в самый поздний из приходов, откуда уже брали. Приход, закрытый начислением или возвратом, участвует так же (иначе его проданное
/// «переехало» бы на следующий приход и долг начислился бы дважды).</summary>
public static class ConsignmentFifo
{
    /// <summary>Сколько продано из каждого прихода (ключ — DocId). Приходы одного товара.</summary>
    public static Dictionary<string, double> Allocate(IReadOnlyList<ConsignmentLot> lots, IEnumerable<ConsignmentSaleEvent> events)
    {
        var ordered = lots.OrderBy(l => l.At).ThenBy(l => l.DocId, StringComparer.Ordinal).ToList();
        var used = ordered.ToDictionary(l => l.DocId, _ => 0.0, StringComparer.Ordinal);
        // 2026-12-06 (ревью денег, п. 3): то, что продано сверх ёмкости приходов или до их прихода, — свой товар. Возврат покупателя сначала уменьшает именно его (ёмкость 10, продано 15,
        // вернули 2 → консигнации по-прежнему 10, а не 8): возврат уменьшает «продано» консигнации только в пределах того, что реально было к ней отнесено.
        var own = 0.0;
        foreach (var e in events.OrderBy(e => e.At))
        {
            if (e.Delta > 0)
            {
                var left = e.Delta;
                // 2026-12-07 (аудит 07.12, дыра №3): сначала продаётся СВОЙ товар, лежавший на момент продажи (остаток до продажи минус то, что из консигнации ещё на полке), и только потом консигнация.
                // Раньше всё шло с консигнации, даже если старый свой товар лежал раньше — поставщику начислялось за то, что он не поставлял. Остаток не известен (null) — как раньше: с консигнации.
                if (e.StockBefore is { } stock)
                {
                    var onShelf = ordered.Where(l => l.At <= e.At).Sum(l => Math.Max(0, l.Capacity - used[l.DocId]));
                    var fromOwn = Math.Min(left, Math.Max(0, stock - onShelf));
                    own += fromOwn;
                    left -= fromOwn;
                }
                foreach (var lot in ordered)
                {
                    if (lot.At > e.At)
                        break;
                    var free = lot.Capacity - used[lot.DocId];
                    if (free <= 0)
                        continue;
                    var take = Math.Min(free, left);
                    used[lot.DocId] += take;
                    left -= take;
                    if (left <= 1e-9)
                        break;
                }
                if (left > 1e-9)
                    own += left;
            }
            else if (e.Delta < 0)
            {
                var back = -e.Delta;
                var fromOwn = Math.Min(own, back);
                own -= fromOwn;
                back -= fromOwn;
                for (var i = ordered.Count - 1; i >= 0 && back > 1e-9; i--)
                {
                    if (ordered[i].At > e.At)
                        continue;
                    var take = Math.Min(used[ordered[i].DocId], back);
                    used[ordered[i].DocId] -= take;
                    back -= take;
                }
            }
        }
        return used.ToDictionary(kv => kv.Key, kv => ConsignmentRules.R3(Math.Max(0, kv.Value)), StringComparer.Ordinal);
    }
}

/// <summary>Одна строка прихода на экране: сколько получено, возвращено, продано, уже начислено, что начислить и что осталось непроданным. OverQty — начислено за столько единиц, которые
/// покупатель потом вернул: они не «продано» и не «непроданное», вернуть поставщику их нельзя, пока не поправлен долг.</summary>
public sealed record ConsignmentLineView(ConsignmentLine Line, double Returned, double Sold, double Charged, double Unsold, double ToChargeQty, double ToChargeAmount, double OverQty = 0);

/// <summary>Состояние прихода на реализации. OnServer — приход найден на сервере (без этого денежные действия закрыты); SoldKnown — «продано» посчитано (иначе SoldProblem — причина).
/// ChargesKnown — «уже начислено» взято с СЕРВЕРА (сделки-долги поставщика с меткой прихода); нет — начислять нельзя (ChargesProblem — причина). PendingSalesProblem — есть неотправленные
/// продажи этого товара (офлайн-очередь): «продано» может быть занижено, возврат закрыт.</summary>
public sealed record ConsignmentStatus(ConsignmentDoc Doc, bool OnServer, bool SoldKnown, string SoldProblem, IReadOnlyList<ConsignmentLineView> Lines,
    bool ChargesKnown = false, string ChargesProblem = "", string PendingSalesProblem = "", double ChargedMoney = 0, double OverchargedMoney = 0,
    IReadOnlyList<ConsignmentServerCharge>? ServerCharges = null, bool ChargesConflict = false)
{
    public double ReceivedQty => ConsignmentRules.R3(Lines.Sum(l => l.Line.Qty * l.Line.Factor)); // 2026-12-07: в штуках
    public double ReturnedQty => ConsignmentRules.R3(Lines.Sum(l => l.Returned));
    public double SoldQty => ConsignmentRules.R3(Lines.Sum(l => l.Sold));
    public double UnsoldQty => ConsignmentRules.R3(Lines.Sum(l => l.Unsold));
    public double ToChargeQty => ConsignmentRules.R3(Lines.Sum(l => l.ToChargeQty));
    public double ToChargeAmount => Math.Round(Lines.Sum(l => l.ToChargeAmount), 2, MidpointRounding.AwayFromZero);
    /// <summary>Уже начислено долгом: по серверным сделкам-долгам с меткой прихода (журнал этого ПК — только если сервер не прочитан, для показа).</summary>
    public double ChargedAmount => ChargedMoney;
    /// <summary>Начислено больше, чем продано (покупатель вернул товар после начисления): само ничего не списывается — это видно владельцу, а эти единицы вернуть поставщику нельзя.</summary>
    public double OverchargedQty => ConsignmentRules.R3(Lines.Sum(l => l.OverQty));
    public double OverchargedAmount => OverchargedMoney;

    public bool CanCharge => OnServer && SoldKnown && ChargesKnown && !Doc.HasPendingCharge && ToChargeAmount > 0.004;
    public bool CanReturn => OnServer && SoldKnown && ChargesKnown && PendingSalesProblem.Length == 0 && !Doc.HasPendingReturn && UnsoldQty > ConsignmentRules.Eps;
    /// <summary>Всё закрыто: начислять и возвращать нечего (и нет переначисления, которое надо поправить).</summary>
    public bool Settled => SoldKnown && ChargesKnown && !Doc.HasPendingCharge && !Doc.HasPendingReturn && ToChargeQty <= ConsignmentRules.Eps && UnsoldQty <= ConsignmentRules.Eps
                           && OverchargedQty <= ConsignmentRules.Eps && OverchargedMoney <= ConsignmentRules.MoneyEps;
}

/// <summary>2026-12-07: «продано» из каждого прихода по партиям сервера — вместо распределения «по порядку», где это надёжно. sold_qty партии = всё, что из неё ушло, поэтому вычитаем
/// возвращённое поставщику и не берём больше чистых продаж (продажи минус возвраты покупателей). null — опереться нельзя (не у каждой строки есть своя партия или количество партии
/// не сходится со строкой): считается по продажам, как раньше. Уже начисленное по журналу этого ПК не пропадает, пока его покрывают продажи.</summary>
public static class ConsignmentBatches
{
    public static Dictionary<string, double>? Sold(IReadOnlyList<ConsignmentDoc> docs, string productId, IReadOnlyList<StockBatch> batches,
        IReadOnlyList<ConsignmentSaleEvent> events, IReadOnlyDictionary<string, double> byOrder)
    {
        var ordered = docs.OrderBy(d => d.ReceivedAt).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
        if (ordered.Count == 0 || ordered[0].ReceivedAt is not { } first)
            return null;
        var netLeft = Math.Max(0, events.Where(e => e.At >= first).Sum(e => e.Delta));
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var doc in ordered)
        {
            var lines = doc.Lines.Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).ToList();
            var gone = 0.0;
            foreach (var line in lines)
            {
                var own = batches.Where(b => line.ReceiptLineId.Length > 0 && string.Equals(b.ReceiptItemId, line.ReceiptLineId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (own.Count == 0 || own.Any(b => b.SoldQty is null))
                    return null;
                var qtyIn = own.Sum(b => b.QtyIn);
                double toPieces;
                if (Math.Abs(qtyIn - line.Qty) <= ConsignmentRules.Eps)
                    toPieces = line.Factor;
                else if (Math.Abs(qtyIn - line.Qty * line.Factor) <= ConsignmentRules.Eps)
                    toPieces = 1;
                else
                    return null;
                gone += own.Sum(b => b.SoldQty!.Value) * toPieces;
            }
            var returned = lines.Count == 0 ? 0 : Math.Max(lines.Sum(l => l.Returned), doc.ReturnedLocalQty(productId)) * lines[0].Factor;
            var take = Math.Min(Math.Max(0, gone - returned), netLeft);
            netLeft -= take;
            var charged = Math.Min(doc.ChargedQty(productId), byOrder.GetValueOrDefault(doc.Id));
            result[doc.Id] = ConsignmentRules.R3(Math.Max(take, charged));
        }
        return result;
    }
}

/// <summary>Расчёт «получено / продано / к начислению / непроданное» по строкам прихода.</summary>
public static class ConsignmentCalc
{
    /// <summary>Заполнение «по порядку»: сколько из <paramref name="amount"/> приходится на каждую ёмкость (первая заполняется первой).</summary>
    internal static double[] Fill(double amount, IReadOnlyList<double> caps)
    {
        var result = new double[caps.Count];
        var left = Math.Max(0, amount);
        for (var i = 0; i < caps.Count && left > 1e-9; i++)
        {
            var take = Math.Min(caps[i], left);
            result[i] = ConsignmentRules.R3(take);
            left -= take;
        }
        return result;
    }

    /// <summary>Сколько ещё можно продать из строк товара в приходе: получено минус возвращено поставщику (по серверу; если сервер «возвращено» не отдаёт, но возврат этого журнала
    /// записан, — по журналу; лишнее вычитается с последней строки, продаётся первая).</summary>
    public static double[] Capacities(ConsignmentDoc doc, string productId)
    {
        var lines = doc.Lines.Where(l => string.Equals(l.ProductId, productId, StringComparison.OrdinalIgnoreCase)).ToList();
        var caps = lines.Select(l => Math.Max(0, ConsignmentRules.R3(l.Qty - l.Returned))).ToArray();
        var extra = Math.Max(0, doc.ReturnedLocalQty(productId) - lines.Sum(l => l.Returned));
        for (var i = caps.Length - 1; i >= 0 && extra > 1e-9; i--)
        {
            var cut = Math.Min(caps[i], extra);
            caps[i] = ConsignmentRules.R3(caps[i] - cut);
            extra -= cut;
        }
        // 2026-12-07 (аудит 07.12, дыра №4): ёмкость — в ШТУКАХ (как продажи в истории товара); у товара, который ведётся упаковками, сервер хранит упаковки
        for (var i = 0; i < caps.Length; i++)
            caps[i] = ConsignmentRules.R3(caps[i] * lines[i].Factor);
        return caps;
    }

    /// <summary>Товары прихода в порядке появления (без повторов).</summary>
    public static List<string> Products(ConsignmentDoc doc) =>
        doc.Lines.Select(l => l.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Нужно ли смотреть продажи: в приходе ещё есть что продавать. Даже если всё уже начислено — покупатель мог вернуть товар после начисления, и тогда «продано» стало меньше начисленного.</summary>
    public static bool NeedsSales(ConsignmentDoc doc) =>
        Products(doc).Any(p => Capacities(doc, p).Sum() > ConsignmentRules.Eps);

    /// <summary>Состояние прихода. <paramref name="soldByProduct"/> — продано из ЭТОГО прихода по товарам (null — не посчитано: суммы «к начислению» нет, денежные действия закрыты).
    /// <paramref name="serverCharges"/> — начисления, найденные на сервере (null — не прочитаны: «уже начислено» по журналу только для показа, начислять и возвращать нельзя).
    /// «К начислению» = проданное × цена − уже начислено на сервере (деньгами, по строкам по порядку); начислено больше проданного — разница не «непроданное», а переначисление.</summary>
    public static ConsignmentStatus Build(ConsignmentDoc doc, bool onServer, IReadOnlyDictionary<string, double>? soldByProduct, string soldProblem,
        IReadOnlyList<ConsignmentServerCharge>? serverCharges = null, string chargesProblem = "", string pendingSalesProblem = "", bool chargesConflict = false)
    {
        var known = soldByProduct is not null;
        var rows = new List<(ConsignmentLine Line, double Cap, double Sold)>();
        foreach (var pid in Products(doc))
        {
            var lines = doc.Lines.Where(l => string.Equals(l.ProductId, pid, StringComparison.OrdinalIgnoreCase)).ToList();
            var caps = Capacities(doc, pid);
            var capTotal = caps.Sum();
            var sold = known && soldByProduct!.TryGetValue(pid, out var s) ? Math.Min(Math.Max(0, s), capTotal) : 0;
            var soldFill = Fill(sold, caps);
            for (var i = 0; i < lines.Count; i++)
                rows.Add((lines[i], caps[i], soldFill[i]));
        }
        var chargedMoney = Math.Round(serverCharges is not null ? serverCharges.Sum(c => c.Amount) : doc.Charges.Sum(c => c.Amount), 2, MidpointRounding.AwayFromZero);
        var left = chargedMoney;
        var soldMoney = new double[rows.Count];
        var covered = new double[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            soldMoney[i] = known ? ReceivingPricing.LineTotal(rows[i].Sold, rows[i].Line.PiecePrice) : 0; // 2026-12-07: штуки × цена за штуку
            covered[i] = Math.Min(soldMoney[i], left);
            left = Math.Round(left - covered[i], 2, MidpointRounding.AwayFromZero);
        }
        var overMoney = known && left > ConsignmentRules.MoneyEps ? left : 0;
        var overQty = new double[rows.Count];
        for (var i = 0; i < rows.Count && known && left > 0.004; i++)
        {
            var price = rows[i].Line.PiecePrice;
            if (price <= 0)
                continue;
            var unsold = Math.Max(0, rows[i].Cap - rows[i].Sold);
            overQty[i] = ConsignmentRules.R3(Math.Min(unsold, left / price));
            left = Math.Round(left - ReceivingPricing.LineTotal(overQty[i], price), 2, MidpointRounding.AwayFromZero);
        }
        var views = new List<ConsignmentLineView>();
        for (var i = 0; i < rows.Count; i++)
        {
            var (line, cap, sold) = rows[i];
            var toCharge = known ? Math.Round(soldMoney[i] - covered[i], 2, MidpointRounding.AwayFromZero) : 0;
            if (toCharge <= ConsignmentRules.MoneyEps)
                toCharge = 0;
            var toChargeQty = line.PiecePrice > 0 ? ConsignmentRules.R3(Math.Min(sold, toCharge / line.PiecePrice)) : 0;
            var chargedQty = line.PiecePrice > 0 ? ConsignmentRules.R3(Math.Min(sold, covered[i] / line.PiecePrice)) : 0;
            views.Add(new ConsignmentLineView(line, ConsignmentRules.R3(line.Qty * line.Factor - cap), sold, chargedQty,
                known ? ConsignmentRules.R3(Math.Max(0, cap - sold - overQty[i])) : 0, toChargeQty, toCharge, overQty[i]));
        }
        return new ConsignmentStatus(doc, onServer, known, soldProblem, views, serverCharges is not null && !chargesConflict, chargesProblem, pendingSalesProblem, chargedMoney, overMoney, serverCharges, chargesConflict); // 2026-12-06: при конфликте серверные начисления известны (для «Сверить с сервером»), но начислять нельзя
    }
}
