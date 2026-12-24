using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М1): одна строка набора — товар и вес (кг для весовых) или количество (шт) по умолчанию. Название — на момент добавления: товар потом удалят, набор покажет, чего не хватает.</summary>
public sealed class MeatSetLine
{
    public string ProductId { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal Quantity { get; set; } = 1m;
}

/// <summary>Набор («для плова», «для супа», «для шашлыка»): название и строки. Итог не хранится — считается по текущим ценам.</summary>
public sealed class MeatSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<MeatSetLine> Lines { get; set; } = new();
}

/// <summary>Что касса знает о товаре набора сейчас (по каталогу): цена за кг/шт, весовой ли, остаток (null — неизвестен).</summary>
public sealed record MeatSetProduct(string Id, string Name, decimal UnitPrice, bool IsWeighed, decimal? Stock);

/// <summary>Строка набора, готовая лечь в корзину. <see cref="Available"/> = false — товара нет в каталоге («нет в продаже»): строка серая и в чек не кладётся.</summary>
public sealed record MeatCartLine(MeatSetLine Source, string ProductId, string Name, decimal Quantity, bool IsWeighed, decimal UnitPrice, decimal LineTotal, bool Available, decimal? Stock)
{
    /// <summary>Остатка заведомо не хватает (кассир увидит это при добавлении тем же путём, что при ручном вводе веса).</summary>
    public bool ShortOfStock => Available && Stock is { } s && s < Quantity;
}

/// <summary>Набор, разложенный по строкам: что кладётся в корзину, итог по ним и сколько позиций «нет в продаже».</summary>
public sealed record MeatSetPlan(IReadOnlyList<MeatCartLine> Lines, decimal Total, int MissingCount)
{
    /// <summary>Только те строки, что реально ложатся в чек (товар найден).</summary>
    public IReadOnlyList<MeatCartLine> Addable => Lines.Where(l => l.Available && l.Quantity > 0m).ToList();
}

/// <summary>
/// 2026-12-20: итог «набор → чек» без окон: сколько позиций реально легло в чек, какие пропущены и не прервали ли набор (не открыта смена).
/// Касса считает по факту (строк/количества в чеке до и после), а не по числу вызовов, поэтому отказ «нет в наличии» или просрочки не засчитывается как «добавлено».
/// </summary>
public sealed class MeatAddReport
{
    private readonly List<string> _added = new();
    private readonly List<string> _skipped = new();

    public MeatAddReport(int total) => Total = total;

    public int Total { get; }
    public int AddedCount => _added.Count;
    public IReadOnlyList<string> Skipped => _skipped;

    /// <summary>Набор остановлен целиком (смена не открыта или кассир отказался её открыть) — остальные позиции не пробовали.</summary>
    public bool Aborted { get; private set; }

    public void MarkAdded(string name) => _added.Add(name);

    public void MarkSkipped(string name) => _skipped.Add(name);

    public void Abort() => Aborted = true;

    /// <summary>Всё легло в чек — сообщать кассиру нечего.</summary>
    public bool IsComplete => !Aborted && _skipped.Count == 0 && _added.Count == Total;

    /// <summary>Текст кассиру (null — всё добавлено): «В чек добавлено N из M. Не добавлено: …».</summary>
    public string? Notice()
    {
        if (IsComplete)
            return null;
        var n = _added.Count;
        var list = _skipped.Count == 0 ? "" : string.Join(", ", _skipped.Take(5)) + (_skipped.Count > 5 ? "…" : "");
        var head = Aborted
            ? Tr.T("Смена не открыта — набор остановлен.", "Смена ачык эмес — топтом токтотулду.", "The shift is not open — the set was stopped.", "Vardiya açık değil — set durduruldu.", "Smena ochiq emas — to'plam to'xtatildi.")
            : "";
        var body = Tr.T($"В чек добавлено {n} из {Total}.", $"Чекке {Total} ичинен {n} кошулду.", $"Added {n} of {Total} to the receipt.", $"Fişe {Total} üründen {n} eklendi.", $"Chekka {Total} tadan {n} tasi qo'shildi.");
        var tail = list.Length == 0 ? "" : " " + Tr.T($"Не добавлено: {list}.", $"Кошулган жок: {list}.", $"Not added: {list}.", $"Eklenmeyenler: {list}.", $"Qo'shilmadi: {list}.");
        return (head.Length == 0 ? "" : head + " ") + body + tail;
    }

    /// <summary>Строка журнала: правда о том, что ушло в чек.</summary>
    public string LogText() =>
        $"Мясной отдел: набор — в чек добавлено {_added.Count} из {Total} позиций" + (_skipped.Count > 0 ? $", пропущено: {string.Join(", ", _skipped)}" : "") + (Aborted ? ", набор остановлен (смена не открыта)" : "") + ".";
}

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М1): хранилище и чистая логика наборов. Файл <c>meat-sets.{компания}.json</c> в папке кассы (AppPaths, атомарно, с копией .bak), схему базы не трогаем.
/// «Набор → строки для корзины» (<see cref="BuildPlan"/>) ничего не знает про окна: каталог подаёт функцию поиска товара, на выходе — отдельные строки по каждому товару (не комплект),
/// со своими ценами; удалённый товар — строка «нет в продаже», остальные кладутся. Деньги — decimal, строка округляется до копеек, как весовая строка при ручном вводе веса.
/// </summary>
public static class MeatSets
{
    public const int MaxSets = 30;
    public const int MaxLinesPerSet = 30;
    public const int MaxNameLength = 40;
    public const decimal MaxQuantity = 999m;
    public const int MaxBytes = 32 * 1024;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNameCaseInsensitive = true };

    /// <summary>Наборы изменились (записаны) — плитки в каталоге перерисуются.</summary>
    public static event Action? Changed;

    public static string FilePath => MeatCounterSettings.CompanyFile("meat-sets");

    /// <summary>Только для тестов: отписать всех от <see cref="Changed"/>.</summary>
    internal static void ResetChangedForTests() => Changed = null;

    /// <summary>Наборы видны, когда модуль включён (плитки в каталоге, пункт в настройках). Редактор открывается и без наборов.</summary>
    public static bool IsAvailable => MeatCounterFeature.IsAvailable;

    // ───────────────────────────── хранение ─────────────────────────────

    /// <summary>Прочитать наборы. Нет файла или он испорчен — пустой список (копия .bak подставляется самим AtomicFile).</summary>
    public static List<MeatSet> Load(string? path = null)
    {
        try
        {
            var text = AtomicFile.ReadAllText(path ?? FilePath, t => Parse(t) is not null);
            return text is null ? new List<MeatSet>() : Parse(text) ?? new List<MeatSet>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Мясной отдел: наборы не прочитаны ({ex.Message}).", "WARNING");
            return new List<MeatSet>();
        }
    }

    /// <summary>Разбор текста: null — не наборы. Мусор чинится: пустое название — пропуск, количество в 0,001…999.</summary>
    public static List<MeatSet>? Parse(string text)
    {
        try
        {
            var sets = JsonSerializer.Deserialize<List<MeatSet>>(text, Json);
            if (sets is null)
                return null;
            var result = new List<MeatSet>();
            foreach (var s in sets.Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name)))
            {
                s.Name = Clip(s.Name.Trim(), MaxNameLength);
                if (string.IsNullOrWhiteSpace(s.Id))
                    s.Id = Guid.NewGuid().ToString("N");
                s.Lines = (s.Lines ?? new List<MeatSetLine>())
                    .Where(l => l is not null && !string.IsNullOrWhiteSpace(l.ProductId))
                    .Select(l => new MeatSetLine { ProductId = l.ProductId.Trim(), Name = Clip((l.Name ?? "").Trim(), 120), Quantity = ClampQuantity(l.Quantity) })
                    .ToList();
                result.Add(s);
            }
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(IEnumerable<MeatSet> sets) => JsonSerializer.Serialize(sets, Json);

    /// <summary>Проверка перед записью: null — всё в порядке, иначе понятная причина.</summary>
    public static string? Validate(IReadOnlyList<MeatSet> sets)
    {
        if (sets.Count > MaxSets)
            return Tr.T($"Наборов не больше {MaxSets}.", $"Топтомдор {MaxSets} дан ашпашы керек.", $"No more than {MaxSets} sets.", $"En fazla {MaxSets} set.", $"{MaxSets} tadan ko'p to'plam bo'lmaydi.");
        foreach (var s in sets)
        {
            if (string.IsNullOrWhiteSpace(s.Name))
                return Tr.T("У набора нет названия.", "Топтомдун аты жок.", "The set has no name.", "Setin adı yok.", "To'plam nomi yo'q.");
            if (s.Lines.Count > MaxLinesPerSet)
                return Tr.T($"В наборе «{s.Name}» больше {MaxLinesPerSet} товаров.", $"«{s.Name}» топтомунда {MaxLinesPerSet} товардан көп.", $"Set “{s.Name}” has more than {MaxLinesPerSet} products.", $"«{s.Name}» setinde {MaxLinesPerSet} üründen fazla var.", $"«{s.Name}» to'plamida {MaxLinesPerSet} tadan ko'p mahsulot bor.");
        }
        if (System.Text.Encoding.UTF8.GetByteCount(Serialize(sets)) > MaxBytes)
            return Tr.T("Наборы не помещаются в 32 КБ — уберите лишнее.", "Топтомдор 32 КБга батпайт — ашыкчасын алып салыңыз.", "The sets do not fit in 32 KB — remove extras.", "Setler 32 KB'a sığmıyor — fazlalıkları kaldırın.", "To'plamlar 32 KB ga sig'maydi — ortiqchasini olib tashlang.");
        return null;
    }

    /// <summary>Записать наборы атомарно. null — записано, иначе причина отказа.</summary>
    public static string? Save(IReadOnlyList<MeatSet> sets, string? path = null)
    {
        if (Validate(sets) is { } problem)
            return problem;
        try
        {
            var target = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            AtomicFile.WriteAllText(target, Serialize(sets));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Мясной отдел: наборы не записаны: {ex.Message}", "WARNING");
            return Tr.T("Не удалось записать наборы. Повторите.", "Топтомдорду жазуу мүмкүн болгон жок. Кайра аракет кылыңыз.", "Could not save the sets. Try again.", "Setler kaydedilemedi. Tekrar deneyin.", "To'plamlarni saqlab bo'lmadi. Qayta urinib ko'ring.");
        }
        Changed?.Invoke();
        return null;
    }

    // ───────────────────────────── связь с каталогом ─────────────────────────────

    /// <summary>Плитка каталога → то, что нужно набору (цена за кг/шт числом, весовой ли, остаток). null — плитки нет («нет в продаже»).</summary>
    public static MeatSetProduct? ToProduct(Models.Pos.CatalogProductTileVm? tile) =>
        tile is null ? null : new MeatSetProduct(tile.Id, tile.Title, (decimal)LocalCartService.ParsePrice(tile.PriceLine), tile.MustWeigh, (decimal)tile.Quantity);

    /// <summary>Товар по id из кэша каталога кассы (без запросов к серверу).</summary>
    public static MeatSetProduct? FromCatalog(string id) => ToProduct(CatalogCacheService.FindProductById(id));

    // ───────────────────────────── логика «набор → корзина» ─────────────────────────────

    /// <summary>Привести количество к допустимому: от 0,001 до 999, три знака после запятой.
    /// 2026-12-20: это защита сохранённых данных (файл наборов, строки плана), а не ввод пользователя: ввод в окне набора разбирает <see cref="TryParseQuantity"/> (≤ 0 — отказ с причиной),
    /// редактор набора записывает только число больше нуля. Ноль и минус из повреждённого файла дают 0,001, а не пустую или отрицательную строку чека.</summary>
    public static decimal ClampQuantity(decimal quantity) =>
        Math.Clamp(Math.Round(quantity, 3, MidpointRounding.AwayFromZero), 0.001m, MaxQuantity);

    /// <summary>2026-12-20: количество в том виде, в каком оно ляжет в чек: штучный товар — целое число штук не меньше 1, весовой — как есть (3 знака). Окно набора показывает в поле то же самое число.</summary>
    public static decimal NormalizeQuantity(decimal quantity, bool isWeighed) =>
        isWeighed ? quantity : Math.Max(1m, Math.Round(quantity, 0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// 2026-12-20 (недочёт: пустое/нулевое/нечисловое поле молча оставляло старый вес): строгий разбор поля количества в окне набора.
    /// Принимает «2,5» и «2.5»; весовой — до 3 знаков (0,001…999); штучный — только целое число штук. Иначе false и понятная причина — окно подсветит поле и выключит «В корзину».
    /// </summary>
    public static bool TryParseQuantity(string? text, bool isWeighed, out decimal value, out string error)
    {
        value = 0m;
        error = "";
        var raw = (text ?? "").Trim().Replace(',', '.');
        if (raw.Length == 0 || !decimal.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            error = Tr.T("Введите число больше нуля.", "Нөлдөн чоң сан киргизиңиз.", "Enter a number above zero.", "Sıfırdan büyük bir sayı girin.", "Noldan katta son kiriting.");
            return false;
        }
        var rounded = Math.Round(parsed, 3, MidpointRounding.AwayFromZero);
        if (rounded <= 0m)
        {
            error = Tr.T("Количество должно быть больше нуля.", "Саны нөлдөн чоң болушу керек.", "The quantity must be above zero.", "Miktar sıfırdan büyük olmalı.", "Miqdor noldan katta bo'lishi kerak.");
            return false;
        }
        if (rounded > MaxQuantity)
        {
            error = Tr.T($"Не больше {MaxQuantity:0}.", $"{MaxQuantity:0} дан ашпашы керек.", $"No more than {MaxQuantity:0}.", $"En fazla {MaxQuantity:0}.", $"{MaxQuantity:0} dan oshmasin.");
            return false;
        }
        if (!isWeighed && rounded != Math.Round(rounded, 0, MidpointRounding.AwayFromZero))
        {
            error = Tr.T("Штучный товар — целое число штук.", "Даана товар — бүтүн сан.", "A piece item takes a whole number.", "Adetli ürün tam sayı olmalı.", "Donali mahsulot butun son bo'lishi kerak.");
            return false;
        }
        value = rounded;
        return true;
    }

    /// <summary>Шаг кнопок ± в окне набора: для весового товара 0,1 кг, для штучного — 1 шт.</summary>
    public static decimal StepFor(bool isWeighed) => isWeighed ? 0.1m : 1m;

    /// <summary>Сдвинуть количество на шаг (±): не ниже шага и не выше предела; штучные — целые.</summary>
    public static decimal Nudge(decimal quantity, bool isWeighed, int direction)
    {
        var step = StepFor(isWeighed);
        var next = quantity + step * Math.Sign(direction);
        if (!isWeighed)
            next = Math.Round(next, 0, MidpointRounding.AwayFromZero);
        return Math.Clamp(Math.Round(next, 3, MidpointRounding.AwayFromZero), step, MaxQuantity);
    }

    /// <summary>Сумма строки: количество × цена, до копеек (как весовая строка при ручном вводе веса).</summary>
    public static decimal LineTotal(decimal quantity, decimal unitPrice) =>
        Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Разложить набор по строкам корзины по текущим ценам каталога. <paramref name="find"/> — поиск товара по id (null — нет в каталоге).
    /// <paramref name="quantities"/> — поправленные кассиром количества по номеру строки набора (нет — берётся количество набора). Порядок строк — как в наборе.
    /// Товар не найден → строка с <see cref="MeatCartLine.Available"/> = false (серая «нет в продаже»), её сумма в итог не входит, остальные строки раскладываются как обычно.
    /// </summary>
    public static MeatSetPlan BuildPlan(MeatSet set, Func<string, MeatSetProduct?> find, IReadOnlyDictionary<int, decimal>? quantities = null)
    {
        var lines = new List<MeatCartLine>();
        decimal total = 0m;
        var missing = 0;
        for (var i = 0; i < set.Lines.Count; i++)
        {
            var src = set.Lines[i];
            var qty = ClampQuantity(quantities is not null && quantities.TryGetValue(i, out var q) ? q : src.Quantity);
            var info = string.IsNullOrWhiteSpace(src.ProductId) ? null : find(src.ProductId);
            if (info is null)
            {
                missing++;
                lines.Add(new MeatCartLine(src, src.ProductId, src.Name, qty, false, 0m, 0m, false, null));
                continue;
            }
            qty = NormalizeQuantity(qty, info.IsWeighed);
            var lineTotal = LineTotal(qty, info.UnitPrice);
            total += lineTotal;
            lines.Add(new MeatCartLine(src, info.Id, string.IsNullOrWhiteSpace(info.Name) ? src.Name : info.Name, qty, info.IsWeighed, info.UnitPrice, lineTotal, true, info.Stock));
        }
        return new MeatSetPlan(lines, total, missing);
    }

    /// <summary>Сколько позиций набора ещё продаётся (для подписи плитки).</summary>
    public static int AvailableCount(MeatSet set, Func<string, MeatSetProduct?> find) =>
        set.Lines.Count(l => !string.IsNullOrWhiteSpace(l.ProductId) && find(l.ProductId) is not null);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}
