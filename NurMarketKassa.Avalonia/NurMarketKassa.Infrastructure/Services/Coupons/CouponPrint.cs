using System.Globalization;
using System.Text;
using System.Text.Json;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: вид скидочного купона для печати — тексты, логотип, число копий. Хранится на этом ПК (coupon-template.json в локальной папке кассы): ширина ленты и принтер
/// у каждого ПК свои. Тексты вводит владелец на любом языке; по умолчанию — на языке интерфейса.</summary>
public sealed class CouponTemplate
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string Terms { get; set; } = "";
    public bool ShowLogo { get; set; }
    public string? LogoPath { get; set; }
    public bool ShowStatus { get; set; } = true;
    public int Copies { get; set; } = 1;

    public static CouponTemplate Defaults() => new()
    {
        Title = Tr.T("СКИДОЧНЫЙ КУПОН", "АРЗАНДАТУУ КУПОНУ", "DISCOUNT COUPON", "İNDİRİM KUPONU", "CHEGIRMA KUPONI"),
        Text = Tr.T("Спасибо, что вы с нами!", "Биз менен болгонуңуз үчүн рахмат!", "Thank you for being with us!", "Bizimle olduğunuz için teşekkürler!", "Biz bilan bo'lganingiz uchun rahmat!"),
        Terms = Tr.T("Один купон — один чек. Не суммируется с другими скидками.", "Бир купон — бир чек. Башка арзандатуулар менен кошулбайт.", "One coupon — one receipt. Cannot be combined with other discounts.",
            "Bir kupon — bir fiş. Diğer indirimlerle birleştirilemez.", "Bitta kupon — bitta chek. Boshqa chegirmalar bilan qo'shilmaydi."),
        Copies = 1,
    };

    private static string PathOf => Path.Combine(AppPaths.KassaLocal, "coupon-template.json");

    public static CouponTemplate Load()
    {
        try
        {
            if (File.Exists(PathOf) && AtomicFile.ReadAllText(PathOf) is { Length: > 0 } text
                && JsonSerializer.Deserialize<CouponTemplate>(text) is { } t)
            {
                var d = Defaults();
                if (string.IsNullOrWhiteSpace(t.Title)) t.Title = d.Title;
                t.Copies = Math.Clamp(t.Copies, 1, 5);
                return t;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Вид купона не прочитан ({ex.GetType().Name}) — умолчания.", "WARNING");
        }
        return Defaults();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf)!);
            AtomicFile.WriteAllTextWithRetry(PathOf, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Вид купона не сохранён ({ex.GetType().Name}).", "WARNING");
        }
    }
}

/// <summary>Содержимое одного купона для ленты и предпросмотра.</summary>
public sealed record CouponCard(
    string Code, string Store, string Title, string DiscountText, string? ClientName, string? StatusName,
    int MaxUses, int UsesLeft, DateTimeOffset? ValidUntil, decimal? MinReceipt, string? Text, string? Terms, string? LogoPath);

/// <summary>2026-12-10: печать скидочного купона на ЧЕКОВЫЙ принтер кассы (58 или 80 мм — по настройкам чековой печати): текст по центру, QR картинкой (в нём только код),
/// логотип по желанию (строка «LOGO&lt;TAB&gt;путь», точки как у ценников, <see cref="LabelLogo"/>). Тот же путь и очередь принтера, что у бейджа кассира
/// (<see cref="CashierBadgePrint"/>), код в журнал не пишется. Принтер наклеек — не здесь (позже).</summary>
public static class CouponPrint
{
    /// <summary>Для проверок: подмена печати (настоящий принтер в тестах не нужен); в программе — null.</summary>
    internal static Func<string, string?>? PrintOverride;

    private static string Fail(string detail) =>
        Tr.T("Не удалось напечатать купон: ", "Купонду басып чыгаруу мүмкүн болгон жок: ", "Could not print the coupon: ", "Kupon yazdırılamadı: ", "Kuponni chop etib bo'lmadi: ") + detail;

    /// <summary>Знаков в строке ленты по настройкам чековой печати (58 мм ≈ 32, 80 мм ≈ 48) — для предпросмотра в окне.</summary>
    public static int CharWidth => ReceiptLayout.CharWidth;

    /// <summary>Карточка купона из записи реестра. <paramref name="usesLeft"/> — сколько применений осталось (на выдаче — все).</summary>
    public static CouponCard CardOf(CouponRecord record, string code, int usesLeft, CouponTemplate template, string? statusName) => new(
        code, UserPreferences.Instance.StoreName ?? "", template.Title, CouponRegistry.ValueText(record), record.ClientName, template.ShowStatus ? statusName : null,
        record.MaxUses, usesLeft, record.ExpiresAt is { } exp ? DateTimeOffset.FromUnixTimeMilliseconds(exp).ToLocalTime() : null, record.MinReceipt,
        template.Text, template.Terms, template.ShowLogo ? template.LogoPath : null);

    private static List<string> WrapLines(string? text, int width)
    {
        var lines = new List<string>();
        foreach (var paragraph in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var cur = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var w = word;
                while (w.Length > width)
                {
                    if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                    lines.Add(w[..width]);
                    w = w[width..];
                }
                var candidate = cur.Length == 0 ? w : cur + " " + w;
                if (candidate.Length <= width) cur = candidate;
                else { lines.Add(cur); cur = w; }
            }
            if (cur.Length > 0) lines.Add(cur);
        }
        return lines;
    }

    private static void Centered(StringBuilder sb, string? text, int width)
    {
        foreach (var line in WrapLines(text, width))
            sb.Append(new string(' ', Math.Max(0, (width - line.Length) / 2))).Append(line).Append('\n');
    }

    /// <summary>Строки купона для ESC/POS (строка «QR&lt;TAB&gt;код» — QR по центру). Ширина — знаков в строке ленты (58 мм ≈ 32, 80 мм ≈ 48).</summary>
    public static string RibbonText(CouponCard card, int charWidth)
    {
        var w = Math.Clamp(charWidth, 20, 56);
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(card.LogoPath))
            sb.Append("LOGO\t").Append(card.LogoPath).Append('\n');
        if (!string.IsNullOrWhiteSpace(card.Store))
            Centered(sb, card.Store.Trim(), w);
        sb.Append('\n');
        Centered(sb, card.Title, w);
        sb.Append('\n');
        Centered(sb, Tr.T($"СКИДКА {card.DiscountText}", $"АРЗАНДАТУУ {card.DiscountText}", $"DISCOUNT {card.DiscountText}", $"İNDİRİM {card.DiscountText}", $"CHEGIRMA {card.DiscountText}"), w);
        sb.Append('\n');
        Centered(sb, string.IsNullOrWhiteSpace(card.ClientName)
            ? Tr.T("На предъявителя", "Алып келгенге", "To bearer", "Hamiline", "Taqdim etuvchiga")
            : Tr.T($"Для: {card.ClientName}", $"Кимге: {card.ClientName}", $"For: {card.ClientName}", $"Kime: {card.ClientName}", $"Kimga: {card.ClientName}"), w);
        if (!string.IsNullOrWhiteSpace(card.StatusName))
            Centered(sb, Tr.T($"Статус: {card.StatusName}", $"Статус: {card.StatusName}", $"Status: {card.StatusName}", $"Durum: {card.StatusName}", $"Maqom: {card.StatusName}"), w);
        sb.Append(new string('-', w)).Append('\n');
        Centered(sb, Tr.T($"Применений: {card.UsesLeft} из {card.MaxUses}", $"Колдонуу: {card.UsesLeft} / {card.MaxUses}", $"Uses left: {card.UsesLeft} of {card.MaxUses}",
            $"Kalan kullanım: {card.UsesLeft} / {card.MaxUses}", $"Qo'llanish: {card.UsesLeft} / {card.MaxUses}"), w);
        Centered(sb, card.ValidUntil is { } until
            ? Tr.T($"Действует до {until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}", $"{until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} чейин жарайт",
                $"Valid until {until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)}", $"{until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} tarihine kadar geçerli",
                $"{until.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} gacha amal qiladi")
            : Tr.T("Без срока", "Мөөнөтсүз", "No expiry", "Süresiz", "Muddatsiz"), w);
        if (card.MinReceipt is { } min and > 0)
            Centered(sb, Tr.T($"На чек от {MoneyText.Som(min)}", $"{MoneyText.Som(min)} жана андан жогору чекке", $"On receipts from {MoneyText.Som(min)}", $"{MoneyText.Som(min)} ve üzeri fişlerde", $"{MoneyText.Som(min)} va undan yuqori cheklarga"), w);
        sb.Append(new string('-', w)).Append('\n');
        if (!string.IsNullOrWhiteSpace(card.Text))
        {
            Centered(sb, card.Text, w);
            sb.Append('\n');
        }
        sb.Append("QR\t").Append(card.Code).Append('\n');
        Centered(sb, card.Code, w);
        if (!string.IsNullOrWhiteSpace(card.Terms))
        {
            sb.Append('\n');
            Centered(sb, card.Terms, w);
        }
        return sb.ToString();
    }

    /// <summary>Печать <paramref name="copies"/> копий на ленту. Блокирующий — вызывать из Task.Run. Возвращает понятный текст ошибки или null.</summary>
    public static string? PrintRibbon(CouponCard card, int copies)
    {
        var count = Math.Clamp(copies, 1, 5);
        var prefs = UserPreferences.Instance;
        var text = RibbonText(card, ReceiptLayout.CharWidth);
        if (PrintOverride is { } over)
        {
            string? last = null;
            for (var i = 0; i < count; i++)
                last = over(text);
            return last;
        }
        if (!prefs.ReceiptEnabled)
            return Tr.T("Печать чеков выключена в настройках кассы — включите её, чтобы печатать купоны.", "Чек басып чыгаруу кассанын жөндөөлөрүндө өчүрүлгөн — купон басып чыгаруу үчүн аны күйгүзүңүз.",
                "Receipt printing is turned off in the till settings — turn it on to print coupons.", "Fiş yazdırma kasa ayarlarında kapalı — kupon yazdırmak için açın.",
                "Chek chop etish kassa sozlamalarida o'chirilgan — kuponlarni chop etish uchun uni yoqing.");
        if (HardwareModeHelper.IsNonePort(prefs.ReceiptDevicePath))
            return Tr.T("Принтер чеков не выбран в настройках.", "Чек принтери жөндөөлөрдө тандалган эмес.", "No receipt printer is selected in the settings.", "Ayarlarda fiş yazıcısı seçilmemiş.",
                "Sozlamalarda chek printeri tanlanmagan.");
        try
        {
            for (var i = 0; i < count; i++)
            {
                var taken = ReceiptPrintService.PrinterGate.Wait(TimeSpan.FromSeconds(15));
                try
                {
                    EscPosTextReceiptPrinter.PrintFiscal(prefs.ToReceiptPrinterSettings(), text);
                }
                finally
                {
                    if (taken)
                        ReceiptPrintService.PrinterGate.Release();
                }
            }
            PosLogger.Log($"Скидочный купон {CouponCode.Mask(card.Code)}: напечатан ({count} шт.).", "PRINTER");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Скидочный купон: печать не удалась ({ex.GetType().Name}).", "PRINTER");
            return Fail(ex.Message);
        }
    }
}
