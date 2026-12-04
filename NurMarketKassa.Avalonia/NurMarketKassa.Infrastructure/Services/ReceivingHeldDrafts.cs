using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

// 2026-12-04 (видео клиента Umag, В9 «несколько черновиков приёмки одновременно»): ОТЛОЖЕННЫЕ приёмы «Закупки → Приём товара».
// Открытый приём по-прежнему один и пишется в receiving-draft\purchases.json (ReceivingDraftSession). Кнопка «Отложить» кладёт его отдельным файлом
// в receiving-draft\held\ — тот же формат; из списка «Черновики» любой можно открыть снова. Ничего не проводится и само не удаляется.
// Папка receiving-draft уже числится за компанией (CompanyStoreRegistry.CompanyItems), подпапка переезжает вместе с ней.

/// <summary>Один отложенный приём.</summary>
public sealed record ReceivingHeldDraft(string Id, ReceivingDraftFile File);

public static class ReceivingHeldDrafts
{
    /// <summary>Сколько приёмов можно держать отложенными. Лишние молча не удаляются — «Отложить» откажет и объяснит.</summary>
    public const int MaxCount = 30;

    private static readonly Regex IdShape = new(@"^[a-z]+-\d{14}-[0-9a-f]{8}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string Dir => Path.Combine(ReceivingDraftStore.Dir, "held");

    private static string PathOf(string id) => Path.Combine(Dir, id + ".json");

    private static bool IsValidText(string text) => ReceivingDraftStore.TryParse(text, out _) is not null;

    /// <summary>Отложить. null — откладывать нечего, список полон или файл не записан (тогда приём на экране убирать нельзя).</summary>
    public static string? Add(string slot, ReceivingDraftFile file)
    {
        if (ReceivingDraftStore.Disabled || !ReceivingDraftSlots.IsKnown(slot) || !ReceivingDraftStore.IsMeaningful(file) || file.Lines.Count > ReceivingDraftStore.MaxLines)
            return null;
        try
        {
            if (List(slot).Count >= MaxCount)
                return null;
            var now = DateTime.Now;
            file.Version = ReceivingDraftFile.CurrentVersion;
            file.Slot = slot;
            file.CompanyId = ReceivingDraftStore.CurrentCompany;
            if (file.StartedAt == default)
                file.StartedAt = now;
            file.SavedAt = now;
            var text = ReceivingDraftStore.Serialize(file);
            if (text.Length * 2 > ReceivingDraftStore.MaxBytes)
                return null;
            var id = $"{slot}-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
            Directory.CreateDirectory(Dir);
            AtomicFile.WriteAllText(PathOf(id), text);
            return id;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отложенный приём ({slot}) не записан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return null;
        }
    }

    /// <summary>Отложенные приёмы этой компании, свежие первыми. Битые файлы пропускаются (остаются на месте).</summary>
    public static List<ReceivingHeldDraft> List(string slot)
    {
        var result = new List<ReceivingHeldDraft>();
        if (ReceivingDraftStore.Disabled || !ReceivingDraftSlots.IsKnown(slot))
            return result;
        try
        {
            if (!Directory.Exists(Dir))
                return result;
            foreach (var path in Directory.GetFiles(Dir, slot + "-*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (Load(id) is { } file)
                    result.Add(new ReceivingHeldDraft(id, file));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отложенные приёмы ({slot}) не прочитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        return result.OrderByDescending(d => d.File.SavedAt).ThenByDescending(d => d.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Прочитать отложенный приём. null — нет, битый или другой компании.</summary>
    public static ReceivingDraftFile? Load(string id)
    {
        if (!IdShape.IsMatch(id ?? ""))
            return null;
        try
        {
            var text = AtomicFile.ReadAllText(PathOf(id!), IsValidText);
            if (text is null || ReceivingDraftStore.TryParse(text, out _) is not { } file)
                return null;
            if (!string.IsNullOrEmpty(file.CompanyId) && ReceivingDraftStore.CurrentCompany.Length > 0
                && !string.Equals(file.CompanyId, ReceivingDraftStore.CurrentCompany, StringComparison.OrdinalIgnoreCase))
                return null;
            return ReceivingDraftStore.IsMeaningful(file) ? file : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отложенный приём не прочитан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return null;
        }
    }

    public static void Delete(string id)
    {
        if (!IdShape.IsMatch(id ?? ""))
            return;
        try
        {
            foreach (var p in new[] { PathOf(id!), PathOf(id!) + ".bak" })
                if (File.Exists(p))
                    File.Delete(p);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Отложенный приём не удалён ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }
}
