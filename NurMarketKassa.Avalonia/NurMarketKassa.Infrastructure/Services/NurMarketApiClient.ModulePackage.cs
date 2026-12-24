using System.Net.Http;

namespace NurMarketKassa.Services;

/// <summary>2026-12-23 (ТЗ «Докачка модулей», раздел 4.3): запрос пакета модуля с Bearer-токеном ОБЩЕЙ цепочкой обработчиков клиента, но без места в очереди запросов
/// (длинная фоновая загрузка не должна занимать место, нужное продаже) и с чтением тела потоком (ResponseHeadersRead) — для докачки Range и процента на карточке.
/// Отдельный файл-часть: общий путь запросов кассы не тронут.</summary>
public sealed partial class NurMarketApiClient
{
    /// <summary>Абсолютный адрес на сервере NurCRM: относительный путь «api/…» или полный адрес того же хоста. Чужой хост — null (туда токен не уходит).</summary>
    internal Uri? ResolveOwnUri(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        url = url.Trim();
        var baseUri = BaseAddress;
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && (abs.Scheme == Uri.UriSchemeHttps || abs.Scheme == Uri.UriSchemeHttp))
            return string.Equals(abs.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) && abs.Port == baseUri.Port && abs.Scheme == baseUri.Scheme ? abs : null;
        var rel = url.TrimStart('/');
        if (!rel.StartsWith("api/", StringComparison.OrdinalIgnoreCase) || rel.Contains("..", StringComparison.Ordinal) || rel.Contains('?') || rel.Contains('#'))
            return null;
        return new Uri(baseUri, rel);
    }

    /// <summary>GET с токеном, заголовки без тела (поток читает вызывающий и закрывает ответ). Без токена — null.</summary>
    internal async Task<HttpResponseMessage?> SendModulePackageRequestAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(AccessToken))
            return null;
        ApplyBearerAuthorization(request);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, OutageCancelToken);
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
    }
}
