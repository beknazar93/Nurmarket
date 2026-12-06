using System;
using System.Threading;
using System.Threading.Tasks;
using NurMarketKassa.AvaloniaHost.Views.Analytics;
using NurMarketKassa.Services;

#nullable disable

namespace NurMarketKassa.AvaloniaHost.Views
{
    /// <summary>06.12.2026 (владелец: «в аналитике оплата долга показать наличными или без наличными оплатили»): блок оплат долгов под способами
    /// оплаты. Грузится сам по себе — остальные цифры экрана его не ждут и не меняются.</summary>
    public partial class FinanceWindow
    {
        private DebtRepaymentsView _debtRepayments;

        private DebtRepaymentsView DebtRepaymentsBlock()
        {
            if (_debtRepayments == null)
                DebtRepaymentsHost.Content = _debtRepayments = new DebtRepaymentsView();
            return _debtRepayments;
        }

        /// <summary>Период, цифры которого сейчас на экране: при перечитывании того же периода (после каждой продажи) блок не мигает «Загружаем…».</summary>
        private (DateTime From, DateTime To)? _debtShownPeriod;

        private async Task ApplyDebtRepaymentsAsync(DateTime from, DateTime to, CancellationToken ct)
        {
            if (_debtShownPeriod != (from.Date, to.Date))
            {
                _debtShownPeriod = null;
                DebtRepaymentsBlock().ShowLoading();
            }
            try
            {
                var report = await DebtRepaymentsReport.LoadAsync(from, to, ct).ConfigureAwait(true);
                if (!ct.IsCancellationRequested)
                {
                    DebtRepaymentsBlock().Show(report);
                    _debtShownPeriod = (from.Date, to.Date);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Аналитика: оплаты долгов не показаны: {ex.Message}", "WARNING");
                if (!ct.IsCancellationRequested)
                {
                    DebtRepaymentsBlock().Show(new DebtRepaymentsReport());
                    _debtShownPeriod = null;
                }
            }
        }
    }
}
