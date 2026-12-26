// 2026-12-23 (решение владельца): сервер отказал оплате 400 insufficient_stock — владелец/админ подтверждает продажу в минус, кассир — PIN владельца; повтор с allow_negative_stock: true
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.ViewModels.Main;

public sealed partial class BasketPanelViewModel
{
    /// <summary>2026-12-23: окно кассы подключает сюда вопрос PIN владельца (ExpiredSaleGuard.AskOwnerPinAsync — та же проверка на сервере, что у старого чека и просрочки;
    /// PIN нигде не хранится). null — PIN спросить нельзя, кассир продать в минус не может. 2026-12-23 (аудит №4, У-1): аргумент — пояснение «зачем PIN» в том же окне.</summary>
    public Func<string?, Task<bool>>? AskOwnerPin { get; set; }

    /// <summary>2026-12-26 (логи сервера: 400 pin_not_set): задан ли PIN владельца/админа (GET users/auth/pin/settings/ → has_pin). false — окно PIN не показываем;
    /// null или не подключено — окно как раньше.</summary>
    public Func<Task<bool?>>? OwnerPinIsSet { get; set; }

    /// <summary>2026-12-23: вопрос после 400 insufficient_stock. Владелец/админ — только подтверждение «Продать в минус»; кассир — «Продать по PIN владельца» и PIN.
    /// Возвращает, кто подтвердил (для журнала), или null — не подтверждено.</summary>
    private Task<string?> ConfirmSaleIntoMinusAsync(string? refusal) => ConfirmSaleIntoMinusCoreAsync(refusal, false);

    /// <param name="liftsStockBans">2026-12-24 (аудит кассы №9, Б-1): флаг снимет и запрет продажи просрочки/резерва магазина — в вопросе сказано об этом прямо.</param>
    private async Task<string?> ConfirmSaleIntoMinusCoreAsync(string? refusal, bool liftsStockBans)
    {
        var senior = EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();
        if (!senior && AskOwnerPin is null)
            return null;
        var question = (string.IsNullOrWhiteSpace(refusal) ? "" : refusal.Trim() + "\n\n") + (liftsStockBans ? StockBansLiftedWarning() + "\n\n" : "") + (senior
            ? Tr.T("Продать этот чек в минус? Остаток товара на складе станет отрицательным — пополните его приходом.",
                "Бул чекти минуска сатасызбы? Кампадагы товардын калдыгы терс болот — аны кириш менен толуктаңыз.",
                "Sell this receipt into negative stock? The stock balance will become negative — top it up with a receipt of goods.",
                "Bu fiş eksi stokla satılsın mı? Depodaki ürün bakiyesi eksiye düşecek — mal girişiyle tamamlayın.",
                "Bu chekni minusga sotasizmi? Ombordagi mahsulot qoldig'i manfiy bo'ladi — uni kirim bilan to'ldiring.")
            // 2026-12-23 (аудит №5 кассы, У-2): подходит PIN любого активного владельца ИЛИ администратора компании (ответ бэкенда) — так и пишем.
            : Tr.T("Продать в минус может владелец или администратор: нужен PIN владельца или администратора. Остаток товара на складе станет отрицательным.",
                "Минуска ээси же администратор сата алат: ээсинин же администратордун PIN коду керек. Кампадагы товардын калдыгы терс болот.",
                "Only the owner or an administrator can sell into negative stock: the owner's or administrator's PIN is needed. The stock balance will become negative.",
                "Eksi stokla yalnızca sahip veya yönetici satabilir: sahibin veya yöneticinin PIN'i gerekli. Depodaki ürün bakiyesi eksiye düşecek.",
                "Minusga faqat egasi yoki administrator sota oladi: egasi yoki administrator PIN kodi kerak. Ombordagi mahsulot qoldig'i manfiy bo'ladi."));
        if (senior)
        {
            if (!await _prompts.ConfirmAsync(question, Tr.T("Продать в минус", "Минуска сатуу", "Sell into negative", "Eksiye sat", "Minusga sotish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false))
                return null;
            return "владелец/админ " + CashierForJournal();
        }
        // 2026-12-23 (аудит №4 кассы, п. 10, У-1): кассиру — вопрос и PIN в ОДНОМ окне (текст отказа и «нужен PIN владельца» — пояснением в окне PIN; «Отмена» там же).
        // Раньше было два окна подряд: «Продать по PIN владельца?» и затем окно PIN.
        // 2026-12-26 (логи сервера: 4 попытки PIN — 4 ответа 400 pin_not_set): PIN задан не у всех компаний — сначала спрашиваем сервер (has_pin).
        // false — окно PIN не показываем (любой код получит отказ), кассиру — что делать владельцу. null (не узнали) — окно как раньше.
        bool? pinIsSet = null;
        try
        {
            if (OwnerPinIsSet is { } check)
                pinIsSet = await check().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PAY: настройки PIN владельца не прочитаны ({ex.GetType().Name}) — окно PIN как раньше.", "WARNING");
        }
        if (pinIsSet == false)
        {
            PosLogger.Log("PAY: продажа в минус — PIN владельца/админа не задан (has_pin=false), окно PIN не показано.", "WARNING");
            _prompts.ShowWarning((string.IsNullOrWhiteSpace(refusal) ? "" : refusal.Trim() + "\n\n") + ServerErrorCodes.OwnerPinNotSetForMinusText());
            return null;
        }
        var pinOk = false;
        try
        {
            pinOk = await AskOwnerPin!(question).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PAY: проверка PIN владельца для продажи в минус не удалась: {ex.Message}", "WARNING"); // сбой проверки = отказ
        }
        return pinOk ? "PIN владельца или администратора" : null; // 2026-12-23 (аудит №6, Н-5): сервер принимает и PIN админа и не говорит, чей он
    }

    /// <summary>2026-12-25 (аудит кассы №16, п. 6): PIN принят, а повтор с подтверждением сервер снова отклонил с pin_required (токен не пришёл, сброшен по сроку или смене кассира) —
    /// кассир видел «не хватает товара», хотя PIN ввёл верно. Теперь отдельный текст «PIN принят, но сервер не принял подтверждение — повторите» и строка в журнал.
    /// Другие исходы (успех, обычный отказ) не меняются.</summary>
    public static PosCheckoutResult PinAcceptedButRefusedAgain(PosCheckoutResult result, string approver, bool hadPinToken)
    {
        if (result.IsSuccess || !result.InsufficientStock || !result.StockPinRequired)
            return result;
        PosLogger.Log($"PAY: после подтверждения ({approver}) сервер снова потребовал PIN на продажу в минус; токен подтверждения {(hadPinToken ? "был отправлен" : "не получен или сброшен")}. Чек остался в кассе.", "WARNING");
        return PosCheckoutResult.InsufficientStockFailure(PinAcceptedButRefusedText(), result.InsufficientStockNote);
    }

    public static string PinAcceptedButRefusedText() =>
        Tr.T("PIN принят, но сервер не принял подтверждение. Чек остался в кассе — нажмите «Оплатить» ещё раз и введите PIN заново.",
            "PIN кабыл алынды, бирок сервер ырастоону кабыл алган жок. Чек кассада калды — «Төлөө» баскычын дагы басып, PIN кодду кайра киргизиңиз.",
            "The PIN was accepted, but the server did not accept the confirmation. The receipt is kept in the till — press “Pay” again and re-enter the PIN.",
            "PIN kabul edildi, ancak sunucu onayı kabul etmedi. Fiş kasada kaldı — «Öde»ye tekrar basın ve PIN'i yeniden girin.",
            "PIN qabul qilindi, lekin server tasdiqni qabul qilmadi. Chek kassada qoldi — «To'lash» tugmasini yana bosing va PIN kodni qaytadan kiriting.");

    private static string CashierForJournal() =>
        !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName! : PosApp.CurrentUserId ?? "?";

    /// <summary>2026-12-23: запись журнала «Некорректные чеки» (по-русски, как остальные записи журнала).</summary>
    public static string SaleIntoMinusJournalNote(string approver, string? shortage) =>
        $"Продано в минус после отказа «не хватает товара» — подтвердил: {approver}" + (string.IsNullOrWhiteSpace(shortage) ? "" : $"; нехватка: {shortage}");

    /// <summary>2026-12-24 (аудит кассы №9, Б-1): предупреждение в вопросе «продать в минус», когда флаг снимет и запреты продажи просрочки/резерва.</summary>
    public static string StockBansLiftedWarning() =>
        Tr.T("Внимание: в магазине запрещена продажа просроченных или зарезервированных товаров. Продажа в минус снимет и этот запрет для всего чека — если в чеке есть такой товар, он тоже будет продан. Проверьте чек перед подтверждением.",
            "Көңүл буруңуз: дүкөндө мөөнөтү өткөн же резервдеги товарларды сатууга тыюу салынган. Минуска сатуу бул тыюуну да бүт чек үчүн алып салат — чекте ушундай товар болсо, ал да сатылат. Ырастоодон мурун чекти текшериңиз.",
            "Warning: this shop forbids selling expired or reserved goods. Selling into negative stock lifts that ban for the whole receipt too — if the receipt has such an item, it will be sold as well. Check the receipt before confirming.",
            "Dikkat: mağazada son kullanma tarihi geçmiş veya rezerve ürünlerin satışı yasak. Eksi stokla satış bu yasağı da tüm fiş için kaldırır — fişte böyle bir ürün varsa o da satılır. Onaylamadan önce fişi kontrol edin.",
            "Diqqat: do'konda muddati o'tgan yoki zaxiradagi mahsulotlarni sotish taqiqlangan. Minusga sotish bu taqiqni ham butun chek uchun olib tashlaydi — chekda shunday mahsulot bo'lsa, u ham sotiladi. Tasdiqlashdan oldin chekni tekshiring.");

    /// <summary>2026-12-24 (аудит кассы №9, Ф-2): отказ по остатку при безнале (QR/карта/перевод, смешанная) — деньги покупатель уже мог перевести: сказать, что их вернуть.</summary>
    public static string SaleIntoMinusCancelledText(string? paymentMethod) =>
        paymentMethod is "transfer" or "mixed"
            ? SaleIntoMinusCancelledText() + " " + Tr.T(
                "Если покупатель уже оплатил по QR, карте или переводу — верните ему деньги (отмена в терминале или возврат через банк) или проведите чек заново после пополнения склада.",
                "Эгер сатып алуучу QR, карта же которуу менен төлөп койсо — акчасын кайтарыңыз (терминалда жокко чыгаруу же банк аркылуу кайтаруу) же кампаны толуктагандан кийин чекти кайра өткөрүңүз.",
                "If the customer has already paid by QR, card or transfer, give the money back (cancel on the terminal or refund through the bank) or record the receipt again after restocking.",
                "Müşteri QR, kart veya havale ile zaten ödediyse parasını iade edin (terminalde iptal veya banka üzerinden iade) ya da stoğu tamamladıktan sonra fişi yeniden işleyin.",
                "Agar xaridor QR, karta yoki o'tkazma orqali to'lab qo'ygan bo'lsa — pulini qaytaring (terminalda bekor qilish yoki bank orqali qaytarish) yoki omborni to'ldirgandan keyin chekni qayta o'tkazing.")
            : SaleIntoMinusCancelledText();

    public static string SaleIntoMinusCancelledText() =>
        Tr.T("Продажа не проведена: на складе не хватает товара. Товары в чеке сохранены — пополните склад или уберите товар из чека.",
            "Сатуу өткөрүлгөн жок: кампада товар жетишсиз. Чектеги товарлар сакталды — кампаны толуктаңыз же товарды чектен алып салыңыз.",
            "The sale was not recorded: not enough stock. The items in the receipt are kept — restock or remove the item from the receipt.",
            "Satış kaydedilmedi: depoda yeterli ürün yok. Fişteki ürünler korunuyor — stoğu tamamlayın veya ürünü fişten çıkarın.",
            "Savdo o'tkazilmadi: omborda mahsulot yetarli emas. Chekdagi mahsulotlar saqlangan — omborni to'ldiring yoki mahsulotni chekdan olib tashlang.");
}
