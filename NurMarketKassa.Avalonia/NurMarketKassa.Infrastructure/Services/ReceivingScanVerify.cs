using System.Globalization;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

// 2026-12-04 (видео клиента Umag, В11): правила «Сверки сканером» приёма товара — приход занесён по накладной, привезённое пропикивают и сравнивают.
// Чистые правила без окон (проверяются тестами); окно — PurchasesWindow.Receive.Verify.cs.

public enum ReceivingVerifyState
{
    /// <summary>Строка с количеством, ещё не сканировали.</summary>
    Waiting,
    Match,
    /// <summary>Отсканировано меньше, чем по накладной.</summary>
    Short,
    /// <summary>Отсканировано больше, чем по накладной.</summary>
    Over,
    /// <summary>Товара нет в накладной (количество 0), а его пропикали.</summary>
    Extra,
}

public readonly record struct ReceivingVerifySummary(int Total, int Matched, int Short, int Over, int Extra);

public static class ReceivingScanVerify
{
    private const double Eps = 0.0005;
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Строки, у которых этот штрихкод основной или дополнительный.</summary>
    public static List<ReceivingLineVm> ByCode(IEnumerable<ReceivingLineVm> lines, string code) =>
        lines.Where(l => Same(l.Barcode, code) || l.ExtraBarcodes.Any(e => Same(e.Barcode, code))).ToList();

    /// <summary>Какой строке одного товара засчитать скан: первой (по «№»), где ещё не набрано; всё набрано — первой не бонусной.</summary>
    public static ReceivingLineVm? Pick(IEnumerable<ReceivingLineVm> candidates)
    {
        var list = candidates.OrderBy(l => l.LineNo).ToList();
        return list.FirstOrDefault(l => l.Quantity - l.ScannedQty > Eps) ?? list.FirstOrDefault(l => !l.IsBonus) ?? list.FirstOrDefault();
    }

    /// <summary>Сколько прибавляет один скан кода к строке: код упаковки строки — «штук в упаковке»; строка «упаковками» — одна упаковка; иначе 1.</summary>
    public static double Step(ReceivingLineVm line, string? code)
    {
        if (!line.PackMode && line.ExtraBarcodes.FirstOrDefault(e => Same(e.Barcode, code)) is { Quantity: > 1 } pack && !Same(line.Barcode, code))
            return pack.Quantity;
        return line.PackMode && !line.PackSale && line.PiecesPerPack > 0 ? line.PiecesPerPack : 1;
    }

    public static ReceivingVerifyState StateOf(ReceivingLineVm l)
    {
        if (l.Quantity <= Eps)
            return l.ScannedQty > Eps ? ReceivingVerifyState.Extra : ReceivingVerifyState.Waiting;
        if (l.ScannedQty <= Eps)
            return ReceivingVerifyState.Waiting;
        var diff = l.ScannedQty - l.Quantity;
        return Math.Abs(diff) < Eps ? ReceivingVerifyState.Match : diff < 0 ? ReceivingVerifyState.Short : ReceivingVerifyState.Over;
    }

    /// <summary>Строки, участвующие в сверке: с количеством по накладной или пропиканные.</summary>
    private static IEnumerable<ReceivingLineVm> Counted(IEnumerable<ReceivingLineVm> lines) => lines.Where(l => l.Quantity > Eps || l.ScannedQty > Eps);

    public static ReceivingVerifySummary Of(IEnumerable<ReceivingLineVm> lines)
    {
        var states = Counted(lines).Select(StateOf).ToList();
        return new ReceivingVerifySummary(states.Count,
            states.Count(x => x == ReceivingVerifyState.Match),
            states.Count(x => x is ReceivingVerifyState.Short or ReceivingVerifyState.Waiting),
            states.Count(x => x == ReceivingVerifyState.Over),
            states.Count(x => x == ReceivingVerifyState.Extra));
    }

    public static List<ReceivingLineVm> Mismatches(IEnumerable<ReceivingLineVm> lines) =>
        Counted(lines).Where(l => StateOf(l) != ReceivingVerifyState.Match).OrderBy(l => l.LineNo).ToList();

    /// <summary>Число строки в единицах колонки «Принимаем»: в режиме упаковок — упаковки.</summary>
    private static string Units(ReceivingLineVm l, double baseQty) =>
        (l.PackMode && !l.PackSale && l.PiecesPerPack > 0 ? baseQty / l.PiecesPerPack : baseQty).ToString("0.###", Ru);

    /// <summary>Пометка под «Принимаем»: «скан: 3 из 5».</summary>
    public static string RowText(ReceivingLineVm l) => StateOf(l) == ReceivingVerifyState.Extra
        ? Tr.T($"скан: {Units(l, l.ScannedQty)} · нет в накладной", $"скан: {Units(l, l.ScannedQty)} · накладнойдо жок", $"scanned: {Units(l, l.ScannedQty)} · not on the invoice",
            $"okutulan: {Units(l, l.ScannedQty)} · faturada yok", $"skan: {Units(l, l.ScannedQty)} · yuk xatida yo'q")
        : Tr.T($"скан: {Units(l, l.ScannedQty)} из {Units(l, l.Quantity)}", $"скан: {Units(l, l.Quantity)} ичинен {Units(l, l.ScannedQty)}", $"scanned: {Units(l, l.ScannedQty)} of {Units(l, l.Quantity)}",
            $"okutulan: {Units(l, l.ScannedQty)} / {Units(l, l.Quantity)}", $"skan: {Units(l, l.ScannedQty)} / {Units(l, l.Quantity)}");

    public static string SummaryText(ReceivingVerifySummary s) => Tr.T(
        $"Сверка сканером: сошлось {s.Matched} из {s.Total} · не хватает: {s.Short} · лишнее: {s.Over} · нет в накладной: {s.Extra}",
        $"Сканер менен салыштыруу: {s.Total} ичинен {s.Matched} дал келди · жетпейт: {s.Short} · ашыкча: {s.Over} · накладнойдо жок: {s.Extra}",
        $"Scanner check: {s.Matched} of {s.Total} match · short: {s.Short} · over: {s.Over} · not on the invoice: {s.Extra}",
        $"Okutma kontrolü: {s.Matched}/{s.Total} uyuyor · eksik: {s.Short} · fazla: {s.Over} · faturada yok: {s.Extra}",
        $"Skaner tekshiruvi: {s.Matched}/{s.Total} mos · yetishmaydi: {s.Short} · ortiqcha: {s.Over} · yuk xatida yo'q: {s.Extra}");

    /// <summary>Список расхождений для вопроса перед проведением (не больше <paramref name="take"/> строк).</summary>
    public static string MismatchList(IReadOnlyList<ReceivingLineVm> mismatches, int take = 8)
    {
        var shown = mismatches.Take(take).Select(l => "• " + (string.IsNullOrWhiteSpace(l.ProductName) ? l.Barcode : l.ProductName) + " — " + RowText(l)).ToList();
        if (mismatches.Count > take)
            shown.Add(Tr.T($"…и ещё {mismatches.Count - take}", $"…жана дагы {mismatches.Count - take}", $"…and {mismatches.Count - take} more", $"…ve {mismatches.Count - take} tane daha", $"…va yana {mismatches.Count - take}"));
        return string.Join("\n", shown);
    }

    /// <summary>Строки, у которых «Принять по скану» поменяет количество. «Выход мяса» не трогаем: там количество считается из туши.</summary>
    public static List<ReceivingLineVm> Acceptable(IEnumerable<ReceivingLineVm> lines) =>
        Counted(lines).Where(l => !l.CarcassOn && Math.Abs(l.Quantity - l.ScannedQty) >= Eps).ToList();

    /// <summary>Количество приёма = отсканированное. Строки, которые не пропикали, получают 0 — в приход не пойдут. Возвращает число изменённых строк.</summary>
    public static int AcceptScanned(IEnumerable<ReceivingLineVm> lines)
    {
        var change = Acceptable(lines);
        foreach (var l in change)
            l.Quantity = l.ScannedQty;
        return change.Count;
    }
}
