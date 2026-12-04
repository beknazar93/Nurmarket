using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.PhoneLink;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-04 («накопитель сканов с телефона»): накопленное переносится в «Склад → Приёмка» и в ревизию («инвентаризацию») разом, как если бы всё пропикали сканером.
// Незнакомые коды остаются в накопителе — новый товар молча пачкой не создаётся.
public partial class WarehouseWindow
{
    private void InitPhoneBuffer()
    {
        var button = new Avalonia.Controls.Button { Name = "ReceivingPhoneButton", MinHeight = 44 };
        button.Classes.Add("SecondaryButton");
        button.Click += async (_, _) =>
        {
            CommitReceivingEdit();
            await PhoneScanBufferWindow.OpenAsync(this, Tr.T("Перенести в приёмку", "Кабыл алууга которуу", "Transfer to receiving", "Mal kabule aktar", "Qabulga ko'chirish"),
                ReceivingTakePhoneScansAsync).ConfigureAwait(true);
            ReceivingScanBox.Focus();
        };
        PhoneScanBufferWindow.WatchEntry(button);
        ReceivingToolsWrap.Children.Add(button);
    }

    internal async Task<PhoneScanMove> ReceivingTakePhoneScansAsync(IReadOnlyList<PhoneScanItem> items)
    {
        CommitReceivingEdit();
        var moved = new List<(string, int)>();
        var serverDown = false;
        string? problem = null;
        foreach (var item in items)
        {
            try
            {
                var code = ProductCodeLookup.Normalize(item.Code);
                if (TryReceiveVariantScan(code, item.Count)) // этикетка размера
                {
                    moved.Add((item.Code, item.Count));
                    continue;
                }
                var (tile, weight, down) = await PhoneScanBufferWindow.ResolveAsync(code, serverDown).ConfigureAwait(true);
                serverDown = down;
                if (tile is null)
                    continue;
                // Весовая этикетка несёт вес одной покупки — каждый скан добавляется отдельно; обычный код — одним добавлением с количеством.
                for (var i = 0; i < (weight is null ? 1 : item.Count); i++)
                {
                    _viewModel.RepeatScanGuard.Reset(); // перенос — не «повторный скан»: «Сколько штук?» не спрашиваем
                    await _viewModel.HandleReceivingScanAsync(code, weight is null ? item.Count : 1).ConfigureAwait(true);
                }
                moved.Add((item.Code, item.Count));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Приёмка: накопленный код не перенесён ({ex.Message}).", "WARNING");
                problem = Tr.T("Часть кодов перенести не удалось: ", "Коддордун бир бөлүгү которулган жок: ", "Some codes could not be transferred: ", "Bazı kodlar aktarılamadı: ", "Ayrim kodlarni ko'chirib bo'lmadi: ")
                          + ServerOutageMonitor.UserText(ex);
                break;
            }
        }
        _viewModel.RepeatScanGuard.Reset();
        ReceivingQuantityBox.Text = "1";
        RefreshReceivingSummary();
        if (moved.Count > 0)
            _receivingDraft?.Flush(wait: true); // 2026-12-04: накопитель сразу после этого опустеет — перенесённое уже должно лежать в черновике на диске
        PosLogger.Log($"Приёмка: из накопителя телефона перенесено кодов {moved.Count}.", "STOCK");
        return new PhoneScanMove(moved, items.Count - moved.Count, problem);
    }

    private async Task RevisionOpenPhoneBufferAsync()
    {
        if (_rev is null)
            return;
        RevisionCommitPending();
        await PhoneScanBufferWindow.OpenAsync(this, RevT("Перенести в ревизию", "Ревизияга которуу", "Transfer to stocktake", "Sayıma aktar", "Inventarizatsiyaga ko'chirish"),
            RevisionTakePhoneScansAsync).ConfigureAwait(true);
        RevisionFocusScan();
    }

    /// <summary>Каждый накопленный скан = +1 (у кода упаковки — её количество, у весовой этикетки — вес).</summary>
    internal async Task<PhoneScanMove> RevisionTakePhoneScansAsync(IReadOnlyList<PhoneScanItem> items)
    {
        if (_rev is not { } s || s.IsLocked)
            return PhoneScanMove.Nothing(RevT("Ревизия отправляется на сервер — менять подсчёт нельзя.", "Ревизия серверге жөнөтүлүп жатат — саноону өзгөртүүгө болбойт.",
                "The stocktake is being sent to the server — the count cannot be changed.", "Sayım sunucuya gönderiliyor — sayım değiştirilemez.", "Inventarizatsiya serverga yuborilmoqda — hisobni o'zgartirib bo'lmaydi."));
        RevisionCommitPending();
        var moved = new List<(string, int)>();
        var serverDown = false;
        string? problem = null;
        RevisionRow? last = null;
        foreach (var item in items)
        {
            try
            {
                var code = ProductCodeLookup.Normalize(item.Code);
                var match = s.FindByCode(code);
                double step;
                RevisionRow? row;
                if (match is { Kind: not RevisionMatchKind.External })
                {
                    row = match.Row;
                    step = match.PackageQuantity > 0 ? match.PackageQuantity : 1;
                }
                else
                {
                    var (tile, weight, down) = await PhoneScanBufferWindow.ResolveAsync(code, serverDown).ConfigureAwait(true);
                    serverDown = down;
                    if (!ReferenceEquals(_rev, s))
                        break;
                    row = match?.Row ?? (tile is null ? null : s.AddCatalogProduct(CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, tile.Id, StringComparison.OrdinalIgnoreCase)) ?? tile));
                    step = weight ?? 1;
                }
                if (row is null || !s.AddFact(row, step * item.Count))
                    continue; // незнакомый код или товар с размерами — остаётся в накопителе
                moved.Add((item.Code, item.Count));
                last = row;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Ревизия: накопленный код не перенесён ({ex.Message}).", "WARNING");
                problem = Tr.T("Часть кодов перенести не удалось: ", "Коддордун бир бөлүгү которулган жок: ", "Some codes could not be transferred: ", "Bazı kodlar aktarılamadı: ", "Ayrim kodlarni ko'chirib bo'lmadi: ")
                          + ServerOutageMonitor.UserText(ex);
                break;
            }
        }
        if (ReferenceEquals(_rev, s) && last is not null)
        {
            RevisionRebuildView(false);
            RevisionRefreshTotals();
            RevisionSetCurrent(last, focusFact: false, RevT($"Из телефона перенесено кодов: {moved.Count}", $"Телефондон которулган коддор: {moved.Count}", $"Codes transferred from the phone: {moved.Count}",
                $"Telefondan aktarılan kod: {moved.Count}", $"Telefondan ko'chirilgan kodlar: {moved.Count}"));
            s.SaveDraftNow(); // 2026-12-04: накопитель сразу после этого опустеет — подсчёт уже должен лежать в черновике на диске
            PosLogger.Log($"Ревизия: из накопителя телефона перенесено кодов {moved.Count}.", "STOCK");
        }
        return new PhoneScanMove(moved, items.Count - moved.Count, problem);
    }
}
