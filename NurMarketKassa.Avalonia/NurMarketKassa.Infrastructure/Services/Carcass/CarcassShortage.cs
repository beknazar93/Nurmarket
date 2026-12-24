using NurMarketKassa.Services;

namespace NurMarketKassa.Services;

/// <param name="PickedShort">Вес строки больше остатка выбранной туши (остаток известен).</param>
/// <param name="PickedLeftKg">Остаток выбранной туши, кг.</param>
/// <param name="AllShort">Остаток ВСЕХ открытых туш этого товара меньше веса строки (у всех остаток известен).</param>
/// <param name="TotalLeftKg">Сумма остатков открытых туш (только известные).</param>
public sealed record CarcassShortageResult(bool PickedShort, decimal? PickedLeftKg, bool AllShort, decimal TotalLeftKg);

/// <summary>
/// 2026-12-20 (ТЗ владельца, раздел 4): проверка нехватки туши ДО оплаты. Вес строки сравнивается с остатком <c>left</c> выбранной туши и с суммой остатков всех открытых туш товара.
/// Остаток берётся из кэша списка туш (он может отставать до 3 минут), поэтому это только предупреждение: окончательно решает сервер. Разбивки одной строки на несколько туш нет —
/// сервер отвечает 400 carcass_conflict на две строки одного товара с разными carcass_id. Деньги не считаются, только килограммы. Остаток неизвестен (сервер не прислал) — не предупреждаем.
/// </summary>
public static class CarcassShortage
{
    public static CarcassShortageResult Evaluate(decimal lineKg, IReadOnlyList<ServerCarcass> openCarcasses, ServerCarcass? picked)
    {
        if (lineKg <= 0m)
            return new CarcassShortageResult(false, picked?.RemainingKg, false, 0m);
        var pickedShort = picked?.RemainingKg is { } left && left < lineKg;
        var open = openCarcasses.Where(c => c.IsOpen).ToList();
        var total = open.Where(c => c.RemainingKg.HasValue).Sum(c => c.RemainingKg!.Value);
        var allKnown = open.Count > 0 && open.All(c => c.RemainingKg.HasValue);
        return new CarcassShortageResult(pickedShort, picked?.RemainingKg, allKnown && total < lineKg, total);
    }

    /// <summary>2026-12-21 (аудит): сколько кг каждой туши уже занято ДРУГИМИ строками чека (строка с выбранной тушей, любой товар) — вес всех таких строк списывается с одного остатка туши.</summary>
    public static IReadOnlyDictionary<string, decimal> ReservedByCarcass(IEnumerable<(string? CarcassId, decimal Kg)> otherLines)
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, kg) in otherLines)
            if (!string.IsNullOrWhiteSpace(id) && kg > 0m)
                map[id!] = map.GetValueOrDefault(id!) + kg;
        return map;
    }

    /// <summary>2026-12-21: остатки туш за вычетом уже занятого другими строками чека (не меньше нуля); остаток неизвестен — как есть.</summary>
    public static IReadOnlyList<ServerCarcass> WithReserved(IReadOnlyList<ServerCarcass> carcasses, IReadOnlyDictionary<string, decimal>? reserved)
    {
        if (reserved is null || reserved.Count == 0)
            return carcasses;
        return carcasses.Select(c => c.RemainingKg is { } left && reserved.TryGetValue(c.Id, out var taken) ? c with { RemainingKg = Math.Max(0m, left - taken) } : c).ToList();
    }

    /// <summary>«В чеке уже 7 кг».</summary>
    public static string ReservedText(decimal kg)
    {
        var v = MoneyText.Weight(kg, "0.###");
        return Tr.T($"в чеке уже {v} кг", $"чекте буга чейин {v} кг бар", $"{v} kg already in the receipt", $"fişte zaten {v} kg var", $"chekda allaqachon {v} kg bor");
    }

    /// <summary>«На туше №12 осталось 3,5 кг».</summary>
    public static string PickedShortText(string number, decimal leftKg)
    {
        var kg = MoneyText.Weight(leftKg, "0.###");
        return Tr.T($"На туше №{number} осталось {kg} кг", $"№{number} союшта {kg} кг калды", $"Carcass No. {number} has {kg} kg left",
            $"Karkas no. {number} üzerinde {kg} kg kaldı", $"№{number} tushada {kg} kg qoldi");
    }

    /// <summary>Подсказка под предупреждением: что делать.</summary>
    // 2026-12-22 (аудит, удобство): вместо «FIFO» — «по очереди прихода»
    public static string PickedShortHint() => Tr.T(
        "Выберите другую тушу. Если оставить эту, остаток строки спишется с других туш по очереди прихода.",
        "Башка союшту тандаңыз. Муну калтырсаңыз, сап калганы башка союштардан келген кезек боюнча чыгарылат.",
        "Choose another carcass. If you keep this one, the rest of the line is taken from other carcasses in delivery order.",
        "Başka bir karkas seçin. Bunu bırakırsanız satırın kalanı diğer karkaslardan giriş sırasıyla düşülür.",
        "Boshqa tushani tanlang. Buni qoldirsangiz, qatorning qolgani boshqa tushalardan kirim navbati bo'yicha chiqariladi.");

    /// <summary>Мягкое предупреждение: на всех открытых тушах не хватает.</summary>
    public static string AllShortText(decimal lineKg, decimal totalKg)
    {
        var need = MoneyText.Weight(lineKg, "0.###");
        var have = MoneyText.Weight(totalKg, "0.###");
        return Tr.T(
            // 2026-12-22 (аудит №2, Д-2): кассиру — без слова «сервер»
            $"Продаётся {need} кг, а на всех открытых тушах осталось {have} кг. Продажа может не пройти.",
            $"{need} кг сатылып жатат, ал эми бардык ачык союштарда {have} кг калды. Сатуу өтпөй калышы мүмкүн.",
            $"Selling {need} kg, but all open carcasses have only {have} kg left. The sale may not go through.",
            $"{need} kg satılıyor, ancak tüm açık karkaslarda yalnızca {have} kg kaldı. Satış gerçekleşmeyebilir.",
            $"{need} kg sotilmoqda, barcha ochiq tushalarda esa {have} kg qoldi. Sotuv o'tmasligi mumkin.");
    }

    public static string AnotherLabel() => Tr.T("Выбрать другую", "Башкасын тандоо", "Choose another", "Başkasını seç", "Boshqasini tanlash");

    public static string KeepLabel() => Tr.T("Оставить эту", "Муну калтыруу", "Keep this one", "Bunu bırak", "Buni qoldirish");
}
