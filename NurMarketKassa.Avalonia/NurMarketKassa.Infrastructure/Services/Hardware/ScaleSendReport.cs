using System;
using System.Collections.Generic;
using System.Linq;

namespace NurMarketKassa.Services.Hardware;

/// <summary>2026-12-20 (жалоба клиента на весы Rongta: «товары не передаются на весы»): итог отправки, который видит человек, — сколько товаров ушло из скольки
/// отмеченных и почему не ушли остальные. Раньше одна ошибочная строка останавливала всю ручную отправку («Не отправлено — исправьте: …»), а товары,
/// которых нет в каталоге кассы, пропадали из отправки молча. Здесь — только тексты и правила (без окна и сети), чтобы их можно было проверить отдельно.</summary>
public static class ScaleSendReport
{
    /// <summary>Товар, который не ушёл на весы, и причина (для строки итога и журнала).</summary>
    public readonly record struct Skipped(string Name, string Reason);

    /// <summary>Сколько причин показывать в строке итога (остальные — «(+N)», полный список — в журнале).</summary>
    public const int ShownReasons = 3;

    /// <summary>Отмечено больше товаров, чем помещается в память весов (<paramref name="capacity"/> ячеек): что делать (5 языков).</summary>
    public static string CapacityText(int selected, int capacity) => Tr.T(
        $"Отмечено {selected} товаров, а в памяти этих весов {capacity} ячеек. На весы уйдут первые {capacity}. Остальные разделите: добавьте вторые весы («Весы» → список весов → «Добавить») и отметьте на них другую часть товаров, например по категориям.",
        $"{selected} товар белгиленди, бул таразанын эсинде {capacity} уяча бар. Таразага алгачкы {capacity} кетет. Калганын бөлүңүз: экинчи тараза кошуп («Тараза» → таразалар тизмеси → «Кошуу»), ага товарлардын башка бөлүгүн белгилеңиз, мисалы категориялар боюнча.",
        $"{selected} products are ticked, but this scale holds {capacity} slots. The first {capacity} go to the scale. Split the rest: add a second scale (Scales → scale list → Add) and tick another part of the goods on it, e.g. by category.",
        $"{selected} ürün işaretli, bu tartının belleğinde {capacity} hücre var. Tartıya ilk {capacity} gider. Kalanını bölün: ikinci bir tartı ekleyin (Tartılar → tartı listesi → Ekle) ve ona ürünlerin başka bir kısmını, örneğin kategoriye göre işaretleyin.",
        $"{selected} ta tovar belgilangan, bu tarozi xotirasida {capacity} katak bor. Taroziga birinchi {capacity} tasi ketadi. Qolganini bo‘ling: ikkinchi tarozi qo‘shing («Tarozilar» → tarozilar ro‘yxati → «Qo‘shish») va unda tovarlarning boshqa qismini, masalan, toifalar bo‘yicha belgilang.");

    /// <summary>Строка итога: «Отправлено на весы: N из M.» и, если не всё, — «Не отправлено K: «товар» — причина · …».</summary>
    public static string Summary(int selected, int sent, IReadOnlyList<Skipped> notSent)
    {
        var head = Tr.T($"Отправлено на весы: {sent} из {selected}.", $"Таразага жөнөтүлдү: {selected} ичинен {sent}.", $"Sent to the scale: {sent} of {selected}.",
            $"Tartıya gönderildi: {sent} / {selected}.", $"Taroziga yuborildi: {selected} dan {sent}.");
        return notSent.Count == 0 ? head : head + " " + NotSentText(notSent);
    }

    /// <summary>«Не отправлено K: «товар» — причина · …» (первые <see cref="ShownReasons"/>, остальные — «(+N)»).</summary>
    public static string NotSentText(IReadOnlyList<Skipped> notSent)
    {
        if (notSent.Count == 0)
            return "";
        var shown = string.Join(" · ", notSent.Take(ShownReasons).Select(s => $"«{s.Name}» — {s.Reason}"));
        var more = notSent.Count > ShownReasons ? $" (+{notSent.Count - ShownReasons})" : "";
        return Tr.T($"Не отправлено {notSent.Count}: ", $"Жөнөтүлгөн жок {notSent.Count}: ", $"Not sent {notSent.Count}: ", $"Gönderilmedi {notSent.Count}: ", $"Yuborilmadi {notSent.Count}: ")
               + shown + more + ".";
    }

    /// <summary>Строка журнала со ВСЕМИ не ушедшими товарами (в окне — только первые три).</summary>
    public static string LogLine(string brand, int selected, int sent, IReadOnlyList<Skipped> notSent) =>
        $"{brand}: отправлено {sent} из {selected}" + (notSent.Count == 0 ? "" : "; не отправлены: " + string.Join("; ", notSent.Select(s => $"«{s.Name}» — {s.Reason}")));

    /// <summary>Причина «товара нет в каталоге кассы» (раньше такой товар пропадал из отправки молча).</summary>
    public static string NotInCatalogReason() => Tr.T("нет в каталоге кассы — обновите каталог", "кассанын каталогунда жок — каталогду жаңыртыңыз",
        "not in the till catalog — refresh the catalog", "kasa kataloğunda yok — kataloğu güncelleyin", "kassa katalogida yo‘q — katalogni yangilang");

    /// <summary>Причина «не поместился в память весов».</summary>
    public static string NoRoomReason(int capacity) => Tr.T($"память весов заполнена ({capacity} ячеек)", $"таразанын эси толду ({capacity} уяча)",
        $"the scale memory is full ({capacity} slots)", $"tartı belleği dolu ({capacity} hücre)", $"tarozi xotirasi to‘ldi ({capacity} katak)");

    /// <summary>2026-12-20: подсказка к «нет подключения» у Rongta: новые весы RLS1100C (прошивка PV2) товары по порту 4001 не принимают.</summary>
    public static string RongtaNewModelHint() => Tr.T(
        "Если это новые весы Rongta RLS1100C, откройте «Редактор весов Rongta (новые весы RLS1100C)» в этом окне.",
        "Эгер бул жаңы Rongta RLS1100C таразасы болсо, ушул терезеден «Rongta таразасынын редактору (жаңы RLS1100C таразалары)» ачыңыз.",
        "If this is a new Rongta RLS1100C scale, open “Rongta scale editor (new RLS1100C scales)” in this window.",
        "Bu yeni bir Rongta RLS1100C tartıysa, bu pencerede «Rongta tartı düzenleyicisi (yeni RLS1100C tartılar)» açın.",
        "Agar bu yangi Rongta RLS1100C tarozisi bo‘lsa, shu oynada «Rongta tarozi muharriri (yangi RLS1100C tarozilari)» ni oching.");
}
