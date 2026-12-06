using System.Globalization;

namespace NurMarketKassa.Services;

// 2026-12-05 (владелец: «все где есть такие отображение номеров сделай нормальными!»): понятные подписи там, где имени или номера нет, а раньше
// выводился служебный номер (UUID) или его обрезок. Только для показа и печати. Имена сотрудников — StaffNames.

public static class ReadableNames
{
    /// <summary>«Смена от 05.12 14:20» — две смены за день различаются временем открытия; время неизвестно — просто «Смена».</summary>
    public static string Shift(DateTime? openedLocal)
    {
        if (openedLocal is not { } at || at == default)
            return Tr.T("Смена", "Смена", "Shift", "Vardiya", "Smena");
        var date = Moment(at);
        return Tr.T($"Смена от {date}", $"{date} сменасы", $"Shift of {date}", $"{date} vardiyası", $"{date} smenasi");
    }

    /// <summary>Вместо номера чека или документа: «без номера · 05.12 14:20 · 58,50 сом» (что известно).</summary>
    public static string NoNumber(DateTime? atLocal = null, decimal? sum = null)
    {
        var text = Tr.T("без номера", "номери жок", "no number", "numarasız", "raqamsiz");
        if (atLocal is { } at && at != default)
            text += " · " + Moment(at);
        if (sum is { } money)
            text += " · " + MoneyText.Som(money);
        return text;
    }

    public static string Till(string? name) => StaffNames.Clean(name) ?? Tr.T("Касса без названия", "Аты жок касса", "Unnamed till", "Adsız kasa", "Nomsiz kassa");

    /// <summary>Название кассы: из ответа; иначе из списка касс сервера по номеру; нет связи или кассы в списке — «Касса без названия».</summary>
    public static async Task<string> TillAsync(Api.IShiftApiService api, string? name, string? cashboxId, CancellationToken ct)
    {
        if (StaffNames.Clean(name) is { } given)
            return given;
        try
        {
            var list = await api.ConstructionCashboxesListAsync(ct).ConfigureAwait(false);
            return Till(CartDisplayHelper.ListCashboxes(list).FirstOrDefault(c => string.Equals(c.Id, cashboxId, StringComparison.OrdinalIgnoreCase)).DisplayName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            return Till(null);
        }
    }

    public static string Product(string? name) => StaffNames.Clean(name) ?? Tr.T("Товар без названия", "Аты жок товар", "Unnamed product", "Adsız ürün", "Nomsiz mahsulot");

    /// <summary>Название товара по номеру: из ответа, иначе из своего каталога; нигде нет — «Товар без названия» (обычная строка вместо номера остаётся как есть).</summary>
    public static string ProductById(string? productId, string? name = null)
    {
        if (StaffNames.Clean(name) is { } given)
            return given;
        if (!string.IsNullOrWhiteSpace(productId))
        {
            try
            {
                if (StaffNames.Clean(CatalogCacheService.FindProductById(productId)?.Title) is { } title)
                    return title;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* каталог не готов — подпись ниже */ }
        }
        return Product(string.IsNullOrWhiteSpace(name) ? productId : name);
    }

    public static string Warehouse(string? name) => StaffNames.Clean(name) ?? Tr.T("Склад без названия", "Аты жок кампа", "Unnamed warehouse", "Adsız depo", "Nomsiz ombor");

    public static string Supplier(string? name) =>
        StaffNames.Clean(name) ?? Tr.T("Поставщик без названия", "Аты жок жеткирүүчү", "Unnamed supplier", "Adsız tedarikçi", "Nomsiz yetkazib beruvchi");

    private static string Moment(DateTime at) => at.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
}
