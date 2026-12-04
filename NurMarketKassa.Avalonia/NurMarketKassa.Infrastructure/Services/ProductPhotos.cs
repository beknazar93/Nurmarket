using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Одно фото из галереи товара на сервере (ProductImage: id, image_url, is_primary, alt).</summary>
public sealed record ProductPhotoItem(string Id, string? Url, string? ThumbUrl, bool IsPrimary, string? Alt)
{
    /// <summary>Снимок обучения «умной камеры» мобилки (alt = nurmarket-ref) — главным такой не делаем.</summary>
    public bool IsCameraReference => string.Equals(Alt?.Trim(), "nurmarket-ref", StringComparison.OrdinalIgnoreCase);
}

/// <summary>2026-12-04 (задача 1.18.2 «Фото товара: удалить фото и сделать главным»; раньше из кассы можно было только добавить): галерея фото товара —
/// прочитать, сделать главным, удалить. Сервер: GET/POST products/{id}/images/, PATCH/DELETE products/{id}/images/{imageId}/.
/// После каждого изменения список перечитывается: показываем то, что на сервере на самом деле, а не то, что ожидали.</summary>
public static class ProductPhotos
{
    /// <summary>Разбор ответа: массив, страница DRF {results:[…]} или карточка товара {images:[…]}. Записи без id пропускаются — ими нельзя управлять.
    /// Порядок: главное первым, дальше — как отдал сервер.</summary>
    public static IReadOnlyList<ProductPhotoItem> Parse(JsonElement data, string? apiBaseUrl)
    {
        var array = data;
        if (data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("results", out var results))
                array = results;
            else if (data.TryGetProperty("images", out var images))
                array = images;
        }
        var list = new List<ProductPhotoItem>();
        if (array.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var id = Text(item, "id");
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var url = Absolute(Text(item, "image_url") ?? Text(item, "url") ?? Text(item, "image"), apiBaseUrl);
            var thumb = Absolute(Text(item, "image_thumb_url") ?? Text(item, "thumb_url") ?? Text(item, "thumbnail_url"), apiBaseUrl);
            var primary = item.TryGetProperty("is_primary", out var p) && p.ValueKind == JsonValueKind.True;
            list.Add(new ProductPhotoItem(id!, url, thumb, primary, Text(item, "alt")));
        }
        return list.OrderByDescending(x => x.IsPrimary).ToList();
    }

    public static async Task<IReadOnlyList<ProductPhotoItem>> LoadAsync(ICatalogApiService api, string productId, string? apiBaseUrl, CancellationToken ct = default) =>
        Parse(await api.ListProductImagesAsync(productId, ct).ConfigureAwait(false), apiBaseUrl);

    /// <summary>Сделать фото главным. Если сервер оставил главными два фото (вопрос бэкенду Ф-5), с прежних отметку снимаем сами.</summary>
    public static async Task<IReadOnlyList<ProductPhotoItem>> MakePrimaryAsync(ICatalogApiService api, string productId, string imageId, string? apiBaseUrl, CancellationToken ct = default)
    {
        await api.SetProductImagePrimaryAsync(productId, imageId, true, ct).ConfigureAwait(false);
        var list = await LoadAsync(api, productId, apiBaseUrl, ct).ConfigureAwait(false);
        var others = list.Where(x => x.IsPrimary && !SameId(x.Id, imageId)).ToList();
        if (others.Count == 0 || !list.Any(x => x.IsPrimary && SameId(x.Id, imageId)))
            return list;
        foreach (var other in others)
            await api.SetProductImagePrimaryAsync(productId, other.Id, false, ct).ConfigureAwait(false);
        return await LoadAsync(api, productId, apiBaseUrl, ct).ConfigureAwait(false);
    }

    /// <summary>Удалить фото. Удалили главное, а сервер не назначил новое — главным делаем следующее обычное фото (не снимок камеры), иначе плитка товара осталась бы без картинки.</summary>
    public static async Task<IReadOnlyList<ProductPhotoItem>> DeleteAsync(ICatalogApiService api, string productId, ProductPhotoItem photo, string? apiBaseUrl, CancellationToken ct = default)
    {
        await api.DeleteProductImageAsync(productId, photo.Id, ct).ConfigureAwait(false);
        var list = await LoadAsync(api, productId, apiBaseUrl, ct).ConfigureAwait(false);
        if (!photo.IsPrimary || list.Any(x => x.IsPrimary))
            return list;
        var next = list.FirstOrDefault(x => !x.IsCameraReference);
        if (next is null)
            return list;
        try
        {
            return await MakePrimaryAsync(api, productId, next.Id, apiBaseUrl, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Фото уже удалено — это главное; новое главное можно назначить кнопкой.
            PosLogger.Log($"Фото товара: после удаления главного новое главное не назначено ({ex.Message}).", "WARNING");
            return list;
        }
    }

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number && v.ToString() is { Length: > 0 } s ? s : null;

    private static string? Absolute(string? url, string? apiBaseUrl)
    {
        var u = url?.Trim();
        if (string.IsNullOrEmpty(u))
            return null;
        if (u.StartsWith("//", StringComparison.Ordinal))
            return "https:" + u;
        if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return u;
        return Uri.TryCreate((apiBaseUrl ?? "").TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) && Uri.TryCreate(baseUri, u.TrimStart('/'), out var absolute)
            ? absolute.ToString()
            : u;
    }
}
