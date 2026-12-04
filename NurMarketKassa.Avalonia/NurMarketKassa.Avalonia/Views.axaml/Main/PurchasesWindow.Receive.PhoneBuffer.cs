using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.PhoneLink;

namespace NurMarketKassa.AvaloniaHost.Views;

// 2026-12-04 («накопитель сканов с телефона»): накопленное телефоном переносится в «Приём товара» разом — так же, как если бы всё пропикали сканером
// (повтор кода — количество, штрихкод упаковки — N штук, весовая этикетка — вес). Во время сверки (В11) это сканы сверки. Незнакомые коды остаются в накопителе.
public partial class PurchasesWindow
{
    private async Task ReceiveOpenPhoneBufferAsync(ReceiveState s)
    {
        if (_receive != s || s.Posting)
            return;
        s.CommitPending?.Invoke();
        await PhoneScanBufferWindow.OpenAsync(this, T("Перенести в приём", "Кабыл алууга которуу", "Transfer to receiving", "Mal kabule aktar", "Qabulga ko'chirish"),
            items => ReceiveTakePhoneScansAsync(s, items)).ConfigureAwait(true);
        if (_receive == s)
            ReceiveFocusScan(s);
    }

    internal async Task<PhoneScanMove> ReceiveTakePhoneScansAsync(IReadOnlyList<PhoneScanItem> items) =>
        _receive is { } s ? await ReceiveTakePhoneScansAsync(s, items).ConfigureAwait(true) : PhoneScanMove.Nothing("—");

    private async Task<PhoneScanMove> ReceiveTakePhoneScansAsync(ReceiveState s, IReadOnlyList<PhoneScanItem> items)
    {
        if (_receive != s || s.Posting)
            return PhoneScanMove.Nothing(T("Приём сейчас занят — повторите.", "Кабыл алуу азыр бош эмес — кайталаңыз.", "Receiving is busy — try again.", "Mal kabul şu an meşgul — tekrar deneyin.", "Qabul hozir band — qayta urinib ko'ring."));
        s.CommitPending?.Invoke();
        var moved = new List<(string, int)>();
        var scans = 0;
        var serverDown = false;
        string? problem = null;
        ReceivingLineVm? last = null;
        foreach (var item in items)
        {
            try
            {
                var code = ProductCodeLookup.Normalize(item.Code);
                var (tile, weight, down) = await PhoneScanBufferWindow.ResolveAsync(code, serverDown).ConfigureAwait(true);
                serverDown = down;
                if (_receive != s)
                    break;
                if (tile is null)
                    continue; // незнакомый код остаётся в накопителе
                last = s.Verify ? ReceivePhoneVerify(s, tile, code, weight, item.Count) : ReceivePhoneAdd(s, tile, code, weight, item.Count);
                moved.Add((item.Code, item.Count));
                scans += item.Count;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Приём товара: накопленный код не перенесён ({ex.Message}).", "WARNING");
                problem = T("Часть кодов перенести не удалось: ", "Коддордун бир бөлүгү которулган жок: ", "Some codes could not be transferred: ", "Bazı kodlar aktarılamadı: ", "Ayrim kodlarni ko'chirib bo'lmadi: ") + ServerOutageMonitor.UserText(ex);
                break;
            }
        }
        if (_receive == s && last is not null)
        {
            s.RepeatGuard.Reset();
            ReceiveRender();
            _receiveDraft?.Touch();
            _receiveDraft?.Flush(wait: true); // 2026-12-04: накопитель сразу после этого опустеет — перенесённое уже должно лежать в черновике на диске
            ReceiveHighlight(s, last);
            ReceiveMessage(T($"Из телефона перенесено: кодов {moved.Count}, сканов {scans}.", $"Телефондон которулду: коддор {moved.Count}, скандар {scans}.",
                $"Transferred from the phone: codes {moved.Count}, scans {scans}.", $"Telefondan aktarıldı: kod {moved.Count}, okutma {scans}.", $"Telefondan ko'chirildi: kodlar {moved.Count}, skanlar {scans}."), notice: true);
            PosLogger.Log($"Приём товара: из накопителя телефона перенесено кодов {moved.Count}, сканов {scans}.", "STOCK");
        }
        return new PhoneScanMove(moved, items.Count - moved.Count, problem);
    }

    private ReceivingLineVm ReceivePhoneAdd(ReceiveState s, CatalogProductTileVm tile, string code, double? weight, int count)
    {
        var line = s.Lines.FirstOrDefault(x => !x.IsBonus && string.Equals(x.ProductId, tile.Id, StringComparison.OrdinalIgnoreCase));
        var pack = weight is null && (line is null || !line.PackMode) ? InvoiceBarcodeRules.PackFor(tile, code) : null;
        var quantity = (weight ?? pack?.Quantity ?? 1) * count;
        if (line is null)
        {
            line = PurchaseReceivingService.FromTile(tile, quantity);
            ReceiveInitLine(s, line);
            ReceivingListOrder.Place(s.Lines, line);
        }
        else if (weight is not null)
            line.Quantity += quantity;
        else
            ReceivingRepeatScan.AddTo(line, quantity); // в единицах колонки «Принимаем» (как скан)
        if (pack is not null && !line.PackMode)
            line.ScanPackNote = pack.Note;
        return line;
    }

    private ReceivingLineVm ReceivePhoneVerify(ReceiveState s, CatalogProductTileVm tile, string code, double? weight, int count)
    {
        var line = ReceivingScanVerify.Pick(ReceivingScanVerify.ByCode(s.Lines, code))
                   ?? ReceivingScanVerify.Pick(s.Lines.Where(l => string.Equals(l.ProductId, tile.Id, StringComparison.OrdinalIgnoreCase)));
        if (line is null)
        {
            line = PurchaseReceivingService.FromTile(tile, 0); // нет в накладной
            ReceiveInitLine(s, line);
            ReceivingListOrder.Place(s.Lines, line);
        }
        var pack = weight is null && !line.PackMode ? InvoiceBarcodeRules.PackFor(tile, code) : null;
        line.ScannedQty += (weight ?? pack?.Quantity ?? ReceivingScanVerify.Step(line, code)) * count;
        return line;
    }
}
