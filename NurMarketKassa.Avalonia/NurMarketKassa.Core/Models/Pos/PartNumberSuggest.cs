using NurMarketKassa.Core.Application;

namespace NurMarketKassa.Models.Pos;

/// <summary>2026-11-28: что нашли по каталожному номеру — тот же товар компании или аналог.</summary>
public enum PartSuggestKind
{
    /// <summary>Номер — основной (артикул / каталожный) у товара компании: «такой товар уже есть».</summary>
    SameProduct,
    /// <summary>Номер у товара компании в OEM или кросс-номерах (или набран в поле OEM): другой товар, но с общим номером.</summary>
    Analog,
}

/// <summary>2026-11-28: подсказка «Найдено: название · марка» для карточки нового товара сферы «Автозапчасти». Данные берутся из товара компании, у которого номер совпал.</summary>
public sealed class PartSuggestion
{
    public PartSuggestKind Kind { get; init; }
    public CatalogProductTileVm Product { get; init; } = null!;
    /// <summary>Номер, по которому нашли (нормализованный, <see cref="PartNumbers.Norm"/>).</summary>
    public string Number { get; init; } = "";
    /// <summary>Где у найденного товара стоит этот номер: part — артикул/каталожный, oem, cross.</summary>
    public string Via { get; init; } = "";
    public string Name => Product.Title;
    public string Brand { get; init; } = "";
    public string Category { get; init; } = "";
    public List<string> Oem { get; init; } = new();
    public List<string> Cross { get; init; } = new();
    public List<string> Fits { get; init; } = new();
}

/// <summary>
/// 2026-11-28 (владелец, «Автозапчасти»: «добавление товара по каталожным номерам — как при сканере сразу выходили название и марка»):
/// поиск среди товаров компании по номеру, набранному/отсканированному/вставленному в «Каталожный номер» или «OEM» новой карточки. Чистая функция по каталогу памяти —
/// работает без сети (каталог кассы держится на этом компьютере). Номер сравнивается целиком после <see cref="PartNumbers.Norm"/> (пробелы, дефисы, слэши, регистр, кириллица,
/// похожая на латиницу) — «0 986-452 041», «0986452041» и «0986452041» кириллицей одинаково; вторая попытка — нестрогая (буква O ↔ цифра 0), с меньшим приоритетом.
/// Вхождение и начало номера НЕ считаются совпадением: подсказка «найдено» не должна ошибаться на коротком запросе.
/// </summary>
public static class PartNumberSuggest
{
    /// <summary>Короче этого (после очистки) номер не ищем: «123» совпадёт с чем угодно.</summary>
    public const int MinLength = 3;
    private const int MaxQueries = 8;

    /// <summary>Нормализованные номера из набранного. <paramref name="asMainNumber"/> — поле «Каталожный номер»: весь текст — ОДИН номер («FDB 1234» остаётся номером, как его хранит карточка:
    /// <see cref="PartNumbers.Norm"/>); иначе поле «OEM»: несколько номеров через запятую / строки, название бренда в начале строки отбрасывается (<see cref="PartNumbers.ParseList"/>, как при сохранении).
    /// Без повторов; короче <see cref="MinLength"/> и без цифр — отброшены.</summary>
    public static List<string> Queries(IEnumerable<string?> typed, bool asMainNumber)
    {
        var result = new List<string>();
        foreach (var raw in typed)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var numbers = asMainNumber ? new List<string> { PartNumbers.Norm(raw) } : PartNumbers.ParseList(raw);
            foreach (var n in numbers)
            {
                if (n.Length >= MinLength && n.Any(char.IsDigit) && !result.Contains(n, StringComparer.Ordinal))
                    result.Add(n);
                if (result.Count >= MaxQueries)
                    return result;
            }
        }
        return result;
    }

    /// <summary>Найти товары компании с этим номером. <paramref name="asMainNumber"/> — номер набран в поле «Каталожный номер» (совпадение с основным номером чужого товара = тот же товар);
    /// иначе (поле OEM) любое совпадение — аналог. <paramref name="ownNumber"/> — собственный каталожный номер карточки (в кросс-номера аналога не кладётся).
    /// <paramref name="brandOf"/> — бренд товара, пока каталог не дочитал карточку (журнал импорта прайса).</summary>
    public static List<PartSuggestion> Find(IEnumerable<string?> typed, IEnumerable<CatalogProductTileVm> catalog, bool asMainNumber,
        string? ownNumber = null, int max = 3, Func<string, string?>? brandOf = null)
    {
        var queries = Queries(typed, asMainNumber);
        var result = new List<(PartSuggestion Suggestion, int Strictness)>();
        if (queries.Count == 0)
            return new List<PartSuggestion>();
        var loose = queries.Select(PartNumbers.Loose).ToList();
        var own = PartNumbers.Norm(ownNumber);

        foreach (var p in catalog)
        {
            if (string.IsNullOrWhiteSpace(p.Id))
                continue;
            var article = PartNumbers.Norm(p.Article);
            var info = p.Part;
            (PartSuggestKind Kind, string Via, string Number, int Strictness)? best = null;
            for (var i = 0; i < queries.Count; i++)
            {
                var q = queries[i];
                var hit = Match(p, article, info, q, loose[i], asMainNumber);
                if (hit is { } h && (best is null || h.Strictness < best.Value.Strictness || (h.Strictness == best.Value.Strictness && h.Kind < best.Value.Kind)))
                    best = h;
            }
            if (best is not { } b)
                continue;

            var brand = (p.Brand ?? "").Trim();
            if (brand.Length == 0)
                brand = brandOf?.Invoke(p.Id)?.Trim() ?? "";
            var oem = new List<string>(info?.Oem ?? new List<string>());
            var cross = new List<string>(info?.Cross ?? new List<string>());
            if (b.Kind == PartSuggestKind.Analog)
            {
                // Аналог: его собственный номер для нашей карточки — кросс-номер.
                foreach (var n in new[] { article, info?.PartNo ?? "" })
                    if (n.Length >= MinLength && n != own && !cross.Contains(n, StringComparer.Ordinal) && !oem.Contains(n, StringComparer.Ordinal))
                        cross.Add(n);
            }
            cross.RemoveAll(n => n == own);
            result.Add((new PartSuggestion
            {
                Kind = b.Kind, Product = p, Number = b.Number, Via = b.Via, Brand = brand, Category = (p.Category ?? "").Trim(),
                Oem = oem, Cross = cross, Fits = new List<string>(info?.Fits ?? new List<string>()),
            }, b.Strictness));
        }

        return result
            .OrderBy(x => x.Suggestion.Kind)
            .ThenBy(x => x.Strictness)
            .ThenBy(x => x.Suggestion.Product.Quantity > 0 ? 0 : 1)
            .ThenBy(x => x.Suggestion.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Suggestion)
            .Take(Math.Max(1, max))
            .ToList();
    }

    private static (PartSuggestKind Kind, string Via, string Number, int Strictness)? Match(CatalogProductTileVm p, string article, AutoPartInfo? info,
        string q, string qLoose, bool asMainNumber)
    {
        // Основной номер: артикул карточки и каталожный номер (part_no_norm).
        var mainBest = Best(info is null ? new[] { article } : new[] { article, info.PartNo }, q, qLoose);
        if (mainBest >= 0)
            return (asMainNumber ? PartSuggestKind.SameProduct : PartSuggestKind.Analog, "part", q, mainBest);
        if (info is null)
            return null;
        var oem = Best(info.Oem, q, qLoose);
        if (oem >= 0)
            return (PartSuggestKind.Analog, "oem", q, oem);
        var cross = Best(info.Cross, q, qLoose);
        return cross >= 0 ? (PartSuggestKind.Analog, "cross", q, cross) : null;
    }

    /// <summary>Лучшее совпадение запроса с набором номеров: 0 — целиком, 1 — только нестрого (O ↔ 0), -1 — нет.</summary>
    private static int Best(IEnumerable<string?> numbersNorm, string q, string qLoose)
    {
        var best = -1;
        foreach (var n in numbersNorm)
        {
            if (string.IsNullOrEmpty(n))
                continue;
            if (string.Equals(n, q, StringComparison.Ordinal))
                return 0;
            if (best < 0 && string.Equals(PartNumbers.Loose(n), qLoose, StringComparison.Ordinal))
                best = 1;
        }
        return best;
    }
}
