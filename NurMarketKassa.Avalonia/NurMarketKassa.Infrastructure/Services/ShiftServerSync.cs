using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-10-27 (аудит кассы, В-7, Н-14): закрытие смены на сервере из очереди (PendingShiftCloseStore) — одно место для
/// SyncService (фоновая очередь) и CashShiftService (открытие смены, когда сервер вернул ещё не закрытую). Повтор с округлением
/// сумм («не более 2 цифр после запятой») раньше умел только живой путь закрытия; очередь шла тем же POST без округления и
/// получала тот же отказ при каждой попытке — смена не закрывалась на сервере никогда.</summary>
public enum ShiftCloseOutcome
{
    /// <summary>Сервер принял закрытие.</summary>
    Closed,
    /// <summary>Сервер уже считает смену закрытой (закрыли на сайте / автозакрытие) — очередь по ней не нужна.</summary>
    AlreadyClosed,
    /// <summary>Сервер не принял (сеть, 5xx, отказ) — попробуем позже.</summary>
    Failed,
}

public static class ShiftCloseRetry
{
    public static bool IsAlreadyClosed(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && (SaysShiftClosed(message)
            || message.Contains("не найден", StringComparison.OrdinalIgnoreCase));

    /// <summary>2026-12-10 (жалоба бэкенда: закрытие смены, которую сервер уже закрыл — в полночь или по таймауту 24 ч, — повторялось каждые секунды, 400 ~3000 раз в день): прямые признаки
    /// «смена уже не открыта» в тексте ответа. «Не найден» сюда НЕ входит: «Касса не найдена» не значит, что смена закрыта — такие ответы сверяются со списком открытых смен (См-6).</summary>
    /// <remarks>2026-12-28 (аудит денег/остатков, п. 6): раньше хватало ОТДЕЛЬНЫХ слов «закрыт» / «already» / «closed» — ложные срабатывания: «… with this source id already exists»
    /// (дубликат, т. е. операция УЖЕ записана) и «Касса закрыта» считались «смена закрыта», и внесения/изъятия всей смены вставали навсегда.
    /// Теперь — только фразы про СМЕНУ: «смена (уже) закрыта», «смена не открыта», «нет открытой смены», «shift (is/already) closed», «shift is not open», «no open shift» и коды в тексте.</remarks>
    internal static bool SaysShiftClosed(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && (ShiftClosedPhrase.IsMatch(message)
            || message.Contains("shift_not_open", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no_open_shift", StringComparison.OrdinalIgnoreCase)
            || message.Contains("shift_closed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("shift_already_closed", StringComparison.OrdinalIgnoreCase));

    // 2026-12-28 (п. 6): «смен…» и в пределах одной части фразы (без точки/запятой) «закрыт(а/о/ы)» или «не открыт(а/о/ы)» — «закрытия» (сумма закрытия) не в счёт;
    // «нет открытой смены»; по-английски — «shift … closed / not open», «no open shift».
    private static readonly System.Text.RegularExpressions.Regex ShiftClosedPhrase = new(
        @"смен\w*[^.!?\n,;:]{0,30}?(?:закрыт[аоы]?|не\s+открыт[аоы]?)\b|нет\s+открыт\w*\s+смен|\bshift\b[^.!?\n,;:]{0,30}?\b(?:closed|not\s+open(?:ed)?)\b|\bno\s+open(?:ed)?\s+shifts?\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>2026-12-10: ответ на закрытие смены — отказ 400/404 (смена не принимает закрытие). 429/5xx/сеть сюда не входят — они повторяются с паузой как раньше.</summary>
    internal static bool IsCloseRefusalOfMissingShift(ApiException ex) =>
        ex.StatusCode is 400 or 404;

    /// <summary>2026-12-10: в ответе есть прямой признак «смена закрыта» — в тексте или в коде тела (код надёжнее текста на любом языке).</summary>
    internal static bool HasClosedMarker(ApiException ex)
    {
        // 2026-12-10 (ответ Умара, уже в бою): закрытие закрытой смены — 400 code "shift_already_closed"; нет открытой смены — code "shift_closed".
        // Есть code — решаем только по нему: текст другой ошибки («неверная сумма закрытия») не должен выкинуть закрытие из очереди.
        if (ServerCode(ex) is { } code)
            // 2026-12-26 (логи сервера: close/ смены, закрытой в ноябре, — 401 раз за день, ответ 400): и короткие коды already_closed / shift_is_closed / closed —
            // раньше любой другой код ответа решал «не закрыта», и запись очереди жила, пока список открытых смен не ответит.
            // 2026-12-27 (бэкенд подтвердил): точный ответ на закрытие закрытой смены — 400 code "shift_already_closed" (+ closed_at, close_reason); короткие коды — запасные.
            return code is "shift_already_closed" or "shift_closed" or "shift_not_open" or "no_open_shift" or "already_closed" or "shift_is_closed" or "closed";
        if (SaysShiftClosed(ex.Message))
            return true;
        try
        {
            if (ex.Payload is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } p)
            {
                // Только коды (не слова): «закрытия» в тексте проверки суммы не должно считаться «смена закрыта».
                var raw = p.GetRawText();
                return raw.Contains("shift_closed", StringComparison.OrdinalIgnoreCase) || raw.Contains("shift_not_open", StringComparison.OrdinalIgnoreCase)
                       || raw.Contains("no_open_shift", StringComparison.OrdinalIgnoreCase) || raw.Contains("already_closed", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (InvalidOperationException)
        {
            // тело не читается — судим по тексту
        }

        return false;
    }

    /// <summary>2026-12-10: поле "code" в теле ответа сервера (или null, если его нет).</summary>
    internal static string? ServerCode(ApiException ex)
    {
        try
        {
            return ex.Payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()?.Trim().ToLowerInvariant()
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>2026-10-27 (ревью, См-6): «не найден» в тексте (например, 400 «Касса не найдена») не значит, что смена закрыта: запись очереди
    /// снималась, а смена на сервере оставалась открытой до автозакрытия без пересчёта кассира. Слова «закрыт»/«already» — прямое «уже закрыта»;
    /// только «не найден» — сверяем по списку открытых смен: смена там есть (или список не получили) — закрытие не принято, Failed.</summary>
    private static async Task<ShiftCloseOutcome> ClassifyAlreadyClosedAsync(IShiftApiService api, string shiftId, string? message, CancellationToken ct, bool codeSaysClosed = false)
    {
        if (codeSaysClosed || SaysShiftClosed(message)) // 2026-12-10: прямой признак «закрыта» (текст или код в теле) — без сверки со списком
            return ShiftCloseOutcome.AlreadyClosed;

        try
        {
            var open = await api.ConstructionShiftsListAsync(true, ct).ConfigureAwait(false);
            if (CashShiftService.FindShiftById(open, shiftId) is not null)
            {
                // 2026-12-26 (логи сервера): список мог прийти без фильтра status=open — карточка смены решает точнее.
                if (await CardSaysClosedAsync(api, shiftId, ct).ConfigureAwait(false) == true)
                    return ShiftCloseOutcome.AlreadyClosed;
                PosLogger.Log($"Закрытие смены {shiftId} из очереди: ответ «{message}», но смена в списке открытых — закрытие не принято, повторю позже.", "SHIFT");
                return ShiftCloseOutcome.Failed;
            }

            return ShiftCloseOutcome.AlreadyClosed;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // 2026-12-26 (логи сервера): список открытых смен не получен (например, у кассира нет права смотреть смены) — спрашиваем карточку смены.
            if (await CardSaysClosedAsync(api, shiftId, ct).ConfigureAwait(false) == true)
                return ShiftCloseOutcome.AlreadyClosed;
            PosLogger.Log($"Закрытие смены {shiftId} из очереди: список открытых смен не получен ({ex.Message}) — запись остаётся.", "SHIFT");
            return ShiftCloseOutcome.Failed;
        }
    }

    /// <summary>2026-12-26 (логи сервера: close/ для смены, закрытой ещё в ноябре, 401 раз за день): карточка смены (GET construction/shifts/{id}/) — закрыта ли она.
    /// null — карточку не получили или по ней не понять.</summary>
    private static async Task<bool?> CardSaysClosedAsync(IShiftApiService api, string shiftId, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            var card = await api.ConstructionShiftGetAsync(shiftId, cts.Token).ConfigureAwait(false);
            var closed = CardSaysClosed(card);
            if (closed == true)
                PosLogger.Log($"Закрытие смены {shiftId} из очереди: по карточке сервера смена уже закрыта.", "SHIFT");
            return closed;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>2026-12-26: карточка смены говорит «закрыта» — status closed или заполнено closed_at; «открыта» — status open; иначе null.</summary>
    internal static bool? CardSaysClosed(JsonElement card)
    {
        if (card.ValueKind != JsonValueKind.Object)
            return null;
        if (card.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String)
        {
            var s = (st.GetString() ?? "").Trim().ToLowerInvariant();
            if (s is "closed" or "auto_closed")
                return true;
            if (s == "open")
                return false;
        }
        if (card.TryGetProperty("closed_at", out var ca) && ca.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ca.GetString()))
            return true;
        return null;
    }

    /// <summary>2026-12-26 (логи сервера): постоянный отказ закрытия (4xx, не 408/429) — повторять его каждые 10 минут бессмысленно, пауза растёт до часов.</summary>
    internal static bool IsPermanentRefusal(int? status) => status is >= 400 and < 500 and not 401 and not 408 and not 429;

    /// <summary>2026-12-26 (логи сервера): то же, что <see cref="CloseAsync"/>, и код ответа сервера последнего отказа (null — сеть/таймаут/успех).</summary>
    public static async Task<(ShiftCloseOutcome Outcome, string? Error, int? Status)> CloseDetailedAsync(
        IShiftApiService api, string shiftId, string? closingCash, CancellationToken ct)
    {
        int? status = null;
        var (outcome, error) = await CloseCoreAsync(api, shiftId, closingCash, ct, s => status = s).ConfigureAwait(false);
        return (outcome, error, outcome == ShiftCloseOutcome.Failed ? status : null);
    }

    public static Task<(ShiftCloseOutcome Outcome, string? Error)> CloseAsync(
        IShiftApiService api, string shiftId, string? closingCash, CancellationToken ct) =>
        CloseCoreAsync(api, shiftId, closingCash, ct, null);

    private static async Task<(ShiftCloseOutcome Outcome, string? Error)> CloseCoreAsync(
        IShiftApiService api, string shiftId, string? closingCash, CancellationToken ct, Action<int?>? reportStatus)
    {
        try
        {
            await api.ConstructionShiftCloseAsync(shiftId, closingCash, null, ct).ConfigureAwait(false);
            return (ShiftCloseOutcome.Closed, null);
        }
        catch (ApiException ex) when (CashShiftService.LooksLikeDecimalPlacesError(ex.Message))
        {
            reportStatus?.Invoke(ex.StatusCode); // 2026-12-26
            // Тот же повтор с округлением, что и при живом закрытии (CashShiftService.CloseShiftAsync).
            PosLogger.Log($"Закрытие смены {shiftId} из очереди отклонено из-за лишних знаков в суммах сервера — повтор с округлением.", "SHIFT");
            var rounded = await CashShiftService.BuildRoundedTotalsAsync(api, shiftId, ct).ConfigureAwait(false);
            if (rounded.Count == 0)
                return (ShiftCloseOutcome.Failed, ex.Message);
            try
            {
                await api.ConstructionShiftCloseAsync(shiftId, closingCash, rounded, ct).ConfigureAwait(false);
                return (ShiftCloseOutcome.Closed, null);
            }
            catch (ApiException retry) when (IsCloseRefusalOfMissingShift(retry)) // 2026-12-10: любой 400/404 без «не принято по суммам» — сверка со списком открытых смен
            {
                reportStatus?.Invoke(retry.StatusCode); // 2026-12-26
                return (await ClassifyAlreadyClosedAsync(api, shiftId, ServerCode(retry) is null ? retry.Message : null, ct, HasClosedMarker(retry)).ConfigureAwait(false), retry.Message);
            }
            catch (Exception retry) when (!(retry is OperationCanceledException && ct.IsCancellationRequested))
            {
                reportStatus?.Invoke((retry as ApiException)?.StatusCode); // 2026-12-26
                return (ShiftCloseOutcome.Failed, retry.Message);
            }
        }
        catch (ApiException ex) when (IsCloseRefusalOfMissingShift(ex))
        {
            // Смену закрыли где-то ещё (например, в веб-панели) — очередь об этом не знает.
            // 2026-12-10: раньше 400/404 с неузнанным текстом возвращал «не принято» и закрытие повторялось бесконечно. Теперь: известный признак «закрыта» (текст/код) — закрыта;
            // иначе сверяем со списком открытых смен: смены там нет — сервер её уже закрыл; есть (или список не получили) — закрытие не принято, повторим с паузой.
            reportStatus?.Invoke(ex.StatusCode); // 2026-12-26
            return (await ClassifyAlreadyClosedAsync(api, shiftId, ServerCode(ex) is null ? ex.Message : null, ct, HasClosedMarker(ex)).ConfigureAwait(false), ex.Message);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested)) // 2026-10-27: таймаут HttpClient без отмены вызывающего — обычный сбой
        {
            reportStatus?.Invoke((ex as ApiException)?.StatusCode); // 2026-12-26
            return (ShiftCloseOutcome.Failed, ex.Message);
        }
    }
}

/// <summary>2026-10-27 (аудит кассы, С-11): «открыть смену» у сервера идемпотентно — если смена кассира уже открыта, он отдаёт её, а
/// не новую, с прежними opening_cash и opened_at. Касса показывала в шапке введённую сумму, а у сервера была другая.</summary>
public static class ShiftOpenResponse
{
    /// <summary>Запас на разницу часов кассы и сервера: смена, открытая секунды назад, «продолженной» не считается.</summary>
    public static readonly TimeSpan FreshWindow = TimeSpan.FromMinutes(3);

    /// <summary>Resumed — сервер вернул смену, открытую раньше этого нажатия (по opened_at старше окна или по другой начальной
    /// сумме). ServerOpening/OpenedAt — как у сервера (местное время), если он их прислал.</summary>
    public static (bool Resumed, decimal? ServerOpening, DateTime? OpenedAtLocal) Classify(JsonElement response, decimal entered, DateTimeOffset now)
    {
        var body = response;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("shift", out var inner) && inner.ValueKind == JsonValueKind.Object)
            body = inner;
        if (body.ValueKind != JsonValueKind.Object)
            return (false, null, null);

        decimal? serverOpening = null;
        if (body.TryGetProperty("opening_cash", out var oc))
        {
            var text = oc.ValueKind == JsonValueKind.String ? oc.GetString() : oc.ValueKind == JsonValueKind.Number ? oc.GetRawText() : null;
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                serverOpening = parsed;
        }

        DateTime? openedLocal = null;
        var old = false;
        if (body.TryGetProperty("opened_at", out var oa) && oa.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(oa.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var opened))
        {
            openedLocal = opened.LocalDateTime;
            old = now - opened > FreshWindow;
        }

        var differentAmount = serverOpening is { } so && Math.Abs(so - entered) > 0.005m;
        return (old || differentAmount, serverOpening, openedLocal);
    }
}
