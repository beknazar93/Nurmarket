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
        // 2026-12-26 (аудит владельца): переключатель доступен только когда настройка прочитана с сервера, не идёт запись и включена «Продажа в минус».
        private bool _negativeSalePinReadOk;
        private bool _negativeSalePinSaving;
        private string? _negativeSalePinError;

        /// <summary>2026-12-26 (аудит владельца): почему PIN недоступен, пока «Продажа в минус» выключена.</summary>
        public static string NegativeSalePinNeedsMinusText() => Tr.T(
            "Сначала включите «Продавать товар без остатка (в минус)» выше — без неё кассир в минус не продаёт и PIN не нужен.",
            "Адегенде жогорудагы «Калдыксыз товар сатуу (минуска)» күйгүзүңүз — ансыз кассир минуска сатпайт жана PIN керек эмес.",
            "First turn on “Sell items without stock (into negative)” above — without it the cashier can't sell into negative and no PIN is needed.",
            "Önce yukarıdaki «Stoksuz ürün sat (eksiye)» seçeneğini açın — o olmadan kasiyer eksiye satamaz ve PIN gerekmez.",
            "Avval yuqoridagi «Qoldiqsiz mahsulot sotish (minusga)» ni yoqing — usiz kassir minusga sotmaydi va PIN kerak emas.");

        /// <summary>2026-12-26 (аудит владельца): настройку не удалось прочитать с сервера — переключатель не включаем (значение по памяти могло устареть).</summary>
        public static string NegativeSalePinReadFailedText() => Tr.T(
            "Не удалось прочитать настройку с сервера — переключатель недоступен. Откройте настройки ещё раз, когда будет связь.",
            "Жөндөөнү серверден окуу мүмкүн болгон жок — которгуч жеткиликсиз. Байланыш болгондо жөндөөлөрдү кайра ачыңыз.",
            "Couldn't read the setting from the server — the switch is unavailable. Open the settings again when you're online.",
            "Ayar sunucudan okunamadı — anahtar kullanılamıyor. Bağlantı olduğunda ayarları yeniden açın.",
            "Sozlamani serverdan o'qib bo'lmadi — kalit mavjud emas. Aloqa bo'lganda sozlamalarni qayta oching.");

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
            // 2026-12-26 (аудит владельца): «Продажа в минус» переключили — PIN становится доступным/недоступным сразу (свой обработчик, тумблер минуса не трогаем).
            view.SellWithoutStockCheck.IsCheckedChanged += (_, _) => UpdateNegativeSalePinState();
            Opened += (_, _) => LoadNegativeSalePin();
        }

        /// <summary>2026-12-26 (аудит владельца): доступность переключателя PIN и пояснение под ним.</summary>
        private void UpdateNegativeSalePinState()
        {
            var view = _operationsView;
            var minusOn = view.SellWithoutStockCheck.IsChecked == true;
            view.NegativeSalePinCheck.IsEnabled = _negativeSalePinReadOk && !_negativeSalePinSaving && minusOn;
            if (_negativeSalePinError is { } error)
                ShowNegativeSalePinStatus(error, true);
            else if (!minusOn)
                ShowNegativeSalePinStatus(NegativeSalePinNeedsMinusText(), false);
            else
                ShowNegativeSalePinStatus(null, false);
        }

        private void LoadNegativeSalePin()
        {
            var view = _operationsView;
            view.NegativeSalePinCard.IsVisible = NegativeSalePinVisible();
            if (!view.NegativeSalePinCard.IsVisible)
                return;
            SetNegativeSalePinCheck(ServerStock.NegativeSalePinKnownOn);
            _negativeSalePinReadOk = false; // до ответа сервера — не даём переключить по устаревшему значению
            _negativeSalePinError = null;
            UpdateNegativeSalePinState();
            Task.Run(async () =>
            {
                bool? on = null;
                try { on = ServerStock.ParsePolicies(await StockServerApi.SettingsAsync().ConfigureAwait(false))?.NegativeSalePin; }
                catch (Exception ex) { PosLogger.Log($"Настройки: settings/stock/ не прочитаны ({ex.Message}) — переключатель PIN на продажу в минус недоступен.", "WARNING"); }
                Dispatcher.UIThread.Post(() =>
                {
                    // 2026-12-26 (аудит владельца): при сбое чтения (или без поля в ответе) переключатель НЕ включаем — раньше он становился доступным по значению из памяти.
                    _negativeSalePinReadOk = on is not null;
                    if (on is { } value)
                        SetNegativeSalePinCheck(value);
                    else
                        _negativeSalePinError = NegativeSalePinReadFailedText();
                    UpdateNegativeSalePinState();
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
            _negativeSalePinSaving = true;
            _negativeSalePinError = null;
            UpdateNegativeSalePinState();
            try
            {
                var saved = await StockServerApi.SetNegativeSalePinAsync(want);
                SetNegativeSalePinCheck(saved);
                PosLogger.Log($"Настройки: PIN на продажу в минус кассиром — {(saved ? "включён" : "выключен")} (settings/stock/).", "INFO");
            }
            catch (Exception ex)
            {
                SetNegativeSalePinCheck(!want); // не сохранилось — возвращаем прежнее положение
                _negativeSalePinError = StockServerApi.IsPinNotSet(ex) ? StockServerApi.PinNotSetText() : ServerOutageMonitor.UserText(ex);
                PosLogger.Log($"Настройки: negative_sale_pin не сохранён ({ex.Message}).", "WARNING");
            }
            finally
            {
                _negativeSalePinSaving = false;
                UpdateNegativeSalePinState();
            }
        }

        private void ShowNegativeSalePinStatus(string? text, bool error)
        {
            var status = _operationsView.NegativeSalePinStatus;
            status.Text = text ?? "";
            status.IsVisible = !string.IsNullOrEmpty(text);
            // 2026-12-26: пояснение (не ошибка) — снова серым; раньше цвет ошибки оставался навсегда
            status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable(error ? "BrushDanger" : "BrushTextSoft"));
        }
    }
}
