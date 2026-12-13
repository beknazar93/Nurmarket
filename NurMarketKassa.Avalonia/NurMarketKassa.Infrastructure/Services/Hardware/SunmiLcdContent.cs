using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services.Hardware;

/// <summary>2026-12-10, решение владельца: маленький экран покупателя Sunmi T2 Mini (LED FSTN 128×40, лист производителя L1323).
/// Одна строка экрана: слева текст, справа сумма (или один текст по центру). Без Android API — только логика строк (тестируется).</summary>
public readonly record struct SunmiLcdRow(string Left, string Right = "", bool Center = false)
{
    public static SunmiLcdRow Empty => new("");

    /// <summary>Одной строкой для службы принтера (запасной путь sendLCDDoubleString): слева текст, справа сумма, до <paramref name="width"/> знаков.</summary>
    public string ToPlain(int width)
    {
        var left = Left.Replace(' ', ' ');
        var right = Right.Replace(' ', ' ');
        if (right.Length == 0)
        {
            if (!Center || left.Length >= width)
                return left;
            return new string(' ', (width - left.Length) / 2) + left;
        }
        var gap = width - left.Length - right.Length;
        return gap >= 1 ? left + new string(' ', gap) + right : left.TrimEnd() + " " + right;
    }
}

/// <summary>Два ряда экрана 128×40: верхний и нижний.</summary>
public readonly record struct SunmiLcdFrame(SunmiLcdRow Top, SunmiLcdRow Bottom)
{
    public override string ToString() => $"[{Top.Left}|{Top.Right}] [{Bottom.Left}|{Bottom.Right}]";
}

/// <summary>Что показать на маленьком экране покупателя по состоянию экрана покупателя кассы (корзина + статус оплаты).
/// Надписи — на языке программы (Tr.T), деньги — тем же видом, что на большом экране (<see cref="MoneyText"/>).</summary>
public static class SunmiLcdContent
{
    /// <summary>Сколько знаков помещается в ряд 128×40 крупным шрифтом (два ряда по 20 точек, знак около 8 точек). Нужно запасному
    /// пути sendLCDDoubleString (текст встроенным шрифтом службы, ширина ряда 16 знаков).</summary>
    public const int MaxChars = 16;

    /// <summary>2026-12-12: сколько знаков отдаём рисунку ряда. Размер шрифта подбирается по ширине в пикселях (<see cref="SunmiLcdLayout"/>),
    /// поэтому здесь режем только совсем длинное, а не по 16 знакам, как раньше (название «Молоко 1 л» превращалось в «Молоко…»).</summary>
    public const int LayoutChars = 30;

    /// <summary>Обрезка до ширины ряда: лишнее заменяется «…» (пробелы по краям убираются, переводы строк — пробелами).</summary>
    public static string Fit(string? text, int max = LayoutChars)
    {
        var t = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        if (t.Length <= max)
            return t;
        return max <= 1 ? t[..Math.Max(0, max)] : t[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>«Подпись слева, сумма справа»: если не помещается — подпись укорачивается, а при очень длинной сумме остаётся одна сумма.</summary>
    public static SunmiLcdRow LabelAmount(string label, string amount, int max = LayoutChars)
    {
        amount = amount.Trim();
        if (amount.Length >= max)
            return new SunmiLcdRow("", amount[..Math.Min(amount.Length, max)]);
        var room = max - amount.Length - 1;
        var l = label.Trim();
        if (l.Length > room)
            l = room >= 2 ? l[..(room - 1)].TrimEnd() + "…" : ""; // 2026-12-12: «…», а не «.» — как у Fit
        return new SunmiLcdRow(l, amount);
    }

    private static SunmiLcdRow Centered(string text, int max = LayoutChars) => new(Fit(text, max), "", true);

    private static string Total(double value) => MoneyText.Amount(value);

    /// <param name="snapshot">Корзина (первая строка списка — последний пробитый товар).</param>
    /// <param name="status">Статус оплаты экрана покупателя.</param>
    /// <param name="storeName">Название магазина (в простое); пусто — «NurCRM».</param>
    /// <param name="successExpired">true — итог оплаты уже показывали достаточно (3 с): вернуться к чеку или простою.</param>
    /// <param name="showChange">Показывать сдачу после оплаты (настройка «Показывать сдачу после оплаты»).</param>
    public static SunmiLcdFrame Build(CustomerDisplayCartSnapshot snapshot, CustomerDisplayPaymentStatus status, string? storeName,
        bool successExpired = false, bool showChange = true)
    {
        snapshot ??= new CustomerDisplayCartSnapshot();
        var hasItems = snapshot.Lines.Count > 0;

        if (status == CustomerDisplayPaymentStatus.Success && !successExpired)
        {
            var thanks = Tr.T("Спасибо!", "Рахмат!", "Thank you!", "Teşekkürler!", "Rahmat!");
            if (showChange && snapshot.CashReceived.HasValue && snapshot.ChangeDue is > 0.004)
                return new SunmiLcdFrame(LabelAmount(Tr.T("Сдача:", "Кайтарым:", "Change:", "Para üstü:", "Qaytim:"), Total(snapshot.ChangeDue.Value)), Centered(thanks));
            var paid = snapshot.PaidAmount is > 0.004 ? snapshot.PaidAmount.Value : (double?)null;
            return new SunmiLcdFrame(Centered(thanks),
                paid is { } p ? LabelAmount(Tr.T("Оплачено:", "Төлөндү:", "Paid:", "Ödendi:", "To'landi:"), Total(p)) : Centered(DisplayStore(storeName)));
        }

        if (status == CustomerDisplayPaymentStatus.Processing)
            return new SunmiLcdFrame(Centered(Tr.T("К оплате", "Төлөнүүчү", "To pay", "Ödenecek", "To'lov")),
                new SunmiLcdRow("", MoneyText.Som(snapshot.Total).Trim()));

        if (status == CustomerDisplayPaymentStatus.Failed)
            return new SunmiLcdFrame(Centered(Tr.T("Оплата не прошла", "Төлөм өтпөдү", "Payment failed", "Ödeme olmadı", "To'lov o'tmadi")),
                Centered(Tr.T("К кассиру", "Кассирге", "See cashier", "Kasiyere", "Kassirga")));

        if (hasItems)
        {
            // 2026-12-11 (аудит Android 11.12, п. 2.3): в верхнем ряду — «название … сумма строки» (как на большом экране: до скидки), а не одно название;
            // длинное название укорачивается под сумму с «…».
            var last = snapshot.Lines[0];
            var price = Total(last.LineTotal + last.LineDiscount).Trim();
            return new SunmiLcdFrame(LabelAmount(Fit(last.Title, LayoutChars), price),
                LabelAmount(Tr.T("Итого:", "Жыйынтык:", "Total:", "Toplam:", "Jami:"), Total(snapshot.Total)));
        }

        return new SunmiLcdFrame(Centered(DisplayStore(storeName)),
            Centered(Tr.T("Добро пожаловать", "Кош келиңиз", "Welcome", "Hoş geldiniz", "Xush kelibsiz")));
    }

    /// <summary>2026-12-12: кнопка «Тест» в настройках — две строки: «Тест экрана» по центру и «Итого» с суммой (проверка и надписи, и суммы справа).</summary>
    public static SunmiLcdFrame TestFrame() => new(
        Centered(Tr.T("Тест экрана", "Экранды текшерүү", "Screen test", "Ekran testi", "Ekran sinovi")),
        LabelAmount(Tr.T("Итого:", "Жыйынтык:", "Total:", "Toplam:", "Jami:"), Total(1234.5)));

    private static string DisplayStore(string? storeName) => string.IsNullOrWhiteSpace(storeName) ? "NurCRM" : storeName.Trim();

    /// <summary>Сколько держать итог оплаты («Сдача…»/«Спасибо!»), мс — 3 с по решению владельца, потом простой.</summary>
    public const int SuccessHoldMs = 3000;
}

/// <summary>Когда маленький экран включён сам: только Sunmi, не телефон, и у аппарата нет настоящего второго экрана Android
/// (у T2 с большим вторым экраном LED-экрана нет). T1/T2 mini определяются по названию модели.</summary>
public static class SunmiLcdPolicy
{
    public static bool IsSunmi(string? manufacturer) =>
        (manufacturer ?? "").Contains("sunmi", StringComparison.OrdinalIgnoreCase);

    /// <summary>true — модель называется «mini» (T1mini, T2mini, T2 mini …): у них есть LED-экран покупателя.</summary>
    public static bool IsMiniModel(string? model) =>
        (model ?? "").Replace(" ", "").Replace("-", "").Replace("_", "").Contains("mini", StringComparison.OrdinalIgnoreCase);

    // 2026-12-10: настольная модель (T1/T2/D2/K2 …) — не телефон, даже если размер экрана или плотность определились неверно (PosTerminalPolicy).
    public static bool DefaultEnabled(string? manufacturer, string? model, bool isHandheld, bool hasSecondaryAndroidDisplay) =>
        IsSunmi(manufacturer) && !PosTerminalPolicy.IsHandheld(manufacturer, model, isHandheld) && (IsMiniModel(model) || !hasSecondaryAndroidDisplay);
}
