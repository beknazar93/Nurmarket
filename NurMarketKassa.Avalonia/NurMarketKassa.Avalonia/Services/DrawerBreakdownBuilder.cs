using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-10-23 (аудит, круг 7): раскладка «в ящике должно быть» по слагаемым — общая для X-отчёта (ShiftDetailsDialog)
/// и окна «Закрыть смену» (CloseShiftDialog), чтобы не дублировать. Формула сверки не менялась: известные слагаемые
/// показаны как есть, остаток до итога — одной строкой «Корректировка по данным сервера», чтобы столбец складывался в итог.</summary>
public static class DrawerBreakdownBuilder
{
    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");

    public static void Fill(Control host, Panel panel, decimal opening, decimal cashSales, decimal debtPaidCash, decimal deposits,
        decimal withdrawals, decimal returns, decimal expected, decimal previousShiftReturns = 0m, decimal otherShiftOut = 0m, decimal otherShiftBack = 0m,
        string? restLabel = null, string? cashOnlyNote = null) // 2026-12-05 (карточка смены): подписи строки остатка и пояснения внизу; null — прежние (окно «Закрыть смену»)
    {
        // 2026-11-13 (проверка денег, п. 7): returns — все наличные возвраты смены со знаком (в итоге ящика), previousShiftReturns — их часть, сторно возвратов ПРОШЛОЙ смены (отрицательная: деньги вернулись
        // в ящик). Раньше сумма уходила в минус, строка «Возвраты» пряталась (returns > 0), а разница висела «Корректировкой». Теперь строка своя, итог тот же.
        // 2026-11-28 (ответ Умара 28.11): otherShiftOut / otherShiftBack — возвраты по чекам ДРУГИХ смен из отчёта сервера (выдано из ящика / вернулось в смену), отдельной строкой.
        // «Выдано» касса уже знает по своему журналу возвратов (оно внутри returns) — переносится из строки «Возвраты наличными» в свою, а если журнала нет (возврат с другой кассы),
        // идёт сверх: итог столбца всё равно сходится с expected. «Вернулось» кассе неизвестно — раньше оно висело «Корректировкой», теперь названо.
        var otherShiftOutInLocal = Math.Min(Math.Max(0m, otherShiftOut), Math.Max(0m, returns - previousShiftReturns));
        returns -= otherShiftOutInLocal;
        var thisShiftReturns = returns - previousShiftReturns;
        panel.Children.Clear();
        void Row(string label, decimal value, string sign, bool bold = false, string? tip = null)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var l = new TextBlock { Text = label, FontSize = 12, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal };
            var r = new TextBlock { Text = $"{sign}{value:N2} {Som}", FontSize = 12, TextAlignment = TextAlignment.Right, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal };
            l.Bind(TextBlock.ForegroundProperty, l.GetResourceObservable(bold ? "BrushText" : "BrushTextSoft"));
            r.Bind(TextBlock.ForegroundProperty, r.GetResourceObservable("BrushText"));
            Grid.SetColumn(r, 1);
            g.Children.Add(l);
            g.Children.Add(r);
            if (tip is not null)
                ToolTip.SetTip(g, tip);
            panel.Children.Add(g);
        }
        // 2026-11-03 (аудит №3, Д3-03): сервер убирает полностью возвращённые продажи из «продаж» и «ожидаемой суммы», а наличные возвраты по ним касса вычитает ещё раз —
        // раньше разницу показывала «Корректировка» (продажи 0, возвраты −7,60, «+7,60 корректировка») при самом обычном дне с возвратами. Теперь та часть разницы, которую
        // объясняют наличные возвраты, возвращается в строку «Наличные продажи» (валовые, с вернувшимися чеками); итог не меняется. Остаток — по-прежнему «Корректировка».
        var otherShiftNet = Math.Max(0m, otherShiftBack) - Math.Max(0m, otherShiftOut);
        var sumBefore = opening + cashSales + debtPaidCash + deposits - withdrawals - returns + otherShiftNet;
        var gap = expected - sumBefore;
        var returnedSalesCash = gap >= 0.01m && thisShiftReturns > 0m ? Math.Min(gap, thisShiftReturns) : 0m;
        cashSales += returnedSalesCash;
        Row(Tr.T("Начальная сумма", "Баштапкы сумма", "Opening amount", "Başlangıç tutarı", "Boshlang'ich summa"), opening, "");
        Row(returnedSalesCash > 0m
                ? Tr.T("Наличные продажи (с предоплатой по долгам, с вернувшимися чеками)", "Накталай сатуулар (карыздын алдынкы төлөмү жана кайтарылган чектер менен)", "Cash sales (incl. debt prepayments and later-returned receipts)",
                    "Nakit satışlar (borç ön ödemeleri ve sonradan iade edilen fişler dahil)", "Naqd sotuvlar (qarz oldindan to'lovlari va keyin qaytarilgan cheklar bilan)")
                : Tr.T("Наличные продажи (с предоплатой по долгам)", "Накталай сатуулар (карыздын алдынкы төлөмү менен)", "Cash sales (incl. debt prepayments)",
                    "Nakit satışlar (borç ön ödemeleri dahil)", "Naqd sotuvlar (qarz oldindan to'lovlari bilan)"), cashSales, "+");
        if (debtPaidCash > 0m)
            Row(Tr.T("Оплата долгов наличными", "Карызды накталай төлөө", "Debt payments in cash", "Borç ödemeleri (nakit)", "Qarz to'lovlari (naqd)"), debtPaidCash, "+");
        if (deposits > 0m)
            Row(Tr.T("Внесения", "Киргизүүлөр", "Deposits", "Para girişleri", "Kiritishlar"), deposits, "+");
        if (withdrawals > 0m)
            Row(Tr.T("Изъятия", "Алуулар", "Withdrawals", "Para çıkışları", "Olishlar"), withdrawals, "−");
        if (thisShiftReturns > 0m)
            // 2026-11-01 (Ж-07): в ящик влияет только наличная часть возврата (безнал и списание долга денег из ящика не берут).
            Row(Tr.T("Возвраты наличными", "Накталай кайтаруулар", "Cash returns", "Nakit iadeler", "Naqd qaytarishlar"), thisShiftReturns, "−");
        else if (thisShiftReturns < 0m)
            Row(Tr.T("Отмена возврата", "Кайтарууну жокко чыгаруу", "Return reversal", "İade iptali", "Qaytarishni bekor qilish"), -thisShiftReturns, "+");
        // 2026-11-28 (ответ Умара 28.11): возвраты по чекам других смен — своими строками (есть ключ и сумма не ноль), с пояснением в подсказке.
        if (otherShiftOut > 0.005m)
            Row($"{ReturnsOtherShiftReport.Label} ({ReturnsOtherShiftReport.PaidOutLabel})", otherShiftOut, "−", tip: ReturnsOtherShiftReport.Tip);
        if (otherShiftBack > 0.005m)
            Row($"{ReturnsOtherShiftReport.Label} ({ReturnsOtherShiftReport.CameBackLabel})", otherShiftBack, "+", tip: ReturnsOtherShiftReport.Tip);
        if (previousShiftReturns != 0m)
            Row(previousShiftReturns < 0m
                    ? Tr.T("Отмена возврата прошлой смены", "Өткөн сменанын кайтарууну жокко чыгаруу", "Reversal of a previous shift's return", "Önceki vardiya iadesinin iptali", "O'tgan smena qaytarishini bekor qilish")
                    : Tr.T("Доплата по возврату прошлой смены", "Өткөн сменанын кайтаруусу боюнча кошумча төлөм", "Extra payout on a previous shift's return", "Önceki vardiya iadesi için ek ödeme", "O'tgan smena qaytarishi bo'yicha qo'shimcha to'lov"),
                Math.Abs(previousShiftReturns), previousShiftReturns < 0m ? "+" : "−", tip: Tr.T(
                    "Возврат был оформлен в прошлой смене и изменён/аннулирован сегодня: деньги движутся в этой смене.",
                    "Кайтаруу өткөн сменада жасалган, бүгүн өзгөртүлдү/жокко чыгарылды: акча ушул сменада кыймылдайт.",
                    "The return was made in a previous shift and changed/voided today: the money moves in this shift.",
                    "İade önceki vardiyada yapıldı ve bugün değiştirildi/iptal edildi: para bu vardiyada hareket eder.",
                    "Qaytarish o'tgan smenada rasmiylashtirilgan va bugun o'zgartirilgan/bekor qilingan: pul shu smenada harakatlanadi."));
        var sum = opening + cashSales + debtPaidCash + deposits - withdrawals - returns + otherShiftNet;
        var rest = expected - sum;
        // 2026-10-23 (аудит, круг 8, В-7): строка «Корректировка» — только если |остаток| ≥ 0,01 (копеечный хвост округления не показываем).
        if (Math.Abs(rest) >= 0.01m)
            Row(restLabel ?? Tr.T("Корректировка по данным сервера (возврат/предоплата)", "Сервер маалыматы боюнча оңдоо (кайтаруу/алдын ала төлөм)", "Adjustment from server data (return/prepayment)",
                    "Sunucu verisine göre düzeltme (iade/ön ödeme)", "Server ma'lumoti bo'yicha tuzatish (qaytarish/oldindan to'lov)"),
                Math.Abs(rest), rest > 0m ? "+" : "−", tip: Tr.T(
                    "Сервер учёл в сумме по системе то, чего нет в строках выше: возвращённую продажу, предоплаты по долгам, возврат безналом. Ящик под эту строку не подгоняйте — пересчитайте наличные.",
                    "Сервер система боюнча суммага жогорудагы саптарда жок нерселерди эске алды: кайтарылган сатуу, карыздын алдын ала төлөмдөрү, накталай эмес кайтаруу. Кутуну бул сапка тууралабаңыз — накталайды кайра санаңыз.",
                    "The server counted in the system amount things missing from the rows above: a returned sale, debt prepayments, a non-cash refund. Do not adjust the drawer to this row — recount the cash.",
                    "Sunucu, yukarıdaki satırlarda olmayanları sistem tutarına kattı: iade edilen satış, borç ön ödemeleri, nakitsiz iade. Çekmeceyi bu satıra göre ayarlamayın — nakdi yeniden sayın.",
                    "Server tizim summasiga yuqoridagi qatorlarda yo'q narsalarni qo'shdi: qaytarilgan sotuv, qarz oldindan to'lovlari, naqd emas qaytarish. Tortmani bu qatorga moslamang — naqdni qayta sanang."));
        Row(Tr.T("= В ящике должно быть", "= Кассада болушу керек", "= Should be in the drawer", "= Çekmecede olması gereken", "= Qutida bo'lishi kerak"), expected, "", true);
        // 2026-11-20 (ночная проверка, Д-2): «+145/−100», «+59/−19» и карточка «Возвраты −119» — не ошибка счёта, а разные слагаемые одной суммы: здесь только НАЛИЧНЫЕ продажи и возвраты
        // (чек, полностью возвращённый наличными, стоит и «плюсом», и «минусом» — итог ящика от этого не меняется), а карточка «Возвраты» выше считает все способы (карта, в счёт долга).
        // Объясняем одной строкой, чтобы цифры не выглядели противоречиво.
        if (returnedSalesCash > 0m || thisShiftReturns != 0m)
        {
            var note = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Text = cashOnlyNote ?? Tr.T("Здесь только наличные. Чек, полностью возвращённый наличными, показан и в продажах, и в возвратах — на «В ящике должно быть» это не влияет. Возвраты на карту и в счёт долга сюда не входят (они только в карточке «Возвраты» выше).",
                    "Бул жерде накталай гана. Толугу менен накталай кайтарылган чек сатууларда да, кайтарууларда да көрсөтүлөт — «Кассада болушу керек» өзгөрбөйт. Картага жана карызга эсептелген кайтаруулар бул жерде жок (жогорудагы «Кайтаруулар» карточкасында гана).",
                    "Cash only. A receipt fully returned in cash appears in both sales and returns — this does not change “Should be in the drawer”. Returns to card and against debt are not included here (only in the “Returns” card above).",
                    "Burada yalnızca nakit. Tamamen nakit iade edilen fiş hem satışlarda hem iadelerde görünür — «Çekmecede olması gereken» değişmez. Karta ve borca yapılan iadeler burada yok (yalnızca yukarıdaki «İadeler» kartında).",
                    "Bu yerda faqat naqd. To'liq naqd qaytarilgan chek sotuvlarda ham, qaytarishlarda ham ko'rinadi — «Qutida bo'lishi kerak» o'zgarmaydi. Kartaga va qarzga hisoblangan qaytarishlar bu yerda yo'q (faqat yuqoridagi «Qaytarishlar» kartasida).")
            };
            note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("BrushTextSoft"));
            panel.Children.Add(note);
        }
        panel.IsVisible = true;
    }
}
