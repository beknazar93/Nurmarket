using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Finance;

// 2026-12-25 (модуль Маркетплейса «Касса Плюс», сервер в бою, признак finance_transfers): переводы денег между кассами и сейфом.
// POST/GET api/construction/cashboxes/transfers/ (тело {from_cashbox, to_cashbox, amount, comment}, заголовок Idempotency-Key обязателен; повтор тем же ключом — 200 и replayed:true),
// отмена — POST …/transfers/<id>/void/ {reason} (обе стороны сразу). Отказы: 409 insufficient_funds (+available; владелец/админ может повторить с allow_negative:true),
// 400 shift_required (на кассе несколько открытых смен — нужен from_shift/to_shift), 409 shift_closed при отмене (смена закрыта — «обратный перевод»).
// Права: владелец и админ — между любыми кассами; кассир — только из своей открытой смены в сейф. Перевод не прибыль: в отчёте смены — внесение или изъятие (считает сервер).
// Суммы и остатки — только с сервера: касса ничего не пересчитывает.

/// <summary>Функция видна, только если включён модуль «Касса Плюс» и сервер объявил признак finance_transfers.</summary>
public static class CashTransferFeature
{
    /// <summary>Только для тестов: принудительно включить/выключить (null — по модулю и признаку сервера).</summary>
    public static bool? ForTests { get; set; }

    public static bool IsAvailable
    {
        get
        {
            if (ForTests is { } forced)
                return forced;
            try
            {
                return Decide(FuncModuleAccess.IsOn(FuncModuleIds.KassaPlus), ServerCapabilities.Has(ServerCapabilities.FinanceTransfers));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Переводы между кассами: проверка модуля не удалась ({ex.GetType().Name}) — кнопка скрыта.", "WARNING");
                return false;
            }
        }
    }

    /// <summary>Чистое правило: нужны и модуль, и признак сервера.</summary>
    public static bool Decide(bool moduleOn, bool serverHasTransfers) => moduleOn && serverHasTransfers;
}

/// <summary>Касса компании из GET construction/cashboxes/: остаток — current_balance/balance сервера (null — сервер не прислал).</summary>
public sealed record CashTransferCashbox(string Id, string Name, string Role, decimal? Balance)
{
    /// <summary>Сейф: роль safe у сервера или «сейф/safe/seyf» в названии (касса сама сейф не создаёт).</summary>
    public bool IsSafe =>
        Role.Contains("safe", StringComparison.OrdinalIgnoreCase)
        || Name.Contains("сейф", StringComparison.OrdinalIgnoreCase) || Name.Contains("safe", StringComparison.OrdinalIgnoreCase) || Name.Contains("seyf", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Открытая смена кассы (для выбора при 400 shift_required и для кассира — его смена). ExpectedCash — expected_cash сервера, как есть.</summary>
public sealed record CashTransferShift(string Id, string CashboxId, string Label, decimal? ExpectedCash);

public sealed record CashTransferRequest(string FromCashbox, string ToCashbox, decimal Amount, string? Comment,
    string? FromShift = null, string? ToShift = null, bool AllowNegative = false);

/// <summary>Строка истории переводов (поля — как прислал сервер; чего нет — пусто).</summary>
public sealed record CashTransfer(string Id, string FromId, string FromName, string ToId, string ToName, decimal Amount, string Comment,
    DateTime? CreatedAt, string Author, bool IsVoided, string VoidReason, bool? CanVoid)
{
    public static CashTransfer? Parse(JsonElement x)
    {
        if (x.ValueKind != JsonValueKind.Object)
            return null;
        var id = CashTransferJson.Str(x, "id");
        if (id.Length == 0)
            id = CashTransferJson.Str(x, "uuid");
        if (id.Length == 0)
            return null;
        var status = CashTransferJson.Str(x, "status");
        var voided = CashTransferJson.Bool(x, "is_voided") == true || CashTransferJson.Bool(x, "voided") == true
            || status.Equals("voided", StringComparison.OrdinalIgnoreCase) || status.Equals("cancelled", StringComparison.OrdinalIgnoreCase) || status.Equals("canceled", StringComparison.OrdinalIgnoreCase)
            || CashTransferJson.Str(x, "voided_at").Length > 0;
        return new CashTransfer(
            id,
            CashTransferJson.RefId(x, "from_cashbox"),
            CashTransferJson.RefName(x, "from_cashbox"),
            CashTransferJson.RefId(x, "to_cashbox"),
            CashTransferJson.RefName(x, "to_cashbox"),
            CashTransferJson.Num(x, "amount") ?? 0m,
            CashTransferJson.Str(x, "comment"),
            SupplierApiService.Date(CashTransferJson.Str(x, "created_at")),
            FirstNonEmpty(CashTransferJson.Str(x, "created_by_display"), CashTransferJson.Str(x, "user_display"), CashTransferJson.Str(x, "created_by_name"), CashTransferJson.Str(x, "author")),
            voided,
            CashTransferJson.Str(x, "void_reason"),
            CashTransferJson.Bool(x, "can_void"));
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";
}

/// <summary>Итог отправки: перевод (если сервер вернул строку) и replayed — повтор тем же ключом, нового перевода нет.</summary>
public sealed record CashTransferResult(CashTransfer? Transfer, bool Replayed);

/// <summary>Страница истории: строки и «есть ещё» (next у сервера).</summary>
public sealed record CashTransferPage(IReadOnlyList<CashTransfer> Rows, bool HasMore);

public sealed record CashTransferFilter(DateTime? From, DateTime? To, string? CashboxId);

public enum CashTransferErrorKind { InsufficientFunds, ShiftRequired, ShiftClosed, NoRights, NotFound, AlreadyVoided, Validation, SessionExpired, Unknown, Other }

/// <summary>Разобранный отказ. Available — остаток кассы из 409 insufficient_funds; ShiftSide — "from_shift"/"to_shift" (null — сервер не сказал);
/// Shifts — смены из ответа 400 shift_required (пусто — сервер не прислал, окно возьмёт открытые смены кассы); OutcomeUnknown — ответа нет (сеть, 5xx): повторять только тем же ключом.</summary>
public sealed record CashTransferError(CashTransferErrorKind Kind, decimal? Available, string? ShiftSide, IReadOnlyList<CashTransferShift> Shifts, string? ServerText)
{
    public bool OutcomeUnknown => Kind == CashTransferErrorKind.Unknown;

    public static CashTransferError Classify(Exception ex)
    {
        var none = Array.Empty<CashTransferShift>();
        if (ex is not ApiException api)
            return new(CashTransferErrorKind.Unknown, null, null, none, null); // сеть, срок ожидания — исход неизвестен
        var code = ServerErrorCodes.Code(api) ?? "";
        var payload = api.Payload ?? default;
        var status = api.StatusCode;
        if (status is null or >= 500 or 408 or 429 || code is "in_progress")
            return new(CashTransferErrorKind.Unknown, null, null, none, null);
        if (status == 401)
            return new(CashTransferErrorKind.SessionExpired, null, null, none, null);
        if (code == "insufficient_funds")
            return new(CashTransferErrorKind.InsufficientFunds, CashTransferJson.Num(payload, "available") ?? CashTransferJson.Num(Data(payload), "available"), null, none, api.Message);
        if (code == "shift_required")
            return new(CashTransferErrorKind.ShiftRequired, null, SideOf(payload), ParseShifts(payload), api.Message);
        if (code == "shift_closed")
            return new(CashTransferErrorKind.ShiftClosed, null, null, none, api.Message);
        if (code is "already_voided" or "voided")
            return new(CashTransferErrorKind.AlreadyVoided, null, null, none, api.Message);
        if (status == 403)
            return new(CashTransferErrorKind.NoRights, null, null, none, api.Message);
        if (status == 404)
            return new(CashTransferErrorKind.NotFound, null, null, none, api.Message);
        if (status == 400)
            return new(CashTransferErrorKind.Validation, null, null, none, api.Message);
        return new(CashTransferErrorKind.Other, null, null, none, api.Message);
    }

    private static JsonElement Data(JsonElement p) => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("data", out var d) ? d : default;

    /// <summary>Какая сторона просит смену: поле field/side ответа или ключ from_shift/to_shift в теле ошибки; не сказано — null.</summary>
    internal static string? SideOf(JsonElement p)
    {
        foreach (var src in new[] { p, Data(p) })
        {
            if (src.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var name in new[] { "field", "side", "param" })
            {
                var v = CashTransferJson.Str(src, name).ToLowerInvariant();
                if (v.StartsWith("to", StringComparison.Ordinal))
                    return "to_shift";
                if (v.StartsWith("from", StringComparison.Ordinal))
                    return "from_shift";
            }
            if (src.TryGetProperty("to_shift", out _))
                return "to_shift";
            if (src.TryGetProperty("from_shift", out _))
                return "from_shift";
        }
        return null;
    }

    /// <summary>Смены из ответа shift_required (shifts / open_shifts / choices — в корне или в data).</summary>
    internal static IReadOnlyList<CashTransferShift> ParseShifts(JsonElement p)
    {
        var list = new List<CashTransferShift>();
        foreach (var src in new[] { p, Data(p) })
        {
            if (src.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var name in new[] { "shifts", "open_shifts", "choices" })
                if (src.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var x in arr.EnumerateArray())
                        if (CashTransferJson.ParseShift(x) is { } s)
                            list.Add(s);
            if (list.Count > 0)
                break;
        }
        return list;
    }
}

/// <summary>Один ключ повтора на одно окно: повторное нажатие уходит с тем же ключом — второго перевода не будет.
/// Сервер отказал по существу (4xx) — ничего не проведено, следующая попытка (с allow_negative, со сменой, с другой суммой) идёт новым ключом.
/// Исход неизвестен (сеть, 5xx) — ключ и поля замораживаются: повторить можно только то же самое и тем же ключом.</summary>
public sealed class CashTransferAttempt
{
    private readonly Func<string> _newKey;

    public CashTransferAttempt(Func<string>? newKey = null)
    {
        _newKey = newKey ?? (() => "transfer-" + Guid.NewGuid().ToString("N"));
        Key = _newKey();
    }

    /// <summary>2026-12-28 (аудит денег/остатков, п. 3): продолжить незавершённый перевод после перезапуска кассы — тот же запрос и ТОТ ЖЕ ключ повтора
    /// (из <see cref="CashTransferUnfinishedStore"/>), поля заморожены. Раньше ключ жил только в памяти — после падения повтор уходил новым ключом.</summary>
    public static CashTransferAttempt Resume(string key, CashTransferRequest pending, Func<string>? newKey = null)
    {
        var a = new CashTransferAttempt(newKey) { Key = key };
        a.OnSent(pending);
        a.OnUnknown();
        return a;
    }

    public string Key { get; private set; }

    /// <summary>Ответа на прошлую отправку нет — менять поля нельзя, только «Повторить» тем же ключом.</summary>
    public bool Locked { get; private set; }

    /// <summary>Запрос, ушедший с замороженным ключом (повтор обязан быть тем же).</summary>
    public CashTransferRequest? Pending { get; private set; }

    public bool Done { get; private set; }

    public void OnSent(CashTransferRequest request) => Pending = request;

    public void OnUnknown() => Locked = true;

    public void OnRejected()
    {
        Locked = false;
        Pending = null;
        Key = _newKey();
    }

    public void OnSuccess()
    {
        Locked = false;
        Done = true;
    }
}

/// <summary>Права и выбор касс на стороне кассы (окончательно решает сервер: 403).</summary>
public static class CashTransferRules
{
    /// <summary>Куда кассир может переводить — только сейфы.</summary>
    public static IReadOnlyList<CashTransferCashbox> CashierTargets(IEnumerable<CashTransferCashbox> all) => all.Where(c => c.IsSafe).ToList();

    /// <summary>null — можно; иначе понятная причина. Кассир — только из кассы своей открытой смены (ownShiftCashboxId) в сейф.</summary>
    public static string? Check(bool isOwnerOrAdmin, string? fromId, string? toId, IReadOnlyList<CashTransferCashbox> cashboxes, string? ownShiftCashboxId, string? ownShiftId)
    {
        if (string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toId))
            return CashTransferText.PickBoth;
        if (string.Equals(fromId, toId, StringComparison.OrdinalIgnoreCase))
            return CashTransferText.SameCashbox;
        if (isOwnerOrAdmin)
            return null;
        if (string.IsNullOrWhiteSpace(ownShiftId) || string.IsNullOrWhiteSpace(ownShiftCashboxId))
            return CashTransferText.CashierNeedsShift;
        if (!string.Equals(fromId, ownShiftCashboxId, StringComparison.OrdinalIgnoreCase))
            return CashTransferText.CashierOnlyOwnShift;
        var to = cashboxes.FirstOrDefault(c => string.Equals(c.Id, toId, StringComparison.OrdinalIgnoreCase));
        if (to is null || !to.IsSafe)
            return CashTransferText.CashierOnlySafe;
        return null;
    }

    /// <summary>Отменять перевод могут только владелец и админ, и только не отменённый (can_void сервера, если прислан, решает).</summary>
    public static bool CanVoid(bool isOwnerOrAdmin, CashTransfer t) => isOwnerOrAdmin && !t.IsVoided && t.CanVoid != false;
}

/// <summary>Тело POST — ровно поля сервера; сумма строкой с точкой и двумя знаками.</summary>
public static class CashTransferBody
{
    public static Dictionary<string, object?> Build(CashTransferRequest r)
    {
        var body = new Dictionary<string, object?>
        {
            ["from_cashbox"] = r.FromCashbox.Trim(),
            ["to_cashbox"] = r.ToCashbox.Trim(),
            ["amount"] = Math.Round(r.Amount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture),
            ["comment"] = (r.Comment ?? "").Trim(),
        };
        if (!string.IsNullOrWhiteSpace(r.FromShift))
            body["from_shift"] = r.FromShift.Trim();
        if (!string.IsNullOrWhiteSpace(r.ToShift))
            body["to_shift"] = r.ToShift.Trim();
        if (r.AllowNegative)
            body["allow_negative"] = true;
        return body;
    }
}

public interface ICashTransfersApi
{
    Task<IReadOnlyList<CashTransferCashbox>> CashboxesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<CashTransferShift>> OpenShiftsAsync(CancellationToken ct = default);
    Task<CashTransferPage> ListAsync(CashTransferFilter filter, CancellationToken ct = default);
    Task<CashTransferResult> CreateAsync(CashTransferRequest request, string idempotencyKey, CancellationToken ct = default);
    Task VoidAsync(string id, string reason, CancellationToken ct = default);
}

public sealed class CashTransfersApi : ICashTransfersApi
{
    public const string Root = "api/construction/cashboxes/transfers/";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly NurMarketApiClient _api;

    public CashTransfersApi(NurMarketApiClient api) => _api = api;

    public async Task<IReadOnlyList<CashTransferCashbox>> CashboxesAsync(CancellationToken ct = default)
    {
        var data = await _api.Shift.ConstructionCashboxesListAsync(ct).ConfigureAwait(false);
        return ParseCashboxes(data);
    }

    public static IReadOnlyList<CashTransferCashbox> ParseCashboxes(JsonElement data)
    {
        var list = new List<CashTransferCashbox>();
        foreach (var x in NurMarketApiClient.UnwrapList(data))
        {
            var id = CashTransferJson.Str(x, "id");
            if (id.Length == 0)
                id = CashTransferJson.Str(x, "uuid");
            if (id.Length == 0)
                continue;
            var name = CashTransferJson.Str(x, "name");
            if (name.Length == 0)
                name = CashTransferJson.Str(x, "title");
            if (name.Length == 0)
                name = ReadableNames.Till(null) + " " + (list.Count + 1);
            var role = CashTransferJson.Str(x, "role");
            if (role.Length == 0)
                role = CashTransferJson.Str(x, "cashbox_role");
            list.Add(new CashTransferCashbox(id, name, role, CashTransferJson.Num(x, "current_balance") ?? CashTransferJson.Num(x, "balance")));
        }
        return list;
    }

    public async Task<IReadOnlyList<CashTransferShift>> OpenShiftsAsync(CancellationToken ct = default)
    {
        var data = await _api.RequestAsync(HttpMethod.Get, "api/construction/shifts/", null, new Dictionary<string, string> { ["status"] = "open" }, ct, Timeout).ConfigureAwait(false);
        return NurMarketApiClient.UnwrapList(data)
            .Where(x => CashTransferJson.Str(x, "status") is var s && (s.Length == 0 || s.Equals("open", StringComparison.OrdinalIgnoreCase)))
            .Select(CashTransferJson.ParseShift).OfType<CashTransferShift>().ToList();
    }

    /// <summary>GET с фильтрами date_from/date_to/cashbox (сервер, не знающий фильтра, его пропустит — показываем как прислал).</summary>
    public async Task<CashTransferPage> ListAsync(CashTransferFilter filter, CancellationToken ct = default)
    {
        var data = await _api.RequestAsync(HttpMethod.Get, Root, null, Query(filter), ct, Timeout).ConfigureAwait(false);
        return ParsePage(data);
    }

    public static Dictionary<string, string> Query(CashTransferFilter f)
    {
        var q = new Dictionary<string, string>();
        if (f.From is { } from)
            q["date_from"] = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (f.To is { } to)
            q["date_to"] = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(f.CashboxId))
            q["cashbox"] = f.CashboxId.Trim();
        return q;
    }

    public static CashTransferPage ParsePage(JsonElement data)
    {
        var rows = NurMarketApiClient.UnwrapList(data).Select(CashTransfer.Parse).OfType<CashTransfer>().ToList();
        var more = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString());
        return new CashTransferPage(rows, more);
    }

    public async Task<CashTransferResult> CreateAsync(CashTransferRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ArgumentException("Idempotency-Key обязателен.", nameof(idempotencyKey));
        // PostWithIdempotencyKeyAsync — свой ключ окна; общий «денежный» ключ по подписи (MoneyRequestKeys) этот путь не добавляет.
        var data = await _api.PostWithIdempotencyKeyAsync(Root, CashTransferBody.Build(request), idempotencyKey, ct, Timeout).ConfigureAwait(false);
        return ParseResult(data);
    }

    public static CashTransferResult ParseResult(JsonElement data)
    {
        var replayed = CashTransferJson.Bool(data, "replayed") == true;
        var row = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("transfer", out var t) ? t : data;
        return new CashTransferResult(CashTransfer.Parse(row), replayed);
    }

    public static string VoidPath(string id) => Root + Uri.EscapeDataString(id.Trim()) + "/void/";

    public async Task VoidAsync(string id, string reason, CancellationToken ct = default)
    {
        // Повтор той же отмены после обрыва уходит с тем же ключом (MoneyRequestKeys по подписи запроса — путь содержит «transfer»).
        await _api.RequestAsync(HttpMethod.Post, VoidPath(id), new Dictionary<string, object?> { ["reason"] = (reason ?? "").Trim() }, null, ct, Timeout).ConfigureAwait(false);
    }
}

internal static class CashTransferJson
{
    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? (v.ToString() ?? "").Trim() : "";

    internal static bool? Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    internal static decimal? Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
            return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var p))
            return p;
        return null;
    }

    /// <summary>Ссылка на кассу: строка/число id или объект {id, name}.</summary>
    internal static string RefId(JsonElement x, string name)
    {
        if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object)
            return Str(v, "id");
        var s = Str(x, name);
        return s.Length > 0 ? s : Str(x, name + "_id");
    }

    internal static string RefName(JsonElement x, string name)
    {
        if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object)
        {
            var n = Str(v, "name");
            if (n.Length > 0)
                return n;
        }
        foreach (var field in new[] { name + "_name", name + "_display", name + "_title" })
            if (Str(x, field) is { Length: > 0 } s)
                return s;
        return "";
    }

    internal static CashTransferShift? ParseShift(JsonElement x)
    {
        var id = Str(x, "id");
        if (id.Length == 0)
            id = Str(x, "uuid");
        if (id.Length == 0)
            return null;
        var who = new[] { "cashier_display", "user_display", "cashier_name", "cashier" }.Select(f => Str(x, f)).FirstOrDefault(s => s.Length > 0) ?? "";
        var opened = SupplierApiService.Date(Str(x, "opened_at"));
        var label = string.Join(" · ", new[] { who, opened is { } o ? o.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) : "" }.Where(s => s.Length > 0));
        if (label.Length == 0)
            label = CashTransferText.ShiftWord + " " + (id.Length > 8 ? id[..8] : id);
        return new CashTransferShift(id, RefId(x, "cashbox"), label, Num(x, "expected_cash"));
    }
}

/// <summary>Надписи окна переводов (5 языков).</summary>
public static class CashTransferText
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);
    private static string Som => T("сом", "сом", "som", "som", "so'm");
    private static string M(decimal v) => MoneyText.Amount(v) + " " + Som;

    public static string Title => T("Перевод денег", "Акча которуу", "Money transfer", "Para transferi", "Pul o'tkazish");
    public static string HistoryTitle => T("Переводы между кассами", "Кассалар ортосундагы которуулар", "Transfers between cash desks", "Kasalar arası transferler", "Kassalar orasidagi o'tkazmalar");
    public static string Subtitle => T("Перевод не прибыль: в отчёте смены это внесение или изъятие.", "Которуу пайда эмес: смена отчётунда бул салуу же алуу.",
        "A transfer is not profit: in the shift report it is a cash in or cash out.", "Transfer kâr değildir: vardiya raporunda para girişi veya çıkışıdır.", "O'tkazma foyda emas: smena hisobotida bu kirim yoki chiqim.");
    public static string From => T("Откуда", "Кайдан", "From", "Nereden", "Qayerdan");
    public static string To => T("Куда", "Кайда", "To", "Nereye", "Qayerga");
    public static string Amount => T("Сумма", "Сумма", "Amount", "Tutar", "Summa");
    public static string Comment => T("Комментарий", "Комментарий", "Comment", "Açıklama", "Izoh");
    public static string Shift => T("Смена", "Смена", "Shift", "Vardiya", "Smena");
    public static string ShiftWord => T("Смена", "Смена", "Shift", "Vardiya", "Smena");
    public static string Send => T("Перевести", "Которуу", "Transfer", "Transfer et", "O'tkazish");
    public static string SendAgain => T("Повторить отправку", "Кайра жөнөтүү", "Send again", "Yeniden gönder", "Qayta yuborish");
    // 2026-12-26 (аудит кассы, п.3): незавершённый перевод (ответа сервера не было) — при новом открытии окна только «повторить тем же ключом».
    public static string RepeatSame => T("Повторить тот же перевод", "Ошол эле которууну кайталоо", "Repeat the same transfer", "Aynı transferi tekrarla", "Xuddi shu o'tkazmani takrorlash");
    public static string UnfinishedNote(decimal amount) => T(
        $"Прошлый перевод на {MoneyText.Amount(amount)} сом не подтверждён сервером. Повторите его — второго перевода не будет.",
        $"Мурунку {MoneyText.Amount(amount)} сом которуу сервер тарабынан ырасталган жок. Аны кайталаңыз — экинчи которуу болбойт.",
        $"The previous transfer of {MoneyText.Amount(amount)} som was not confirmed by the server. Repeat it — there will be no second transfer.",
        $"Önceki {MoneyText.Amount(amount)} som transferi sunucu tarafından onaylanmadı. Tekrarlayın — ikinci transfer olmaz.",
        $"Oldingi {MoneyText.Amount(amount)} so'mlik o'tkazma server tomonidan tasdiqlanmadi. Uni takrorlang — ikkinchi o'tkazma bo'lmaydi.");
    public static string CloseWhileSending => T(
        "Перевод ещё отправляется. Закрыть окно? Он не потеряется: при следующем открытии его можно повторить, второго перевода не будет.",
        "Которуу дагы эле жөнөтүлүүдө. Терезени жабасызбы? Ал жоголбойт: кийинки ачканда аны кайталоого болот, экинчи которуу болбойт.",
        "The transfer is still being sent. Close the window? It will not be lost: next time you can repeat it, there will be no second transfer.",
        "Transfer hâlâ gönderiliyor. Pencere kapatılsın mı? Kaybolmaz: bir dahaki açılışta tekrarlayabilirsiniz, ikinci transfer olmaz.",
        "O'tkazma hali yuborilmoqda. Oynani yopasizmi? U yo'qolmaydi: keyingi ochilishda uni takrorlash mumkin, ikkinchi o'tkazma bo'lmaydi.");
    public static string Cancel => T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");
    public static string Close => T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");
    public static string NewTransfer => T("Новый перевод", "Жаңы которуу", "New transfer", "Yeni transfer", "Yangi o'tkazma");
    public static string History => T("История переводов", "Которуулардын тарыхы", "Transfer history", "Transfer geçmişi", "O'tkazmalar tarixi");
    public static string VoidButton => T("Отменить", "Жокко чыгаруу", "Cancel it", "İptal et", "Bekor qilish");
    public static string Reverse => T("Сделать обратный перевод", "Тескери которуу жасоо", "Make a reverse transfer", "Ters transfer yap", "Teskari o'tkazma qilish");
    public static string ToSafe => T("Перевод в сейф", "Сейфке которуу", "Transfer to safe", "Kasaya (seyfe) transfer", "Seyfga o'tkazish");
    public static string Loading => T("Загрузка…", "Жүктөлүүдө…", "Loading…", "Yükleniyor…", "Yuklanmoqda…");
    public static string Empty => T("Переводов за период нет.", "Мезгил ичинде которуулар жок.", "No transfers in this period.", "Bu dönemde transfer yok.", "Bu davrda o'tkazmalar yo'q.");
    public static string More => T("Показаны последние переводы — сузьте период, чтобы увидеть остальные.", "Акыркы которуулар көрсөтүлдү — калганын көрүү үчүн мезгилди кыскартыңыз.",
        "Showing the latest transfers — narrow the period to see the rest.", "Son transferler gösteriliyor — diğerleri için dönemi daraltın.", "Oxirgi o'tkazmalar ko'rsatildi — qolganini ko'rish uchun davrni qisqartiring.");
    public static string Voided => T("отменён", "жокко чыгарылды", "cancelled", "iptal edildi", "bekor qilingan");
    public static string AllCashboxes => T("Все кассы", "Бардык кассалар", "All cash desks", "Tüm kasalar", "Barcha kassalar");
    public static string Today => T("Сегодня", "Бүгүн", "Today", "Bugün", "Bugun");
    public static string Week => T("Неделя", "Апта", "Week", "Hafta", "Hafta");
    public static string Month => T("Месяц", "Ай", "Month", "Ay", "Oy");

    public static string Balance(decimal? v) => v is { } b
        ? T("На кассе по данным сервера: ", "Сервер боюнча кассада: ", "In the cash desk per the server: ", "Sunucuya göre kasada: ", "Server bo'yicha kassada: ") + M(b)
        : T("Остаток кассы сервер не прислал.", "Кассанын калдыгын сервер жиберген жок.", "The server did not send the cash desk balance.", "Sunucu kasa bakiyesini göndermedi.", "Server kassa qoldig'ini yubormadi.");

    public static string PickBoth => T("Выберите, откуда и куда переводить.", "Кайдан жана кайда которорун тандаңыз.", "Choose where from and where to.", "Nereden ve nereye olduğunu seçin.", "Qayerdan va qayerga ekanini tanlang.");
    public static string SameCashbox => T("Откуда и куда — одна и та же касса.", "Кайдан жана кайда — бир эле касса.", "From and to are the same cash desk.", "Nereden ve nereye aynı kasa.", "Qayerdan va qayerga — bir xil kassa.");
    public static string CashierNeedsShift => T("Перевод в сейф — только при открытой смене.", "Сейфке которуу — ачык смена учурунда гана.", "Transfer to the safe only while a shift is open.", "Kasaya transfer yalnızca vardiya açıkken.", "Seyfga o'tkazish faqat ochiq smenada.");
    public static string CashierOnlyOwnShift => T("Кассир переводит только из своей смены.", "Кассир өз сменасынан гана которот.", "A cashier transfers only from their own shift.", "Kasiyer yalnızca kendi vardiyasından transfer yapar.", "Kassir faqat o'z smenasidan o'tkazadi.");
    public static string CashierOnlySafe => T("Кассир переводит только в сейф.", "Кассир сейфке гана которот.", "A cashier transfers only to the safe.", "Kasiyer yalnızca kasaya (seyfe) transfer yapar.", "Kassir faqat seyfga o'tkazadi.");
    public static string NoSafe => T("У магазина нет кассы «Сейф». Владелец создаёт её на сайте NurCRM.", "Дүкөндө «Сейф» кассасы жок. Ээси аны NurCRM сайтында түзөт.",
        "The shop has no “Safe” cash desk. The owner creates it on the NurCRM website.", "Mağazada «Seyf» kasası yok. Sahibi NurCRM sitesinde oluşturur.", "Do'konda «Seyf» kassasi yo'q. Egasi uni NurCRM saytida yaratadi.");
    public static string AmountProblem => T("Введите сумму больше нуля.", "Нөлдөн чоң сумманы жазыңыз.", "Enter an amount above zero.", "Sıfırdan büyük bir tutar girin.", "Noldan katta summani kiriting.");
    public static string CommentRequired => T("Напишите комментарий: зачем перевод.", "Комментарий жазыңыз: эмне үчүн которуу.", "Write a comment: why the transfer.", "Açıklama yazın: transfer neden.", "Izoh yozing: o'tkazma nima uchun.");
    public static string VoidReasonPrompt => T("Причина отмены", "Жокко чыгаруунун себеби", "Reason for cancelling", "İptal nedeni", "Bekor qilish sababi");

    public static string Done(decimal amount, bool replayed) => replayed
        ? T("Этот перевод уже проведён раньше — второй раз деньги не переведены.", "Бул которуу мурда эле өткөрүлгөн — акча экинчи жолу которулган жок.",
            "This transfer was already made — the money was not moved a second time.", "Bu transfer zaten yapılmış — para ikinci kez aktarılmadı.", "Bu o'tkazma avval bajarilgan — pul ikkinchi marta o'tkazilmadi.")
        : T($"Переведено: {M(amount)}.", $"Которулду: {M(amount)}.", $"Transferred: {M(amount)}.", $"Aktarıldı: {M(amount)}.", $"O'tkazildi: {M(amount)}.");

    public static string Voided1 => T("Перевод отменён на обеих кассах.", "Которуу эки кассада тең жокко чыгарылды.", "The transfer is cancelled on both cash desks.", "Transfer iki kasada da iptal edildi.", "O'tkazma ikkala kassada ham bekor qilindi.");

    /// <summary>Вопрос владельцу/админу при 409 insufficient_funds.</summary>
    public static string InsufficientAsk(decimal? available) => available is { } a
        ? T($"На кассе только {M(a)}. Перевести всё равно?", $"Кассада {M(a)} гана бар. Баары бир которосузбу?", $"The cash desk has only {M(a)}. Transfer anyway?", $"Kasada yalnızca {M(a)} var. Yine de aktarılsın mı?", $"Kassada atigi {M(a)} bor. Baribir o'tkazilsinmi?")
        : T("На кассе меньше денег, чем сумма перевода. Перевести всё равно?", "Кассада которуу суммасынан аз акча бар. Баары бир которосузбу?", "The cash desk has less than the transfer amount. Transfer anyway?",
            "Kasada transfer tutarından az para var. Yine de aktarılsın mı?", "Kassada o'tkazma summasidan kam pul bor. Baribir o'tkazilsinmi?");

    public static string InsufficientCashier(decimal? available) => available is { } a
        ? T($"На кассе только {M(a)} — больше перевести нельзя.", $"Кассада {M(a)} гана бар — андан көп которууга болбойт.", $"The cash desk has only {M(a)} — you cannot transfer more.", $"Kasada yalnızca {M(a)} var — daha fazlası aktarılamaz.", $"Kassada atigi {M(a)} bor — undan ko'p o'tkazib bo'lmaydi.")
        : T("На кассе меньше денег, чем сумма перевода.", "Кассада которуу суммасынан аз акча бар.", "The cash desk has less than the transfer amount.", "Kasada transfer tutarından az para var.", "Kassada o'tkazma summasidan kam pul bor.");

    public static string Yes => T("Перевести всё равно", "Баары бир которуу", "Transfer anyway", "Yine de aktar", "Baribir o'tkazish");

    public static string PickShift(string side) => side == "to_shift"
        ? T("На кассе «Куда» открыто несколько смен — выберите, в какую смену.", "«Кайда» кассасында бир нече смена ачык — кайсы сменага экенин тандаңыз.", "Several shifts are open on the “To” cash desk — choose which one.", "«Nereye» kasasında birden çok vardiya açık — hangisi olduğunu seçin.", "«Qayerga» kassasida bir nechta smena ochiq — qaysi smenaga ekanini tanlang.")
        : T("На кассе «Откуда» открыто несколько смен — выберите, из какой смены.", "«Кайдан» кассасында бир нече смена ачык — кайсы сменадан экенин тандаңыз.", "Several shifts are open on the “From” cash desk — choose which one.", "«Nereden» kasasında birden çok vardiya açık — hangisi olduğunu seçin.", "«Qayerdan» kassasida bir nechta smena ochiq — qaysi smenadan ekanini tanlang.");

    public static string ShiftClosed => T("Смена этого перевода уже закрыта — отменить нельзя. Можно сделать обратный перевод.", "Бул которуунун сменасы жабылган — жокко чыгарууга болбойт. Тескери которуу жасаса болот.",
        "The shift of this transfer is already closed — it cannot be cancelled. You can make a reverse transfer.", "Bu transferin vardiyası kapandı — iptal edilemez. Ters transfer yapabilirsiniz.", "Bu o'tkazmaning smenasi yopilgan — bekor qilib bo'lmaydi. Teskari o'tkazma qilish mumkin.");

    public static string ReverseComment(CashTransfer t) => T("Обратный перевод", "Тескери которуу", "Reverse transfer", "Ters transfer", "Teskari o'tkazma")
        + (t.CreatedAt is { } d ? " " + d.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "");

    public static string Unknown => T("Ответ сервера не дошёл — перевод мог пройти. Нажмите «Повторить отправку»: тот же перевод второй раз не проведётся.",
        "Сервердин жообу келген жок — которуу өтүшү мүмкүн. «Кайра жөнөтүү» басыңыз: ошол эле которуу экинчи жолу өтпөйт.",
        "The server's answer did not arrive — the transfer may have gone through. Press “Send again”: the same transfer will not be made twice.",
        "Sunucunun yanıtı gelmedi — transfer yapılmış olabilir. «Yeniden gönder»e basın: aynı transfer iki kez yapılmaz.",
        "Server javobi kelmadi — o'tkazma o'tgan bo'lishi mumkin. «Qayta yuborish»ni bosing: shu o'tkazma ikki marta o'tmaydi.");

    public static string NoRights => T("Нет права на такой перевод. Кассир переводит только из своей смены в сейф.", "Мындай которууга укук жок. Кассир өз сменасынан сейфке гана которот.",
        "No right for this transfer. A cashier transfers only from their own shift to the safe.", "Bu transfer için yetki yok. Kasiyer yalnızca kendi vardiyasından kasaya (seyfe) transfer yapar.", "Bunday o'tkazmaga huquq yo'q. Kassir faqat o'z smenasidan seyfga o'tkazadi.");
    public static string NoVoidRights => T("Отменять переводы могут только владелец и администратор.", "Которууларды ээси жана администратор гана жокко чыгара алат.",
        "Only the owner and an administrator can cancel transfers.", "Transferleri yalnızca sahip ve yönetici iptal edebilir.", "O'tkazmalarni faqat egasi va administrator bekor qila oladi.");
    public static string NotFound => T("Касса или перевод не найдены — обновите список.", "Касса же которуу табылган жок — тизмени жаңыртыңыз.", "The cash desk or transfer was not found — refresh the list.", "Kasa veya transfer bulunamadı — listeyi yenileyin.", "Kassa yoki o'tkazma topilmadi — ro'yxatni yangilang.");
    public static string AlreadyVoided => T("Этот перевод уже отменён.", "Бул которуу мурда эле жокко чыгарылган.", "This transfer is already cancelled.", "Bu transfer zaten iptal edildi.", "Bu o'tkazma allaqachon bekor qilingan.");
    public static string Session => T("Вход истёк — войдите снова.", "Кирүү мөөнөтү бүттү — кайра кириңиз.", "The sign-in has expired — sign in again.", "Oturum süresi doldu — yeniden giriş yapın.", "Kirish muddati tugadi — qayta kiring.");
    public static string Rejected => T("Сервер не принял перевод. Проверьте суммы и кассы.", "Сервер которууну кабыл алган жок. Сумманы жана кассаларды текшериңиз.",
        "The server did not accept the transfer. Check the amount and the cash desks.", "Sunucu transferi kabul etmedi. Tutarı ve kasaları kontrol edin.", "Server o'tkazmani qabul qilmadi. Summa va kassalarni tekshiring.");

    /// <summary>Текст отказа для экрана (кроме вопросов insufficient_funds/shift_required — их окно задаёт само).</summary>
    public static string ErrorText(CashTransferError e) => e.Kind switch
    {
        CashTransferErrorKind.Unknown => Unknown,
        CashTransferErrorKind.SessionExpired => Session,
        CashTransferErrorKind.NoRights => NoRights,
        CashTransferErrorKind.NotFound => NotFound,
        CashTransferErrorKind.AlreadyVoided => AlreadyVoided,
        CashTransferErrorKind.ShiftClosed => ShiftClosed,
        CashTransferErrorKind.InsufficientFunds => InsufficientCashier(e.Available),
        CashTransferErrorKind.ShiftRequired => PickShift(e.ShiftSide ?? "from_shift"),
        _ => Rejected,
    };
}
