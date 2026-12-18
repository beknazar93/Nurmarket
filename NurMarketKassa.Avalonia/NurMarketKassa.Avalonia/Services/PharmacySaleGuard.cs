using Avalonia.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-17 (сфера «Аптека»): подсказки кассира при добавлении лекарства в чек — отдельный сервис рядом с ExpiredSaleGuard, одна точка вызова (MainWindow.AddProductFromCatalogAsync).
// 1) «Проверьте рецепт» — только для рецептурных препаратов (rx_required = 1 в карточке): одно нажатие (Enter = «Рецепт есть»), не мешает скорости;
// 2) срок годности скоро выйдет (до 30 дней) — короткая плашка, ничего не блокирует: «отпускайте сначала ближайший срок».
// Просрочку по-прежнему проверяет ExpiredSaleGuard (режим предупреждать / только по PIN владельца, политика сервера expired_sale_policy). Вне сферы «Аптека» ничего не делает.
// Ничего не бросает: любая ошибка = «можно» (касса не должна встать из-за подсказки).

public static class PharmacySaleGuard
{
    // Рецепт по товару помним минуту: пять «+» подряд по одному препарату — один вопрос, а следующий покупатель через минуту — снова.
    private static readonly Dictionary<string, DateTime> Checked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CheckedFor = TimeSpan.FromMinutes(1);
    // Плашку про срок не повторяем чаще раза в 5 минут по одному товару.
    private static readonly Dictionary<string, DateTime> Told = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan ToldFor = TimeSpan.FromMinutes(5);

    private static bool Fresh(Dictionary<string, DateTime> map, string id)
    {
        lock (map)
            return map.TryGetValue(id, out var until) && until > DateTime.UtcNow;
    }

    private static void Mark(Dictionary<string, DateTime> map, string id, TimeSpan span)
    {
        lock (map)
        {
            var now = DateTime.UtcNow;
            foreach (var old in map.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                map.Remove(old);
            map[id] = now + span;
        }
    }

    /// <summary>true — товар можно добавить в чек; false — кассир убрал рецептурный препарат («Убрать из чека»).</summary>
    public static async Task<bool> ConfirmAsync(Window? owner, CatalogProductTileVm vm)
    {
        try
        {
            if (!PharmacyProfile.IsActive || string.IsNullOrWhiteSpace(vm.Id))
                return true;
            NoteExpiringSoon(vm);
            if (!PharmacyRules.NeedsRxCheck(vm.Drug) || Fresh(Checked, vm.Id))
                return true;
            var ok = await PosDialogs.ConfirmYesNoModalAsync(owner, PharmacyRules.RxCheckText(vm.Title),
                Tr.T("Проверьте рецепт", "Рецептти текшериңиз", "Check the prescription", "Reçeteyi kontrol edin", "Retseptni tekshiring"),
                confirmText: Tr.T("Рецепт есть", "Рецепт бар", "Prescription OK", "Reçete var", "Retsept bor"),
                cancelText: Tr.T("Убрать из чека", "Чектен алып салуу", "Remove from receipt", "Fişten çıkar", "Chekdan olib tashlash")).ConfigureAwait(true);
            PosLogger.Log($"Аптека: «{vm.Title}» — рецепт {(ok ? "проверен кассиром" : "не подтверждён, товар не добавлен")}.", "INFO");
            if (ok)
                Mark(Checked, vm.Id, CheckedFor);
            return ok;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Аптека: подсказка не показана ({ex.GetType().Name}: {ex.Message}) — товар добавлен.", "WARNING");
            return true;
        }
    }

    private static void NoteExpiringSoon(CatalogProductTileVm vm)
    {
        if (Fresh(Told, vm.Id))
            return;
        _ = ProductExpiryIndex.RefreshAsync(false); // обновится в фоне; эта продажа решается по тому, что уже есть
        if (!ProductExpiryIndex.Marks.TryGetValue(vm.Id, out var mark) || !PharmacyRules.IsExpiringSoon(mark, DateTime.Today))
            return;
        Mark(Told, vm.Id, ToldFor);
        App.GetRequiredService<IUserPrompts>().ShowToast(PharmacyRules.ExpiringSoonText(vm.Title, mark, DateTime.Today), isWarning: true);
    }
}
