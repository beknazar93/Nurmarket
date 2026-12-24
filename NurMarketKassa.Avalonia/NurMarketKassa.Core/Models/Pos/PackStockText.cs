using System.Globalization;

#nullable enable

namespace NurMarketKassa.Models.Pos;

/// <summary>2026-12-21 (баг «5.75 шт», комплекты по 4 шт): у товара с «поштучной продажей из упаковки» (<see cref="ProductPackageOption"/>) сервер ведёт остаток В УПАКОВКАХ
/// (6 упаковок по 4 шт, продали 1 шт — 5,75), а экран писал «5.75 шт». Здесь один общий способ показа: «5 уп. + 3 шт», целые упаковки «6 уп.», меньше упаковки «3 шт»,
/// у товара с упаковкой (штук в упаковке — целое ≥ 2) штуки округляются до целых (см. <see cref="Format"/>). ТОЛЬКО ПОКАЗ: остаток, количество продажи, суммы и запросы к серверу остаются прежними (в упаковках).
/// Core не видит Tr из Infrastructure — слова берутся через <see cref="Localizer"/> (Infrastructure подставляет Tr.T при загрузке сборки, см. PackStockTextBinding).</summary>
public static class PackStockText
{
    /// <summary>Выбор слова по языку интерфейса (ru, ky, en, tr, uz). По умолчанию — русский.</summary>
    public static Func<string, string, string, string, string, string> Localizer { get; set; } = static (ru, _, _, _, _) => ru;

    public static string PacksWord => Localizer("уп.", "таңгак", "packs", "paket", "qadoq");

    public static string PiecesWord => Localizer("шт", "даана", "pcs", "adet", "dona");

    /// <summary>2026-12-22 (аудит, локализация «1 пачек»): слово упаковки после числа. ru «уп.», ky/tr/uz после числа не склоняются; en — «1 pack», «2 packs».</summary>
    public static string PacksWordFor(double n) =>
        Localizer("уп.", "таңгак", IsOne(n) ? "pack" : "packs", "paket", "qadoq");

    /// <summary>2026-12-22: слово штук после числа (en «1 pc», «2 pcs»; остальные — как <see cref="PiecesWord"/>).</summary>
    public static string PiecesWordFor(double n) =>
        Localizer("шт", "даана", IsOne(n) ? "pc" : "pcs", "adet", "dona");

    private static bool IsOne(double n) => Math.Abs(Math.Abs(n) - 1) < 1e-9;

    /// <summary>Остаток надо показывать упаковками: у товара есть упаковка минимум на 2 штуки (штук в упаковке — целое число, как в мобилке).</summary>
    public static bool Applies(ProductPackageOption? option) =>
        option is { } o && Applies(o.QuantityInPackage);

    public static bool Applies(double perPack) =>
        double.IsFinite(perPack) && perPack >= 2 && Math.Abs(perPack - Math.Round(perPack)) < 0.0005;

    /// <summary>2026-12-22 (приёмка Fable В-1): товар в минусе с учётом хвоста округления сервера (списание чека — до 0,001 пачки: пачка 6 после шести продаж по 1 шт = −0,002).
    /// У товара «поштучно из упаковки» минус — только если по модулю набирается хотя бы полштуки (как округляет <see cref="Format"/>): −0,002 пачки = «0 шт», не «Минус −0 шт».
    /// Обычный товар — как раньше (ниже −0,0005). Только показ и цвет: само значение остатка не меняется.</summary>
    public static bool IsMinus(double stockPacks, double perPack) =>
        Applies(perPack)
            ? stockPacks < 0 && Math.Round(-stockPacks * perPack, MidpointRounding.AwayFromZero) >= 1
            : stockPacks < -0.0005;

    /// <summary>«5 уп. + 3 шт» / «6 уп.» / «3 шт» (упаковка не целая — «5,7 уп.»); минус — «−…» (U+2212). <paramref name="stockPacks"/> — остаток в УПАКОВКАХ, как хранит сервер.
    /// Десятичный разделитель — из <paramref name="culture"/> (по умолчанию текущая культура).</summary>
    public static string Format(double stockPacks, double perPack, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (!double.IsFinite(stockPacks) || Math.Abs(stockPacks) < 0.0005)
            return "0 " + PiecesWord;
        var sign = stockPacks < 0 ? "−" : "";
        var packs = Math.Abs(stockPacks);
        if (!Applies(perPack))
            return sign + Packs(packs, culture);

        // 2026-12-21 (ответ сервера: остаток хранится с 3 знаками, каждая строка списания округляется до 3: штука пачки 12 = 0,083, после 3 продаж 5 − 0,249 = 4,751 уп.):
        // дробных штук у товара из упаковки не бывает — штуки округляются до ближайшего целого (от нуля), «4 уп. + 9 шт», а не откат к «4,751 уп.». Только показ: число для сервера не меняется.
        var rounded = Math.Round(packs * perPack, MidpointRounding.AwayFromZero);
        if (rounded < 1)
            return "0 " + PiecesWord;
        var per = (long)Math.Round(perPack);
        var allPieces = (long)rounded;
        var wholePacks = allPieces / per;
        var pieces = allPieces % per;
        var pcs = PiecesWordFor(pieces); // 2026-12-22: «1 pack», не «1 packs»
        var packWord = PacksWordFor(wholePacks);
        var text = wholePacks == 0 ? $"{pieces} {pcs}"
            : pieces == 0 ? $"{wholePacks} {packWord}"
            : $"{wholePacks} {packWord} + {pieces} {pcs}";
        return sign + text;
    }

    /// <summary>То же для плитки: упаковки нет (или её размер не годится) — null, вызывающий пишет число и единицу как раньше.</summary>
    public static string? TryFormat(double stockPacks, ProductPackageOption? option, CultureInfo? culture = null) =>
        Applies(option) ? Format(stockPacks, option!.QuantityInPackage, culture) : null;

    /// <summary>2026-12-21 (приёмка 1.18.15, В-1): подпись у поля «количество» товара «поштучно из упаковки» — вводится В УПАКОВКАХ (1 уп. = 4 шт, 1 шт = 0,25 уп.).
    /// <paramref name="qtyPacks"/> &gt; 0 — добавляется «сейчас: 3 уп. = 12 шт» (пересчёт того, что введено).</summary>
    public static string QtyInPacksHint(double perPack, double qtyPacks = 0, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var per = perPack.ToString("0.###", culture);
        var one = (1 / perPack).ToString("0.###", culture);
        var packWord = PacksWord;
        var pcs = PiecesWord;
        var head = Localizer(
            $"Количество — в упаковках ({packWord}): 1 {packWord} = {per} {pcs}, 1 {pcs} = {one} {packWord}.",
            $"Саны — таңгактарда ({packWord}): 1 {packWord} = {per} {pcs}, 1 {pcs} = {one} {packWord}.",
            $"Quantity is in packs ({packWord}): 1 {packWord} = {per} {pcs}, 1 {pcs} = {one} {packWord}.",
            $"Miktar paket cinsinden ({packWord}): 1 {packWord} = {per} {pcs}, 1 {pcs} = {one} {packWord}.",
            $"Miqdor qadoqlarda ({packWord}): 1 {packWord} = {per} {pcs}, 1 {pcs} = {one} {packWord}.");
        if (!double.IsFinite(qtyPacks) || qtyPacks <= 0)
            return head;
        var asText = Localizer("Сейчас: ", "Азыр: ", "Now: ", "Şimdi: ", "Hozir: ");
        var total = (qtyPacks * perPack).ToString("0.###", culture);
        return $"{head} {asText}{qtyPacks.ToString("0.###", culture)} {packWord} = {total} {pcs}.";
    }

    private static string Packs(double packs, CultureInfo culture) => packs.ToString("0.###", culture) + " " + PacksWord;
}
