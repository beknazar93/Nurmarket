using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-19 (аудит 19.12, быстродействие программы владельца): чтение списка продаж сервера страницами не по одной, а волнами — первая страница одна (маленький период — один запрос),
/// дальше по <see cref="MaxParallel"/> сразу. Раньше отчёты «Кассиры и часы» и «Скидки» листали до 60 страниц ПО ОДНОЙ — на 12 тыс. чеков это минуты.
/// Склейка: страницы читаются в порядке номеров, повтор чека (сервер отдаёт страницу за последней повтором последней, или сдвиг при новой продаже) отбрасывается по id,
/// чек без id пропускается. Конец — страница короче <paramref name="pageSize"/> или без новых чеков; все <paramref name="maxPages"/> страниц полные — Truncated (список оборван пределом).</summary>
public static class SalesListPager
{
    /// <summary>Не больше стольких страниц одновременно (сервер и слабый ПК).</summary>
    public const int MaxParallel = 4;

    public sealed record Loaded(IReadOnlyList<JsonElement> Rows, bool Truncated, int Pages);

    public static async Task<Loaded> LoadAsync(Func<int, CancellationToken, Task<IReadOnlyList<JsonElement>>> page, int pageSize, int maxPages, CancellationToken ct,
        int parallel = 3, Action<int>? wavePassed = null)
    {
        parallel = Math.Clamp(parallel, 1, MaxParallel);
        var rows = new List<JsonElement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pagesRead = 0;
        for (var first = 1; first <= maxPages;)
        {
            ct.ThrowIfCancellationRequested();
            var count = first == 1 ? 1 : Math.Min(parallel, maxPages - first + 1);
            var tasks = Enumerable.Range(first, count).Select(n => Task.Run(() => page(n, ct), CancellationToken.None)).ToList();
            var finished = false;
            try
            {
                for (var i = 0; i < tasks.Count; i++)
                {
                    var items = await tasks[i].ConfigureAwait(false);
                    pagesRead++;
                    var added = 0;
                    foreach (var row in items)
                    {
                        var id = PosSaleRowFormatter.TrySaleId(row);
                        if (string.IsNullOrEmpty(id) || !seen.Add(id))
                            continue;
                        added++;
                        rows.Add(row);
                    }
                    if (added == 0 || items.Count < pageSize)
                    {
                        finished = true;
                        break;
                    }
                }
            }
            finally
            {
                // Страницы волны, до которых не дошли (список кончился раньше) или после ошибки соседней, — дочитываем молча, чтобы их сбой не остался необработанным.
                foreach (var t in tasks)
                {
                    if (!t.IsCompleted)
                        t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    else if (t.IsFaulted)
                        _ = t.Exception;
                }
            }
            wavePassed?.Invoke(rows.Count);
            if (finished)
                return new Loaded(rows, false, pagesRead);
            first += count;
        }
        return new Loaded(rows, true, pagesRead);
    }

    /// <summary>Явная надпись «показаны первые N чеков» (5 языков) — вместо тихого обрыва списка.</summary>
    public static string TruncatedNote(int shown) => Tr.T(
        $"Показаны первые {shown:N0} чеков периода — остальные не загружены. Выберите период короче.",
        $"Мезгилдин алгачкы {shown:N0} чеги көрсөтүлдү — калгандары жүктөлгөн жок. Мезгилди кыскартыңыз.",
        $"The first {shown:N0} receipts of the period are shown — the rest were not loaded. Choose a shorter period.",
        $"Dönemin ilk {shown:N0} fişi gösteriliyor — kalanı yüklenmedi. Daha kısa dönem seçin.",
        $"Davrning dastlabki {shown:N0} ta cheki ko'rsatilgan — qolgani yuklanmadi. Qisqaroq davr tanlang.");
}
