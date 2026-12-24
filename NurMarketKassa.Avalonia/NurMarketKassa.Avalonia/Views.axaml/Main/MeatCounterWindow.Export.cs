using Avalonia.Controls;
using Avalonia.Platform.Storage;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-22 (аудит программы владельца 22.12, п. 7): «Выгрузить в Excel» на вкладках «Отчёт» и «По тушам» — как в остальных отчётах владельца
/// (тариф — <see cref="TariffGate.CanUseAnalyticsExport"/>, файл — через выбор места, шапка — компания и период). Таблицы — <see cref="MeatReportExport"/>, те же цифры, что на экране.</summary>
public sealed partial class MeatCounterWindow
{
    /// <summary>Для проверок: таблицы выгрузки вкладок (без окна выбора файла).</summary>
    public IReadOnlyList<SectionTable> MeatExportTablesForTests => BuildMeatExportTables();

    public IReadOnlyList<SectionTable> CarcassExportTablesForTests => BuildCarcassExportTable();

    private IReadOnlyList<SectionTable> BuildMeatExportTables() =>
        MeatReportExport.MeatTable(_result, _range.From, _range.To, CanSee) is { } t ? [t] : [];

    private IReadOnlyList<SectionTable> BuildCarcassExportTable() =>
        new[]
        {
            MeatReportExport.CarcassTable(_cReport, _cRange.From, _cRange.To, CanSee), MeatReportExport.CarcassPartsTable(_cReport, _cRange.From, _cRange.To, CanSee),
            // 2026-12-23 (аудит владельца №4, п. 6): «По дням» (если загружены) — отдельным листом, с пометкой о пределе чеков, как на экране
            MeatReportExport.CarcassDaysTable(_cDays, _cRange.From, _cRange.To, CanSee,
                _cDays is { Truncated: true } dt ? DaysTruncatedText(dt.Rows.Count > 0 ? dt.Rows.Min(r => r.Day) : null) : null,
                _cDays is { Failed: > 0 } df ? DaysFailedText(df.Failed) : null),
        }
            .Where(t => t is not null).Select(t => t!).ToList();

    private async Task ExportMeatTableAsync(IReadOnlyList<SectionTable> tables)
    {
        void Say(string text)
        {
            // сообщение — в строку состояния той вкладки, с которой выгружали
            if (ReferenceEquals(_tabs.SelectedItem, _carcassTab))
                _cStatus.Text = text;
            else
                _status.Text = text;
        }

        if (tables.Count == 0 || tables[0].Rows.Count == 0)
        {
            Say(Tr.T("Выгружать пока нечего: данные ещё не загружены или список пуст.", "Чыгара турган нерсе жок: маалымат жүктөлө элек же тизме бош.",
                "Nothing to export yet: the data is not loaded or the list is empty.", "Henüz aktarılacak bir şey yok: veri yüklenmedi veya liste boş.",
                "Hozircha chiqariladigan narsa yo'q: ma'lumot yuklanmagan yoki ro'yxat bo'sh."));
            return;
        }
        // 2026-12-23: аудит владельца №3 — право «Выгрузка отчётов» и здесь (раньше проверялся только тариф).
        if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(TopLevel.GetTopLevel(this) as Window, NurMarketKassa.Services.FuncRights.ExportReports))
            return;
        if (!TariffGate.CanUseAnalyticsExport)
        {
            Say(TariffGate.AnalyticsExportLockedMessage);
            return;
        }
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
                return;
            var shop = ReportShopName.Current;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Tr.T("Сохранить отчёт в Excel", "Отчётту Excel форматында сактоо", "Save the report to Excel", "Raporu Excel olarak kaydet", "Hisobotni Excel formatida saqlash"),
                SuggestedFileName = SectionTableExport.SuggestFileName(tables[0], shop),
                FileTypeChoices = [new FilePickerFileType("Excel") { Patterns = ["*.xlsx"] }],
            }).ConfigureAwait(true);
            if (file is null)
                return;
            var path = ExportFileBridge.PathFor(file);
            await Task.Run(() => MeatReportExport.ExportToExcel(path!, tables, shop)).ConfigureAwait(true);
            path = await ExportFileBridge.CompleteAsync(file, path).ConfigureAwait(true);
            Say(Tr.T("Отчёт сохранён", "Отчёт сакталды", "Report saved", "Rapor kaydedildi", "Hisobot saqlandi") + $": {path}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: Excel не сохранён: {ex.Message}", "WARNING");
            Say(Tr.T("Не удалось сохранить: ", "Сактоо мүмкүн болгон жок: ", "Couldn't save: ", "Kaydedilemedi: ", "Saqlab bo'lmadi: ") + ServerOutageMonitor.FileFailureText(ex));
        }
    }
}
