using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-09-28, BE-11: запрос со своими заголовками. Обычный <see cref="RequestAsync"/>
/// заголовков не принимает, а новый адрес оплаты NurCRM (POST api/main/pos/checkout/) без
/// заголовка Idempotency-Key отвечает 400. Отдельный метод в отдельном файле, чтобы не трогать
/// общий путь запросов, которым пользуется вся касса. Повтор при 401 делает тот же
/// JwtBearerRefreshHandler и переносит заголовки в повторный запрос.</summary>
public sealed partial class NurMarketApiClient
{
    /// <summary>2026-11-01 (аудит 10 из 10, С-05): публичная обёртка — POST с заголовком Idempotency-Key для окон кассы
    /// (<see cref="RequestWithHeadersAsync"/> виден только этой сборке). Один ключ на одно намерение: повтор после обрыва
    /// сервер, знающий заголовок, не проведёт второй раз.</summary>
    public async Task<JsonElement> PostWithIdempotencyKeyAsync(string relativePath, object? jsonBody, string idempotencyKey,
        CancellationToken ct = default, TimeSpan? requestTimeout = null)
    {
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = idempotencyKey.Trim() };
        var (body, _) = await RequestWithHeadersAsync(HttpMethod.Post, relativePath, jsonBody, headers, ct, requestTimeout).ConfigureAwait(false);
        return body;
    }

    /// <summary>2026-11-28: Retry-After ответа в секундах (число или дата HTTP, вверх, не меньше 0); null — заголовка нет.</summary>
    internal static int? RetryAfterHeader(HttpResponseMessage resp)
    {
        var retryAfter = resp.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta)
            return Math.Max(0, (int)Math.Ceiling(delta.TotalSeconds));
        if (retryAfter?.Date is { } date)
            return Math.Max(0, (int)Math.Ceiling((date - DateTimeOffset.UtcNow).TotalSeconds));
        return null;
    }

    internal async Task<(JsonElement Body, int StatusCode)> RequestWithHeadersAsync(
        HttpMethod method,
        string relativePath,
        object? jsonBody,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken ct = default,
        TimeSpan? requestTimeout = null)
    {
        if (string.IsNullOrEmpty(AccessToken))
            throw new ApiException(AuthInvalidHintRu, 401);

        // 2026-10-04: + отмена при объявлении аварии (см. NurMarketApiClient._outageCancel).
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, OutageCancelToken);
        if (requestTimeout.HasValue)
            linked.CancelAfter(requestTimeout.Value);

        // 2026-11-03 (ревью В-1): место берём через AcquireSlotAsync — оплата (pos/checkout), проведение старых чеков, перемещения идут в быструю полосу (IsCritical/Foreground), а не в фоновую.
        var slot = await AcquireSlotAsync(linked.Token).ConfigureAwait(false);
        try
        {
            relativePath = ApiPathNormalizer.EnsureTrailingSlash(relativePath, method);
            using var req = new HttpRequestMessage(method, BuildUri(relativePath, null));
            ApplyBearerAuthorization(req);
            foreach (var (name, value) in headers)
                req.Headers.TryAddWithoutValidation(name, value);
            if (jsonBody is not null)
            {
                var json = JsonSerializer.Serialize(jsonBody, _jsonWrite);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var resp = await _http.SendAsync(req, linked.Token).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);

            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized && string.IsNullOrEmpty(RefreshToken))
                ExpireSession(relativePath); // 2026-10-30

            if (!resp.IsSuccessStatusCode)
            {
                var msg = resp.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? AuthInvalidHintRu
                    : ApiErrorParser.Parse(resp, text);
                throw new ApiException(msg, (int)resp.StatusCode, TryParse(text)) { RetryAfterHeaderSeconds = RetryAfterHeader(resp) }; // 2026-11-28: 409 in_progress — Retry-After: 1
            }

            OnlineContactTracker.RecordSuccess();

            // 2026-09-29: 200 с HTML/обрывком JSON — ApiException 502 (см. ParseSuccessBody): оплата
            // повторит тем же ключом идемпотентности, а не покажет кассиру ошибку разбора.
            return (ParseSuccessBody(text, relativePath), (int)resp.StatusCode);
        }
        finally
        {
            slot.Release();
        }
    }
}
