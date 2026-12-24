namespace NurMarketKassa.Services;

public static class PaymentErrorMessages
{
    public static string DiscountFailure => Tr.T(
        "Не удалось выполнить оплату. Проверьте параметры скидки.",
        "Төлөм аткарылган жок. Арзандатуунун параметрлерин текшериңиз.",
        "Payment failed. Check the discount settings.",
        "Ödeme yapılamadı. İndirim ayarlarını kontrol edin.",
        "To'lovni amalga oshirib bo'lmadi. Chegirma parametrlarini tekshiring.");

    public static string GenericFailure => Tr.T(
        "Не удалось выполнить оплату. Попробуйте ещё раз или обратитесь к администратору.",
        "Төлөм аткарылган жок. Кайра аракет кылыңыз же администраторго кайрылыңыз.",
        "Payment failed. Try again or contact your administrator.",
        "Ödeme yapılamadı. Tekrar deneyin veya yöneticinize başvurun.",
        "To'lovni amalga oshirib bo'lmadi. Qayta urinib ko'ring yoki administratorga murojaat qiling.");

    public static bool LooksLikeDiscountError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        return message.Contains("order_discount", StringComparison.OrdinalIgnoreCase)
               || message.Contains("non_field_errors", StringComparison.OrdinalIgnoreCase)
               || message.Contains("фиксированную скидку", StringComparison.OrdinalIgnoreCase)
               || message.Contains("скидку в процентах", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-10-29 (аварийный аудит кассы, п. 9): касса не смогла записать чек в локальную базу — база занята другой
    /// программой (5/6), диск полон (13), ошибка диска (10), база только для чтения (8) или повреждена (11/26). Деньги не принимать.</summary>
    public static bool IsLocalStorageFailure(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is Microsoft.Data.Sqlite.SqliteException sql && sql.SqliteErrorCode is 5 or 6 or 8 or 10 or 11 or 13 or 26)
                return true;
            if (e is IOException io && (io.HResult & 0xFFFF) is 112 or 39) // ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL
                return true;
        }
        return false;
    }

    public static string LocalStorageFailure => Tr.T(
        "Касса не может записать чек на диск (база занята или нет места на диске) — деньги не принимайте. Закройте лишние программы, освободите место и повторите оплату; если не помогает — перезапустите кассу. Товары в чеке сохранены.",
        "Касса чекти дискке жаза албай жатат (база бош эмес же дискте орун жок) — акча албаңыз. Ашыкча программаларды жаап, орун бошотуп, төлөмдү кайталаңыз; жардам бербесе — кассаны кайра жандырыңыз. Чектеги товарлар сакталды.",
        "The till cannot write the receipt to disk (the database is busy or the disk is full) — do not take money. Close extra programs, free up disk space and repeat the payment; if it does not help, restart the till. The items in the receipt are kept.",
        "Kasa fişi diske yazamıyor (veritabanı meşgul veya disk dolu) — para almayın. Gereksiz programları kapatın, yer açın ve ödemeyi tekrarlayın; işe yaramazsa kasayı yeniden başlatın. Fişteki ürünler korunuyor.",
        "Kassa chekni diskka yoza olmayapti (baza band yoki diskda joy yo'q) — pul olmang. Ortiqcha dasturlarni yoping, joy bo'shating va to'lovni takrorlang; yordam bermasa — kassani qayta ishga tushiring. Chekdagi mahsulotlar saqlangan.");

    public static string ForCashier(Exception ex)
    {
        if (IsLocalStorageFailure(ex))
            return LocalStorageFailure;

        if (ex is ApiException api)
        {
            // 2026-11-13 (сервер bc1112): отказ «скидка ниже закупки без права can_sell_below_cost» — раньше мог попасть под общий «ошибка скидки» или сырой ответ.
            if (BelowCostGuard.IsServerDenial(api))
                return BelowCostGuard.ServerDeniedText(api, null);

            // 2026-11-13 (сервер sn1311): serial_already_sold / serial_count_mismatch / serial_duplicate_in_line / serial_too_long — понятный текст, чек остаётся в кассе.
            if (ServerErrorCodes.SerialFriendly(api) is { } serialText)
                return serialText;

            // 2026-11-14 (ответ Умара 13.11 вечер): sale_unit_conflict / sale_unit_not_found / quantity_step_mismatch / quantity_below_min / object_not_found / credit_limit_exceeded — понятный текст
            // (до общего «корзина не найдена» для 404: object_not_found и sale_unit_not_found тоже 404). Предложение «провести с превышением лимита» — только в быстрой оплате (BasketPanelViewModel спрашивает владельца).
            if (ServerErrorCodes.HardwareFriendly(api) is { } hardwareText)
                return hardwareText;

            // 2026-11-21 («Базар», модуль currencies; ответ сервера 20.11 В.19): currency_amount_mismatch / currency_unknown / currency_rate_required — понятный текст.
            if (BazaarCurrencies.ServerErrorText(ServerErrorCodes.Code(api)) is { } currencyText)
                return currencyText;

            // 2026-12-16 (аудит 16.12, дыра 3): сервер отказал кодом shift_not_open — понятный текст; окно кассы по нему же предложит открыть смену и провести чек (ShiftRefusal).
            if (ShiftRefusal.IsShiftNotOpenCode(api))
                return ShiftRefusal.ShiftNotOpenText;

            // 2026-12-22 (ответ бэкенда #0012a): 400 insufficient_stock (продажа в минус выключена, остатка не хватило) — понятный текст с товаром и количеством, а не слово сервера.
            if (ServerErrorCodes.InsufficientStockText(api) is { } stockText)
                return stockText;

            if (LooksLikeDiscountError(api.Message))
                return DiscountFailure;

            if (api.StatusCode == 404)
            {
                return Tr.T("Сервер не нашёл активную корзину для оплаты. " +
                            "Товары сохранены — повторите оплату или обновите кассу.",
                    "Сервер төлөм үчүн активдүү себетти тапкан жок. " +
                    "Товарлар сакталды — төлөмдү кайталаңыз же кассаны жаңылаңыз.",
                    "The server couldn't find an active cart for payment. " +
                    "The items are saved — retry the payment or refresh the till.",
                    "Sunucu ödeme için aktif sepet bulamadı. " +
                    "Ürünler kaydedildi — ödemeyi tekrarlayın veya kasayı yenileyin.",
                    "Server to'lov uchun faol savatni topmadi. " +
                    "Mahsulotlar saqlandi — to'lovni takrorlang yoki kassani yangilang.");
            }

            // 2026-09-28, стресс-тест: на 21-й продаже сервер NurCRM ответил 502, и кассир увидел
            // голое «error code: 502». Ошибки 5xx — сбой на стороне сервера: деньги не списаны,
            // чек остаётся в кассе, оплату можно просто повторить.
            if (api.StatusCode is >= 500 and <= 599)
            {
                return Tr.T($"Сервер NurCRM временно не отвечает (ошибка {api.StatusCode}). " +
                            "Деньги не списаны, чек сохранён — повторите оплату через минуту.",
                    $"NurCRM сервери убактылуу жооп бербей жатат ({api.StatusCode} катасы). " +
                    "Акча алынган жок, чек сакталды — бир мүнөттөн кийин төлөмдү кайталаңыз.",
                    $"The NurCRM server is temporarily not responding (error {api.StatusCode}). " +
                    "No money was taken, the receipt is saved — retry the payment in a minute.",
                    $"NurCRM sunucusu geçici olarak yanıt vermiyor (hata {api.StatusCode}). " +
                    "Para alınmadı, fiş kaydedildi — bir dakika sonra ödemeyi tekrarlayın.",
                    $"NurCRM serveri vaqtincha javob bermayapti ({api.StatusCode} xatosi). " +
                    "Pul yechilmadi, chek saqlandi — bir daqiqadan so'ng to'lovni takrorlang.");
            }

            return string.IsNullOrWhiteSpace(api.Message) ? GenericFailure : api.Message;
        }

        return string.IsNullOrWhiteSpace(ex.Message) ? GenericFailure : ex.Message;
    }

    public static void Log(string context, Exception ex) =>
        PosLogger.Log($"{context}: {ex}", "PAYMENT ERROR");
}
