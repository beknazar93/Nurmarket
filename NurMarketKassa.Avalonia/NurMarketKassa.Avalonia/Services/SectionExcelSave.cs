using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-23 (аудит владельца №6, п. 9): «Excel» для вкладок и окон, у которых нет кнопки оболочки (ABC×XYZ, «Партии» и «Разбор товара»):
/// те же шаги, что у кнопки Excel оболочки владельца (OwnerShellWindow.ExportSectionExcelAsync) — право «Выгрузка отчётов», тариф, выбор файла, запись, сообщение.</summary>
public static class SectionExcelSave
{
    public static async Task SaveAsync(Visual anchor, Func<SectionTable?> build)
    {
        var window = TopLevel.GetTopLevel(anchor) as Window;
        if (window is null)
            return;
        if (!FuncRightGate.Allow(window, FuncRights.ExportReports))
            return;
        var caption = window.Title ?? "";
        try
        {
            if (!TariffGate.CanUseAnalyticsExport)
            {
                PosMessageBox.Show(window, TariffGate.AnalyticsExportLockedMessage, caption);
                return;
            }
            var table = build();
            if (table is null || table.Rows.Count == 0)
            {
                PosMessageBox.Show(window, Tr.T("Выгружать пока нечего: данные ещё не загружены или список пуст.", "Чыгара турган нерсе жок: маалымат жүктөлө элек же тизме бош.",
                    "Nothing to export yet: the data is not loaded or the list is empty.", "Henüz aktarılacak bir şey yok: veri yüklenmedi veya liste boş.", "Hozircha chiqariladigan narsa yo'q: ma'lumot yuklanmagan yoki ro'yxat bo'sh."), caption);
                return;
            }
            var shop = ReportShopName.Current;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить в Excel", "Excel'ге сактоо", "Save to Excel", "Excel olarak kaydet", "Excel'ga saqlash"),
                SuggestedFileName = SectionTableExport.SuggestFileName(table, shop),
                FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
            }).ConfigureAwait(true);
            if (file is null)
                return;
            var path = ExportFileBridge.PathFor(file);
            await Task.Run(() => SectionTableExport.ExportToExcel(path, table, shop)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            PosMessageBox.Show(window, Tr.T($"Файл сохранён: {path}", $"Файл сакталды: {path}", $"File saved: {path}", $"Dosya kaydedildi: {path}", $"Fayl saqlandi: {path}"), caption);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Выгрузка в Excel не удалась: {ex}", "WARNING");
            PosMessageBox.Show(window, Tr.T("Не удалось сохранить файл: ", "Файлды сактоо мүмкүн болгон жок: ", "Could not save the file: ", "Dosya kaydedilemedi: ", "Faylni saqlab bo'lmadi: ")
                + ServerOutageMonitor.FriendlyError(ex), caption);
        }
    }
}
