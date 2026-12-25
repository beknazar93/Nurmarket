using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

#nullable enable

namespace NurMarketKassa.AvaloniaHost.Views
{
    // 2026-12-25 (аудит владельца №16, п. 3): переключатель «PIN владельца на продажу в минус кассиром» — настройка магазина на сервере
    // (PATCH settings/stock/ {"negative_sale_pin": bool}, ответ бэкенда #0019a). Виден владельцу/админу и только если сервер её понимает (признак negative_sale_pin).
    // По умолчанию выключена; сами ничего не включаем — только по нажатию владельца. 400 pin_not_set — понятный текст «сначала задайте PIN».
    public partial class PosSettingsWindow
    {
        private bool _negativeSalePinLoading;

        /// <summary>Показывать ли переключатель: сервер понимает настройку и вошёл владелец/админ (программа владельца — всегда владелец).</summary>
        internal static bool NegativeSalePinVisible() =>
            ServerCapabilities.Has(ServerCapabilities.NegativeSalePin) && (AppMode.IsOwner || EmployeeAccessGate.CurrentUserIsOwnerOrAdmin());

        private void WireNegativeSalePin()
        {
            var view = _operationsView;
            view.NegativeSalePinLabel.Text = Tr.T("PIN владельца на продажу в минус кассиром", "Кассир минуска сатканда ээсинин PIN коду", "Owner's PIN for cashier sales into negative stock",
                "Kasiyerin eksiye satışı için sahibin PIN'i", "Kassir minusga sotganda egasining PIN kodi");
            view.NegativeSalePinHint.Text = Tr.T(
                "Включено — если товара не хватает, кассир продаёт только после PIN владельца или администратора. Владельцу и админу PIN не нужен. Настройка общая для магазина, хранится на сервере.",
                "Күйгүзүлгөн — товар жетишпесе, кассир ээсинин же администратордун PIN кодунан кийин гана сатат. Ээсине жана админге PIN керек эмес. Жөндөө дүкөнгө жалпы, серверде сакталат.",
                "On — if stock is short, the cashier sells only after the owner's or administrator's PIN. The owner and admin need no PIN. The setting is shared by the shop and stored on the server.",
                "Açık — stok yetmezse kasiyer yalnızca sahibin veya yöneticinin PIN'inden sonra satar. Sahip ve yöneticiye PIN gerekmez. Ayar mağaza için ortaktır, sunucuda saklanır.",
                "Yoqilgan — mahsulot yetmasa, kassir faqat egasi yoki administrator PIN kodidan keyin sotadi. Egasi va adminga PIN kerak emas. Sozlama do'kon uchun umumiy, serverda saqlanadi.");
            view.NegativeSalePinCheck.IsCheckedChanged += NegativeSalePin_Changed;
            Opened += (_, _) => LoadNegativeSalePin();
        }

        private void LoadNegativeSalePin()
        {
            var view = _operationsView;
            view.NegativeSalePinCard.IsVisible = NegativeSalePinVisible();
            if (!view.NegativeSalePinCard.IsVisible)
                return;
            SetNegativeSalePinCheck(ServerStock.NegativeSalePinKnownOn);
            view.NegativeSalePinCheck.IsEnabled = false; // до ответа сервера — не даём переключить по устаревшему значению
            Task.Run(async () =>
            {
                bool? on = null;
                try { on = ServerStock.ParsePolicies(await StockServerApi.SettingsAsync().ConfigureAwait(false))?.NegativeSalePin; }
                catch (Exception ex) { PosLogger.Log($"Настройки: settings/stock/ не прочитаны ({ex.Message}) — PIN на продажу в минус по памяти.", "WARNING"); }
                Dispatcher.UIThread.Post(() =>
                {
                    if (on is { } value)
                        SetNegativeSalePinCheck(value);
                    view.NegativeSalePinCheck.IsEnabled = true;
                });
            }).FireAndForget("настройки: чтение negative_sale_pin");
        }

        private void SetNegativeSalePinCheck(bool on)
        {
            _negativeSalePinLoading = true;
            try { _operationsView.NegativeSalePinCheck.IsChecked = on; }
            finally { _negativeSalePinLoading = false; }
        }

        // без async void (FireAndForgetRatchetTests): задача с журналом ошибок
        private void NegativeSalePin_Changed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (_negativeSalePinLoading)
                return;
            SaveNegativeSalePinAsync().FireAndForget("настройки: запись negative_sale_pin");
        }

        private async Task SaveNegativeSalePinAsync()
        {
            var view = _operationsView;
            var want = view.NegativeSalePinCheck.IsChecked == true;
            view.NegativeSalePinCheck.IsEnabled = false;
            ShowNegativeSalePinStatus(null, false);
            try
            {
                var saved = await StockServerApi.SetNegativeSalePinAsync(want);
                SetNegativeSalePinCheck(saved);
                PosLogger.Log($"Настройки: PIN на продажу в минус кассиром — {(saved ? "включён" : "выключен")} (settings/stock/).", "INFO");
            }
            catch (Exception ex)
            {
                SetNegativeSalePinCheck(!want); // не сохранилось — возвращаем прежнее положение
                ShowNegativeSalePinStatus(StockServerApi.IsPinNotSet(ex) ? StockServerApi.PinNotSetText() : ServerOutageMonitor.UserText(ex), true);
                PosLogger.Log($"Настройки: negative_sale_pin не сохранён ({ex.Message}).", "WARNING");
            }
            finally
            {
                view.NegativeSalePinCheck.IsEnabled = true;
            }
        }

        private void ShowNegativeSalePinStatus(string? text, bool error)
        {
            var status = _operationsView.NegativeSalePinStatus;
            status.Text = text ?? "";
            status.IsVisible = !string.IsNullOrEmpty(text);
            if (error)
                status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable("BrushDanger"));
        }
    }
}
