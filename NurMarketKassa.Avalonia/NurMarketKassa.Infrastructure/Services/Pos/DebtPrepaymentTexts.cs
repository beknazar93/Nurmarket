using System.Globalization;
using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (живая проверка на NBS: сервер записал предоплату 20 сом сразу, а касса предлагала «если долг не уменьшится, введите оплату вручную» — кассир мог
/// принять деньги второй раз): тексты кассиру о предоплате продажи «в долг». Ни один не предлагает брать деньги или вносить оплату вручную, пока исход не проверен.
/// Сама отправка предоплаты и ключи повтора — прежние (PosCheckoutService.TryApplyInitialDebtPaymentAsync).</summary>
public static class DebtPrepaymentTexts
{
    private static string Sum(double amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Сразу после продажи: проверка на сервере ещё идёт.</summary>
    public static string Checking(double amount)
    {
        var sum = Sum(amount);
        return Tr.T($"Продажа оформлена в долг. Предоплата {sum} сом отправлена с чеком, касса проверяет, учтена ли она. Деньги повторно не принимайте и вручную не вносите.",
            $"Сатуу карызга жазылды. {sum} сом алдын ала төлөм чек менен жөнөтүлдү, касса анын эсепке алынганын текшерип жатат. Акчаны кайра албаңыз жана кол менен киргизбеңиз.",
            $"The sale was recorded on credit. The prepayment of {sum} som was sent with the receipt; the till is checking that it was counted. Do not take the money again and do not enter it by hand.",
            $"Satış veresiye olarak kaydedildi. {sum} som ön ödeme fişle gönderildi, kasa sayılıp sayılmadığını kontrol ediyor. Parayı tekrar almayın ve elle girmeyin.",
            $"Sotuv qarzga rasmiylashtirildi. {sum} so'm oldindan to'lov chek bilan yuborildi, kassa u hisobga olinganini tekshirmoqda. Pulni qayta olmang va qo'lda kiritmang.");
    }

    /// <summary>Сервер подтвердил: предоплата в долге учтена.</summary>
    public static string Counted(double amount)
    {
        var sum = Sum(amount);
        return Tr.T($"Продажа оформлена в долг. Предоплата {sum} сом учтена — вносить её ещё раз не нужно.",
            $"Сатуу карызга жазылды. {sum} сом алдын ала төлөм эсепке алынды — аны кайра киргизүүнүн кереги жок.",
            $"The sale was recorded on credit. The prepayment of {sum} som has been counted — there is no need to enter it again.",
            $"Satış veresiye olarak kaydedildi. {sum} som ön ödeme sayıldı — tekrar girmeye gerek yok.",
            $"Sotuv qarzga rasmiylashtirildi. {sum} so'm oldindan to'lov hisobga olindi — uni qayta kiritish shart emas.");
    }

    /// <summary>Подтвердить не удалось: сначала посмотреть долг (где — названо), деньги повторно не брать; касса повторит проверку сама.</summary>
    public static string Unconfirmed(double amount, double receiptDebt)
    {
        var sum = Sum(amount);
        var left = Sum(receiptDebt);
        return Tr.T($"Пока не удалось проверить, учтена ли предоплата {sum} сом. Деньги с клиента повторно не берите и вручную сразу не вносите: касса проверит ещё раз сама. Посмотреть долг: ☰ → «Оплата долга» → клиент (по этому чеку должно остаться {left} сом).",
            $"{sum} сом алдын ала төлөм эсепке алынганын азырынча текшерүү мүмкүн болбоду. Кардардан акчаны кайра албаңыз жана дароо кол менен киргизбеңиз: касса өзү кайра текшерет. Карызды көрүү: ☰ → «Карыз төлөө» → кардар (бул чек боюнча {left} сом калышы керек).",
            $"It could not be checked yet whether the prepayment of {sum} som was counted. Do not take the money from the customer again and do not enter it by hand right away: the till will check again itself. See the debt: ☰ → “Pay debt” → customer ({left} som should remain for this receipt).",
            $"{sum} som ön ödemenin sayılıp sayılmadığı henüz kontrol edilemedi. Müşteriden parayı tekrar almayın ve hemen elle girmeyin: kasa kendisi yeniden kontrol edecek. Borcu görmek: ☰ → «Borç ödeme» → müşteri (bu fiş için {left} som kalmalı).",
            $"{sum} so'm oldindan to'lov hisobga olinganini hozircha tekshirib bo'lmadi. Mijozdan pulni qayta olmang va darhol qo'lda kiritmang: kassa o'zi yana tekshiradi. Qarzni ko'rish: ☰ → «Qarzni to'lash» → mijoz (bu chek bo'yicha {left} so'm qolishi kerak).");
    }

    /// <summary>Приписка к сообщениям «не внесена автоматически» (касса сама больше не повторит): сначала долг клиента, деньги второй раз не брать.</summary>
    public static string CheckDebtFirst() => Tr.T(
        "Деньги с клиента повторно не берите. Сначала откройте долг клиента (☰ → «Оплата долга» → клиент); вносите уже полученную предоплату, только если её там нет.",
        "Кардардан акчаны кайра албаңыз. Алгач кардардын карызын ачыңыз (☰ → «Карыз төлөө» → кардар); алынган алдын ала төлөмдү ал жерде жок болсо гана киргизиңиз.",
        "Do not take the money from the customer again. First open the customer's debt (☰ → “Pay debt” → customer); enter the prepayment already received only if it is not there.",
        "Müşteriden parayı tekrar almayın. Önce müşterinin borcunu açın (☰ → «Borç ödeme» → müşteri); alınmış ön ödemeyi yalnızca orada yoksa girin.",
        "Mijozdan pulni qayta olmang. Avval mijoz qarzini oching (☰ → «Qarzni to'lash» → mijoz); olingan oldindan to'lovni faqat u yerda bo'lmasa kiriting.");

    /// <summary>2026-12-05 (строгий режим сервера): оплата долга отклонена кодом shift_required — раньше на экран шёл сырой ответ.</summary>
    public static string PaymentNeedsShift() => Tr.T(
        "Оплата долга не проведена: серверу нужна открытая смена. Откройте смену в кассе и повторите оплату.",
        "Карыз төлөмү өткөрүлгөн жок: серверге ачык смена керек. Кассада сменаны ачып, төлөмдү кайталаңыз.",
        "The debt payment was not made: the server needs an open shift. Open a shift in the till and repeat the payment.",
        "Borç ödemesi yapılmadı: sunucu açık vardiya istiyor. Kasada vardiya açıp ödemeyi tekrarlayın.",
        "Qarz to'lovi o'tkazilmadi: serverga ochiq smena kerak. Kassada smenani ochib, to'lovni takrorlang.");

    /// <summary>2026-12-05: предоплату долга сервер не принял без открытой смены — касса дошлёт сама.</summary>
    public static string NeedsShift(double amount)
    {
        var sum = Sum(amount);
        return Tr.T($"Предоплата долга {sum} сом пока не внесена: серверу нужна открытая смена. Откройте смену — касса отправит предоплату ещё раз сама. Деньги с клиента повторно не берите и вручную сразу не вносите.",
            $"{sum} сом карыздын алдын ала төлөмү азырынча киргизилген жок: серверге ачык смена керек. Сменаны ачыңыз — касса аны өзү кайра жөнөтөт. Кардардан акчаны кайра албаңыз жана дароо кол менен киргизбеңиз.",
            $"The debt prepayment of {sum} som is not entered yet: the server needs an open shift. Open a shift — the till will send it again itself. Do not take the money from the customer again and do not enter it by hand right away.",
            $"{sum} som borç ön ödemesi henüz girilmedi: sunucu açık vardiya istiyor. Vardiya açın — kasa kendisi yeniden gönderecek. Müşteriden parayı tekrar almayın ve hemen elle girmeyin.",
            $"{sum} so'm qarz oldindan to'lovi hozircha kiritilmadi: serverga ochiq smena kerak. Smenani oching — kassa uni o'zi qayta yuboradi. Mijozdan pulni qayta olmang va darhol qo'lda kiritmang.");
    }

    /// <summary>2026-12-05: предоплата скоро будет снята с очереди (<paramref name="removing"/> false) или снимается сейчас (true) — раньше об этом была только строка в журнале.</summary>
    public static string QueueExpiry(string amount, DateTime created, bool removing)
    {
        var day = created.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        var head = removing
            ? Tr.T($"Предоплата долга {amount} сом (продажа {day}) не отправлена за 7 дней и снимается с очереди — касса её больше не отправит.",
                $"{amount} сом карыздын алдын ала төлөмү (сатуу {day}) 7 күндө жөнөтүлгөн жок жана кезектен алынат — касса аны мындан ары жөнөтпөйт.",
                $"The debt prepayment of {amount} som (sale {day}) was not sent within 7 days and is being removed from the queue — the till will not send it any more.",
                $"{amount} som borç ön ödemesi (satış {day}) 7 günde gönderilemedi ve kuyruktan çıkarılıyor — kasa artık göndermeyecek.",
                $"{amount} so'm qarz oldindan to'lovi (sotuv {day}) 7 kunda yuborilmadi va navbatdan olinmoqda — kassa uni endi yubormaydi.")
            : Tr.T($"Предоплата долга {amount} сом (продажа {day}) всё ещё не отправлена; меньше чем через сутки она будет снята с очереди.",
                $"{amount} сом карыздын алдын ала төлөмү (сатуу {day}) дагы эле жөнөтүлгөн жок; бир суткага жетпей кезектен алынат.",
                $"The debt prepayment of {amount} som (sale {day}) is still not sent; in less than a day it will be removed from the queue.",
                $"{amount} som borç ön ödemesi (satış {day}) hâlâ gönderilmedi; bir günden kısa sürede kuyruktan çıkarılacak.",
                $"{amount} so'm qarz oldindan to'lovi (sotuv {day}) hali ham yuborilmadi; bir sutkaga yetmay navbatdan olinadi.");
        return head + " " + CheckDebtFirst();
    }

    public static DebtPrepaymentOutcome Outcome(bool? applied, double amount, double receiptDebt) =>
        applied == true ? new(true, Counted(amount)) : new(false, Unconfirmed(amount, receiptDebt));
}
