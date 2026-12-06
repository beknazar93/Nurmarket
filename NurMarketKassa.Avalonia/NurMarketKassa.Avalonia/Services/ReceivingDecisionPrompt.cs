using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-05 (строгий режим сервера): вопросы, без ответа на которые сервер не принимает приход или товар: «такая накладная уже есть, провести ещё раз?»
/// (receipt_duplicate) и «сохранить всё равно?» (barcode_checksum / price_zero / price_below_cost). Enter (и сканер) выбирают отказ: «да» — только явным нажатием.
/// Вызывать в потоке UI.</summary>
internal static class ReceivingDecisionPrompt
{
    /// <summary>Подмена вопроса в тестах (окно, текст вопроса → ответ).</summary>
    internal static Func<Window?, string, Task<bool>>? AskOverride { get; set; }

    private static readonly HashSet<string> Asking = new();

    /// <summary>Об этой задаче сейчас уже спрашивают.</summary>
    public static bool IsAsking(string jobId) => Asking.Contains(jobId);

    public static Task<bool> ConfirmDuplicateAsync(Window? owner, ReceiptDuplicateInfo info) => AskAsync(owner,
        Tr.T("Такая накладная уже есть", "Мындай накладной мурунтан бар", "This invoice already exists", "Bu fatura zaten var", "Bunday yuk xati allaqachon bor"),
        ReceiptDuplicate.Question(info),
        Tr.T("Провести ещё раз", "Кайра өткөрүү", "Post again", "Yine de işle", "Yana o'tkazish"),
        Tr.T("Не проводить", "Өткөрбөө", "Do not post", "İşleme", "O'tkazmaslik"));

    public static Task<bool> ConfirmAllowAsync(Window? owner, string question) => AskAsync(owner,
        Tr.T("Нужно подтверждение", "Ырастоо керек", "Confirmation needed", "Onay gerekiyor", "Tasdiq kerak"),
        question,
        Tr.T("Сохранить всё равно", "Баары бир сактоо", "Save anyway", "Yine de kaydet", "Baribir saqlash"),
        Tr.T("Вернуться", "Артка", "Go back", "Geri dön", "Orqaga"));

    /// <summary>Вопрос по строкам прихода, отклонённым без разрешения: товар и причина (без цен из ответа сервера).</summary>
    public static string AllowQuestion(ReceivingJob job)
    {
        var refused = job.Lines.Where(l => l.NeedsAllow).ToList();
        var list = string.Join("\n", refused.Take(8).Select(l => "«" + l.ProductName + "» — " + ProductRefusals.Text(l.RefusalCode!)));
        if (refused.Count > 8)
            list += "\n" + Tr.T($"…и ещё {refused.Count - 8}", $"…жана дагы {refused.Count - 8}", $"…and {refused.Count - 8} more", $"…ve {refused.Count - 8} tane daha", $"…va yana {refused.Count - 8} ta");
        return list + "\n" + Tr.T("Сохранить всё равно?", "Баары бир сактайбызбы?", "Save anyway?", "Yine de kaydedilsin mi?", "Baribir saqlansinmi?");
    }

    /// <summary>Спросить по задаче фонового прихода. true — задача снова в очереди (строки забирать не нужно). false — отказ, или разрешение сохранено,
    /// но приход документом уже проведён: оставшиеся строки возвращают в приёмку и проводят заново.</summary>
    public static async Task<bool> ResolveAsync(Window? owner, ReceivingJob job)
    {
        if (!job.NeedsDecision || !Asking.Add(job.Id))
            return false;
        try
        {
            if (job.NeedsDuplicateDecision)
                return await ConfirmDuplicateAsync(owner, job.State.Duplicate!).ConfigureAwait(true) && BackgroundReceivingQueue.Instance.ConfirmDuplicate(job.Id);
            return await ConfirmAllowAsync(owner, AllowQuestion(job)).ConfigureAwait(true) && BackgroundReceivingQueue.Instance.AllowRefusedLines(job.Id);
        }
        catch (Exception ex)
        {
            // Вопрос не показался или очередь не записалась: задача остаётся в «Приходах в фоне», спросить можно оттуда.
            PosLogger.Log($"Приход: вопрос о подтверждении не выполнен ({ex.Message}).", "WARNING");
            return false;
        }
        finally
        {
            Asking.Remove(job.Id);
        }
    }

    private static Task<bool> AskAsync(Window? owner, string title, string question, string yes, string no) =>
        AskOverride is { } ask ? ask(owner, question) : PosConfirmDialog.ShowModalAsync(owner, title, question, yes, no, PosConfirmAccent.Danger, enterCancels: true);
}
