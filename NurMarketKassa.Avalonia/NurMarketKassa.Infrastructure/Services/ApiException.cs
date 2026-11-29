using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>Ошибка ответа API (аналог api_client.ApiError).</summary>
public class ApiException : Exception // 2026-11-11: не sealed — AmbiguousBarcodeException наследует (сохраняет все прежние проверки по ApiException/StatusCode)
{
    public int? StatusCode { get; }
    public JsonElement? Payload { get; }

    /// <summary>2026-11-28 (ответ Умара 28.11): заголовок Retry-After ответа (секунды; дата HTTP пересчитана в секунды). null — заголовка нет или клиент его не читал. Сейчас его читает
    /// запрос с заголовками (RequestWithHeadersAsync — оплата pos/checkout): 409 in_progress просит повторить через секунду.</summary>
    public int? RetryAfterHeaderSeconds { get; init; }

    public ApiException(string message, int? statusCode = null, JsonElement? payload = null)
        : base(message)
    {
        StatusCode = statusCode;
        Payload = payload;
    }
}
