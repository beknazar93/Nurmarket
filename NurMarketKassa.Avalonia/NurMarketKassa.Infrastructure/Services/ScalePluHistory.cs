using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>2026-11-13 (сервер «ev1311»: товар в архиве освобождает PLU; при возврате из архива весовой товар получает НОВЫЙ PLU): память «PLU, который у товара был раньше».
/// Источник правды по PLU — карточка товара с сервера (лента, точечное обновление, полная загрузка кладут её PLU в базу и кэш плиток). Но этикетки на полках и ячейки на весах
/// остаются со старым номером: пока товар не отправлен на весы заново, весы печатают прежний код. Отсюда два риска, которые закрывает этот список:
/// • скан этикетки со старым PLU, когда он освобождён или перешёл к другому товару, не должен молча продать чужой товар или сказать просто «не найден» —
///   <see cref="CheckLabel"/> даёт понятное предупреждение (свободен — сообщение и отказ; у другого товара — вопрос кассиру);
/// • окно «Весы» помечает такие товары «PLU изменился — отправьте на весы» (<see cref="HasChange"/>) и не держит закреплённый «Код в ШК» со старым номером.
/// Файл scale-plu-history.json рядом с scale-label-codes.json; запись живёт <see cref="Keep"/> (этикетки на полках не вечны), список маленький.</summary>
public static class ScalePluHistory
{
    private const string FileName = "scale-plu-history.json";

    /// <summary>Сколько помним старый PLU: этикетки и ячейки весов за месяц обновляются.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    /// <summary>Только для тестов: другая папка данных вместо %APPDATA%.</summary>
    public static string? DirOverride { get; set; }

    /// <summary>Только для тестов: «сейчас» (UTC).</summary>
    public static Func<DateTime>? NowUtcOverride { get; set; }

    private static DateTime NowUtc => NowUtcOverride?.Invoke() ?? DateTime.UtcNow;

    /// <summary>Прежний PLU товара. <see cref="NewPlu"/> null — PLU освобождён (товар в архиве или удалён) и нового пока нет.</summary>
    public sealed record Retired(int Plu, string ProductId, string Name, int? NewPlu, DateTime AtUtc);

    private sealed class Entry
    {
        public int Plu { get; set; }
        public string ProductId { get; set; } = "";
        public string Name { get; set; } = "";
        public int? NewPlu { get; set; }
        public DateTime AtUtc { get; set; }
    }

    private static readonly object Gate = new();
    private static List<Entry>? _list;
    private static readonly HashSet<string> Accepted = new(StringComparer.Ordinal);

    private static string FilePath => Path.Combine(
        DirOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName), FileName);

    private static List<Entry> List()
    {
        if (_list is not null)
            return _list;
        var list = new List<Entry>();
        try
        {
            if (File.Exists(FilePath))
                list = JsonSerializer.Deserialize<List<Entry>>(AtomicFile.ReadAllText(FilePath) ?? "[]") ?? new List<Entry>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PLU: список прежних PLU не прочитан ({ex.Message}).", "WARNING");
        }
        _list = list;
        return list;
    }

    private static void Save()
    {
        try
        {
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_list ?? new List<Entry>()));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PLU: список прежних PLU не сохранён ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Товар сменил PLU (<paramref name="newPlu"/> — новый) или освободил его (null: архив, удаление). Без прежнего PLU или при том же номере — ничего.</summary>
    public static void NoteChange(string productId, string? name, int? oldPlu, int? newPlu)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return;
        if (oldPlu is not > 0)
        {
            if (newPlu is > 0)
                NoteGained(productId, newPlu.Value); // вернулся из архива и получил PLU
            return;
        }
        if (oldPlu == newPlu)
            return;
        try
        {
            lock (Gate)
            {
                var list = List();
                var now = NowUtc;
                list.RemoveAll(e => now - e.AtUtc > Keep
                    || (e.Plu == oldPlu && e.ProductId == productId)
                    || (newPlu is > 0 && e.Plu == newPlu && e.ProductId == productId)); // вернул себе прежний номер — он снова не «старый»
                list.Add(new Entry { Plu = oldPlu.Value, ProductId = productId, Name = (name ?? "").Trim(), NewPlu = newPlu is > 0 ? newPlu : null, AtUtc = now });
                Accepted.RemoveWhere(k => k.StartsWith(oldPlu.Value.ToString(CultureInfo.InvariantCulture) + "|", StringComparison.Ordinal));
                Save();
            }
            PosLogger.Log($"PLU: у товара {productId} PLU {oldPlu} " + (newPlu is > 0 ? $"заменён на {newPlu}" : "освобождён") + " — этикетки и ячейки весов со старым номером устарели.", "SCALES");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PLU: смена PLU не записана ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Товар без PLU получил его (вернулся из архива): у его прежних записей появляется «теперь у него PLU …»; тот же номер, что был, — запись больше не нужна.</summary>
    public static void NoteGained(string productId, int newPlu)
    {
        try
        {
            lock (Gate)
            {
                var list = List();
                var mine = list.Where(e => e.ProductId == productId).ToList();
                if (mine.Count == 0)
                    return;
                foreach (var e in mine)
                {
                    if (e.Plu == newPlu)
                        list.Remove(e);
                    else
                        e.NewPlu = newPlu;
                }
                Save();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PLU: новый PLU товара не записан ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Есть ли хоть одна запись (дёшево проверить, нужно ли что-то отслеживать).</summary>
    public static bool Any
    {
        get
        {
            lock (Gate)
                return List().Count > 0;
        }
    }

    /// <summary>Прежний PLU, равный коду из этикетки (ведущие нули не важны), если он ещё помнится; иначе null.</summary>
    public static Retired? Find(string? embeddedCode)
    {
        if (!int.TryParse((embeddedCode ?? "").Trim().TrimStart('0'), NumberStyles.None, CultureInfo.InvariantCulture, out var plu) || plu <= 0)
            return null;
        lock (Gate)
        {
            var now = NowUtc;
            var e = List().Where(x => x.Plu == plu && now - x.AtUtc <= Keep).OrderByDescending(x => x.AtUtc).FirstOrDefault();
            return e is null ? null : new Retired(e.Plu, e.ProductId, e.Name, e.NewPlu, e.AtUtc);
        }
    }

    /// <summary>2026-12-20 (фото с кассы клиента: «PLU 26 раньше был у товара «Бука щея 2», а теперь у «Колбасса сосиска»»): номера, которые недавно (<see cref="Keep"/>) были у
    /// других товаров. Этикетки на полках и ячейки весов с ними ещё живы, поэтому касса не выдаёт такие номера новым товарам (окно «Весы», «PLU как на сайте»).</summary>
    public static HashSet<int> RecentlyRetiredPlus()
    {
        lock (Gate)
        {
            var now = NowUtc;
            return List().Where(e => e.Plu > 0 && now - e.AtUtc <= Keep).Select(e => e.Plu).ToHashSet();
        }
    }

    /// <summary>У товара PLU менялся недавно — на весы его нужно отправить заново (если он там уже был).</summary>
    public static bool HasChange(string productId)
    {
        lock (Gate)
        {
            var now = NowUtc;
            return List().Any(e => e.ProductId == productId && now - e.AtUtc <= Keep);
        }
    }

    /// <summary>Код — прежний PLU именно этого товара (закреплённый «Код в ШК» с таким номером устарел).</summary>
    public static bool IsRetiredCodeOf(string productId, string? code)
    {
        if (!int.TryParse((code ?? "").Trim().TrimStart('0'), NumberStyles.None, CultureInfo.InvariantCulture, out var plu) || plu <= 0)
            return false;
        lock (Gate)
        {
            var now = NowUtc;
            return List().Any(e => e.ProductId == productId && e.Plu == plu && now - e.AtUtc <= Keep);
        }
    }

    public enum LabelProblemKind
    {
        /// <summary>Старый PLU свободен (или товар в архиве): по этикетке продавать нечего.</summary>
        Freed,
        /// <summary>Старый PLU теперь у другого товара: спросить кассира.</summary>
        TakenByOther,
    }

    /// <param name="Message">Текст для кассира (5 языков).</param>
    /// <param name="OldProductId">2026-12-20: товар, которому номер принадлежал раньше (этикетку со старым номером печатали весы со старым списком — скорее всего это он).</param>
    /// <param name="OldName">Его название.</param>
    /// <param name="FoundName">Товар, у которого номер сейчас.</param>
    public sealed record LabelProblem(LabelProblemKind Kind, string Message, string AcceptKey, string? OldProductId = null, string OldName = "", string FoundName = "");

    /// <summary>Проверка скана весовой этикетки (<paramref name="embeddedCode"/> — код из штрихкода, <paramref name="found"/> — что нашла касса).
    /// null — всё в порядке (PLU не менялся, найден тот же товар, либо кассир уже подтвердил этот товар для этого номера).</summary>
    public static LabelProblem? CheckLabel(string? embeddedCode, CatalogProductTileVm? found)
    {
        var retired = Find(embeddedCode);
        if (retired is null)
            return null;
        if (found is not null && string.Equals(found.Id, retired.ProductId, StringComparison.Ordinal))
            return null; // тот же товар (нашёлся по артикулу или по списку кодов весов) — этикетка верна по существу
        var plu = retired.Plu.ToString(CultureInfo.InvariantCulture);
        var was = string.IsNullOrWhiteSpace(retired.Name) ? "—" : retired.Name;
        if (found is null)
            return new LabelProblem(LabelProblemKind.Freed, FreedText(plu, was, retired.NewPlu), plu + "|");
        var key = plu + "|" + found.Id;
        lock (Gate)
        {
            if (Accepted.Contains(key))
                return null;
        }
        return new LabelProblem(LabelProblemKind.TakenByOther, TakenText(plu, was, found.Title, retired.NewPlu), key, retired.ProductId, was, found.Title);
    }

    /// <summary>2026-12-20: подпись кнопки «Добавить «товар»» в окне выбора (5 языков). Длинное название укорачивается, чтобы кнопки не налезали.</summary>
    public static string AddButtonText(string name)
    {
        var shown = (name ?? "").Trim();
        if (shown.Length > 28)
            shown = shown[..27].TrimEnd() + "…";
        return Tr.T($"Добавить «{shown}»", $"«{shown}» кошуу", $"Add “{shown}”", $"«{shown}» ekle", $"«{shown}» qo'shish");
    }

    /// <summary>Кассир подтвердил: этикетка с этим номером — именно найденный товар (до перезапуска не спрашивать снова).</summary>
    public static void Accept(LabelProblem problem)
    {
        lock (Gate)
            Accepted.Add(problem.AcceptKey);
    }

    // 2026-12-20: «у него» было непонятно, о каком товаре речь, — называем товар прямо.
    private static string NewPluPart(string was, int? newPlu) => newPlu is > 0
        ? Tr.T($" Теперь у «{was}» PLU {newPlu}.", $" Эми «{was}» товарынын PLU коду {newPlu}.", $" “{was}” now has PLU {newPlu}.", $" «{was}» ürününün PLU kodu artık {newPlu}.", $" Endi «{was}» ning PLU kodi {newPlu}.")
        : Tr.T($" Сейчас у «{was}» PLU нет (товар в архиве или удалён).", $" Азыр «{was}» товарынын PLU коду жок (товар архивде же өчүрүлгөн).",
            $" “{was}” has no PLU now (the product is archived or deleted).", $" «{was}» ürününün şu an PLU kodu yok (ürün arşivde veya silinmiş).", $" Hozir «{was}» ning PLU kodi yo'q (mahsulot arxivda yoki o'chirilgan).");

    private static string FreedText(string plu, string was, int? newPlu) => Tr.T(
        $"Этикетка со старым PLU {plu}: так был помечен товар «{was}».{NewPluPart(was, newPlu)} Товар не добавлен. Отправьте товар на весы заново («Весы» → «Отправить») и напечатайте новую этикетку.",
        $"PLU {plu} эски этикетка: «{was}» товары ушундай белгиленген.{NewPluPart(was, newPlu)} Товар кошулган жок. Товарды таразага кайра жөнөтүңүз («Тараза» → «Жөнөтүү») жана жаңы этикетка басыңыз.",
        $"A label with the old PLU {plu}: it marked “{was}”.{NewPluPart(was, newPlu)} The product was not added. Send the product to the scale again (Scales → Send) and print a new label.",
        $"Eski PLU {plu} etiketi: «{was}» ürününü işaretliyordu.{NewPluPart(was, newPlu)} Ürün eklenmedi. Ürünü teraziye yeniden gönderin (Teraziler → Gönder) ve yeni etiket yazdırın.",
        $"Eski PLU {plu} yorlig'i: «{was}» mahsulotini belgilagan.{NewPluPart(was, newPlu)} Mahsulot qo'shilmadi. Mahsulotni taroziga qayta yuboring (Tarozilar → Yuborish) va yangi yorliq chop eting.");

    // 2026-12-20 (фото с кассы клиента 1.18.12): прежний текст «PLU 26 раньше был у товара «А», а теперь у «Б». Теперь у него PLU 4. … Добавить «Б»?» путал — непонятно, у кого «у него»,
    // и единственная кнопка «Добавить» добавляла НОВЫЙ товар, хотя этикетку со старым номером печатали весы со старым списком. Теперь каждый товар назван прямо, а выбор — две кнопки с названиями и «Отмена».
    private static string TakenText(string plu, string was, string now, int? newPlu)
    {
        var wasNow = newPlu is > 0
            ? Tr.T($"а у «{was}» — PLU {newPlu}", $"ал эми «{was}» товарында — PLU {newPlu}", $"and “{was}” now has PLU {newPlu}", $"«{was}» ise şimdi PLU {newPlu}", $"«{was}» da esa — PLU {newPlu}")
            : Tr.T($"а «{was}» сейчас без PLU (в архиве или удалён)", $"ал эми «{was}» азыр PLU'суз (архивде же өчүрүлгөн)", $"and “{was}” has no PLU now (archived or deleted)",
                $"«{was}» ise şu an PLU'suz (arşivde veya silinmiş)", $"«{was}» esa hozir PLU'siz (arxivda yoki o'chirilgan)");
        return Tr.T(
            $"На этикетке PLU {plu}. Раньше это был «{was}» — так печатают весы, на которые товары ещё не отправлены заново. Сейчас PLU {plu} у «{now}», {wasNow}. Какой товар добавить?",
            $"Этикеткада PLU {plu}. Мурда бул «{was}» болчу — товарлар кайра жөнөтүлө элек тараза ушинтип басат. Азыр PLU {plu} «{now}» товарында, {wasNow}. Кайсы товарды кошобуз?",
            $"The label has PLU {plu}. It used to be “{was}” — a scale that has not been re-sent the goods prints it this way. Now PLU {plu} belongs to “{now}”, {wasNow}. Which product to add?",
            $"Etikette PLU {plu} var. Eskiden bu «{was}» idi — ürünleri yeniden gönderilmemiş tartı böyle basar. Şimdi PLU {plu} «{now}» ürününde, {wasNow}. Hangi ürün eklensin?",
            $"Yorliqda PLU {plu}. Avval bu «{was}» edi — tovarlar qayta yuborilmagan tarozi shunday chop etadi. Hozir PLU {plu} «{now}» da, {wasNow}. Qaysi mahsulot qo'shilsin?");
    }

    /// <summary>Только для тестов: забыть всё в памяти (файл остаётся).</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _list = null;
            Accepted.Clear();
        }
    }
}
