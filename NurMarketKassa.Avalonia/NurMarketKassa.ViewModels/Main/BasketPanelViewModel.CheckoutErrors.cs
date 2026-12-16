using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>2026-12-16 (аудит, дыра 11): отчёты об ошибках оплаты (печать, долг-предоплата, «смена не открыта») вынесены из BasketPanelViewModel.cs — чистый перенос членов, поведение не менялось.</summary>
public sealed partial class BasketPanelViewModel
{
    /// <summary>2026-10-04, п. 9: дождаться фоновой печати чека и, если чек не напечатан, сказать кассиру
    /// теми же словами, что и раньше (тогда — сразу после оплаты, до сброса чека).</summary>
    /// <summary>2026-12-05: учтена — спокойное подтверждение на месте «проверяет» (если строку уже сменило другое сообщение, не перебиваем).
    /// Не подтверждена — тост и строка под чеком (когда она свободна): сначала проверить долг, деньги повторно не брать.</summary>
    private async Task ReportDebtPrepaymentAsync(Task<DebtPrepaymentOutcome> check, string? checkingMessage)
    {
        try
        {
            var outcome = await check.ConfigureAwait(false);
            if (!outcome.Confirmed)
                CatalogCacheService.RaiseToast(outcome.Message, true);
            await RunOnUiThreadAsync(() =>
            {
                if (string.Equals(CartMessage, checkingMessage, StringComparison.Ordinal) || (!outcome.Confirmed && !HasCartMessage))
                    CartMessage = outcome.Message;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: итог проверки предоплаты долга не показан: {ex.Message}", "PAYMENT");
        }
    }

    private async Task ReportReceiptNotPrintedAsync(Task<bool> printTask, bool savedOffline)
    {
        bool printed;
        try
        {
            printed = await printTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: фоновая печать чека упала: {ex.Message}", "PRINTER");
            printed = false;
        }

        if (printed)
            return;

        PosLogger.Log("PAY: чек не напечатан (печать после оплаты, в фоне) — кассиру показано сообщение.", "PRINTER");
        var message = savedOffline
            ? Tr.T("Продажа сохранена, но чек не напечатан; используйте повторную печать.",
                "Сатуу сакталды, бирок чек басылган жок; чекти кайра басып чыгарыңыз.",
                "The sale is saved, but the receipt wasn't printed; use reprint.",
                "Satış kaydedildi ancak fiş yazdırılmadı; yeniden yazdırmayı kullanın.",
                "Sotuv saqlandi, lekin chek chop etilmadi; qayta chop etishdan foydalaning.")
            : Tr.T("Оплата выполнена, но чек не напечатан; используйте повторную печать.",
                "Төлөм аткарылды, бирок чек басылган жок; чекти кайра басып чыгарыңыз.",
                "Payment completed, but the receipt wasn't printed; use reprint.",
                "Ödeme tamamlandı ancak fiş yazdırılmadı; yeniden yazdırmayı kullanın.",
                "To'lov amalga oshirildi, lekin chek chop etilmadi; qayta chop etishdan foydalaning.");
        try
        {
            await RunOnUiThreadAsync(() => CartMessage = message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: сообщение «чек не напечатан» не показано: {ex.Message}", "PRINTER");
        }
    }

    /// <summary>2026-12-16 (дыра 3): окно «Проводим оплату…» закрыто ради вопроса «открыть смену?»; перед показом ошибки открываем его снова — окно результата показывается в нём
    /// (без окна ShowPaymentResultAsync ничего не показывает и кассир не увидит причину).</summary>
    private async Task ReopenProcessingForResultAsync(double totalDue, PaymentWaitState wait)
    {
        if (_checkoutUiFlow != null)
            await _checkoutUiFlow.ShowPaymentProcessingAsync(totalDue, wait.Snapshot).ConfigureAwait(false);
    }

    /// <summary>Отличает отказ сервера "смена не открыта" от прочих ошибок оплаты (нехватка
    /// наличных, сбой сети и т.п.) по тексту ответа или по коду shift_not_open — логика в ShiftRefusal (2026-12-16: вынесена для тестов, добавлен код).</summary>
    internal static bool LooksLikeShiftNotOpenError(string? error) => ShiftRefusal.LooksLikeShiftNotOpen(error);
}
