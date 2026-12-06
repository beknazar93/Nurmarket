using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28: тексты автозакрытия смены в конце суток (см. <see cref="MidnightShiftRule"/>) на 5 языках: плашка в шапке и уведомление, итог, неудача.</summary>
public static class MidnightShiftTexts
{
    private static string Mmss(TimeSpan left)
    {
        var s = (int)Math.Ceiling(Math.Max(0, left.TotalSeconds));
        return $"{s / 60}:{(s % 60).ToString("00", CultureInfo.InvariantCulture)}";
    }

    private static string CloseClock => MidnightShiftRule.CloseTimeOfDay.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>Плашка в шапке и уведомление. <paramref name="overdue"/> — время закрытия уже прошло (касса была выключена): просто «закроется сама через …».</summary>
    public static string Warning(TimeSpan left, bool overdue)
    {
        var t = Mmss(left);
        var c = CloseClock;
        return overdue
            ? Tr.T($"Смена открыта с прошлых суток. Закройте смену и откройте заново — через {t} она закроется сама",
                $"Смена мурунку суткадан бери ачык. Сменаны жаап, кайра ачыңыз — {t} өткөндөн кийин ал өзү жабылат",
                $"The shift has been open since the previous day. Close it and open a new one — it will close itself in {t}",
                $"Vardiya önceki günden beri açık. Kapatıp yeniden açın — {t} sonra kendiliğinden kapanacak",
                $"Smena oldingi sutkadan beri ochiq. Smenani yopib qayta oching — {t} dan keyin o'zi yopiladi")
            : Tr.T($"Закройте смену и откройте заново — в {c} смена закроется сама (осталось {t})",
                $"Сменаны жаап, кайра ачыңыз — саат {c}да смена өзү жабылат ({t} калды)",
                $"Close the shift and open a new one — at {c} the shift will close itself ({t} left)",
                $"Vardiyayı kapatıp yeniden açın — saat {c}'de vardiya kendiliğinden kapanacak ({t} kaldı)",
                $"Smenani yopib qayta oching — soat {c} da smena o'zi yopiladi ({t} qoldi)");
    }

    /// <summary>2026-11-28 (новое правило сервера): предупреждение за 30, 15 и 5 минут до закрытия смены без действий — плашка в шапке, уведомление, строка под чеком.
    /// Только вне «Продуктового» с включённым автозакрытием кассы (там — текст за 2 минуты выше).</summary>
    public static string CloseWarning(DateTime closeAt)
    {
        var t = closeAt.ToString("HH:mm", CultureInfo.InvariantCulture);
        return Tr.T($"Смена закроется в {t}, если не будет действий. Сдайте отчёт или закройте смену",
            $"Аракет болбосо, смена саат {t}да жабылат. Отчётту тапшырыңыз же сменаны жабыңыз",
            $"The shift will close at {t} if there is no activity. Hand in the report or close the shift",
            $"İşlem olmazsa vardiya saat {t}'de kapanacak. Raporu teslim edin veya vardiyayı kapatın",
            $"Harakat bo'lmasa, smena soat {t} da yopiladi. Hisobotni topshiring yoki smenani yoping");
    }

    /// <summary>Итог после автозакрытия (уведомление и строка статуса). <paramref name="at"/> — когда смену закрыл сервер/касса, а не когда закрыли окна после этого.
    /// 2026-12-05: про сохранённый чек — только когда в корзине что-то есть (<paramref name="cartKept"/>).</summary>
    public static string Closed(DateTime at, bool cartKept = true)
    {
        var t = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (!cartKept)
            return Tr.T($"Смена закрыта автоматически в {t} — откройте новую смену.",
                $"Смена саат {t}да автоматтык түрдө жабылды — жаңы смена ачыңыз.",
                $"The shift was closed automatically at {t} — open a new shift.",
                $"Vardiya saat {t}'de otomatik olarak kapatıldı — yeni vardiya açın.",
                $"Smena soat {t} da avtomatik yopildi — yangi smena oching.");
        return Tr.T($"Смена закрыта автоматически в {t}. Чек в корзине сохранён — откройте новую смену.",
            $"Смена саат {t}да автоматтык түрдө жабылды. Себеттеги чек сакталды — жаңы смена ачыңыз.",
            $"The shift was closed automatically at {t}. The receipt in the basket is kept — open a new shift.",
            $"Vardiya saat {t}'de otomatik olarak kapatıldı. Sepetteki fiş korundu — yeni vardiya açın.",
            $"Smena soat {t} da avtomatik yopildi. Savatdagi chek saqlangan — yangi smena oching.");
    }

    /// <summary>Автозакрытие не вышло (сервер не принял, кассир отказался в вопросе): смена осталась открытой.</summary>
    public static string Failed() =>
        Tr.T("Смена не закрылась сама — закройте её кнопкой «Закрыть смену».",
            "Смена өзү жабылган жок — «Сменаны жабуу» баскычы менен жабыңыз.",
            "The shift did not close by itself — close it with the “Close shift” button.",
            "Vardiya kendiliğinden kapanmadı — «Vardiyayı kapat» düğmesiyle kapatın.",
            "Smena o'zi yopilmadi — «Smenani yopish» tugmasi bilan yoping.");

    // ---- Настройки (Настройки → Операции, только «Продуктовый»)

    public static string SettingTitle() =>
        Tr.T("Автозакрытие смены в 23:59", "Сменаны саат 23:59да автоматтык жабуу", "Automatic shift close at 23:59", "Vardiyanın 23:59'da otomatik kapanması", "Smenani 23:59 da avtomatik yopish");

    public static string SettingToggle() =>
        Tr.T("Закрывать смену сама в 23:59", "Сменаны өзү саат 23:59да жабуу", "Close the shift by itself at 23:59", "Vardiyayı 23:59'da kendiliğinden kapat", "Smenani o'zi 23:59 da yopish");

    public static string SettingHint() =>
        Tr.T("В 23:59 по часам компьютера открытая смена закроется сама, чтобы не переходить на следующие сутки; за 2 минуты касса предупредит. Если в смене не было движения (продаж, возвратов, внесений, изъятий, оплат долга), смена не закрывается. Закрыть смену вручную можно всегда.",
            "Компьютердин сааты боюнча 23:59да ачык смена өзү жабылат, кийинки суткага өтпөш үчүн; 2 мүнөт мурун касса эскертет. Сменада кыймыл болбосо (сатуу, кайтаруу, киргизүү, алуу, карыз төлөө), смена жабылбайт. Сменаны кол менен жабууга дайыма болот.",
            "At 23:59 by the computer clock an open shift closes by itself so that it does not run into the next day; the till warns 2 minutes ahead. If the shift had no activity (sales, returns, deposits, withdrawals, debt payments), it is not closed. You can always close the shift by hand.",
            "Bilgisayar saatine göre 23:59'da açık vardiya, ertesi güne geçmesin diye kendiliğinden kapanır; kasa 2 dakika önce uyarır. Vardiyada hareket yoksa (satış, iade, para girişi, çıkışı, borç ödemesi) vardiya kapanmaz. Vardiyayı her zaman elle kapatabilirsiniz.",
            "Kompyuter soati bo'yicha 23:59 da ochiq smena keyingi sutkaga o'tmasligi uchun o'zi yopiladi; kassa 2 daqiqa oldin ogohlantiradi. Smenada harakat bo'lmasa (sotuv, qaytarish, kiritish, olish, qarz to'lovi), smena yopilmaydi. Smenani har doim qo'lda yopish mumkin.");
}
