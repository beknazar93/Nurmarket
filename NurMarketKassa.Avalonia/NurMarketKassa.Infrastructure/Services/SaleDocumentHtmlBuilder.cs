using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-10-03, владелец: «нужна кнопка для печати документов из чека». Документ по проведённой продаже
/// на листе A4: «Товарный чек» или «Накладная» — реквизиты магазина (название, ИНН, адрес), покупатель, таблица
/// товаров (№, наименование, кол-во, цена, сумма), скидка, итог, подписи. Собирается в HTML и открывается в
/// браузере сразу с окном печати: на кассе офисных программ обычно нет, а браузер есть всегда, и он же
/// сохраняет в PDF («Печать» → «Сохранить как PDF»).</summary>
public static class SaleDocumentHtmlBuilder
{
    public enum Kind { SalesReceipt, Waybill }

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Build(JsonElement sale, string? number, decimal? total, Kind kind)
    {
        var prefs = UserPreferences.Instance;
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string M(decimal v) => v.ToString("N2", Ru);

        var title = kind == Kind.Waybill
            ? Tr.T("Накладная", "Накладной", "Waybill", "İrsaliye", "Yuk xati")
            : Tr.T("Товарный чек", "Товардык чек", "Sales receipt", "Satış fişi", "Tovar cheki");
        var date = Str(sale, "created_at") is { } c && DateTime.TryParse(c, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
            ? created
            : DateTime.Now;

        var sb = new StringBuilder(4000);
        sb.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append(' ').Append(E(number)).Append("</title><style>")
          // 2026-12-10, клиент (фото накладной): «можно убрать эти надписи» — дату, заголовок и путь file:///… сверху и снизу листа печатает браузер в поле страницы.
          // Поля страницы 0 — колонтитулам браузера негде печататься; отступ 15 мм — внутри документа (padding), clone повторяет его на каждом листе длинной накладной.
          .Append("@page{size:A4;margin:0}body{font-family:Arial,sans-serif;font-size:12pt;color:#000}")
          .Append("@media print{html,body{margin:0}body{padding:15mm;-webkit-box-decoration-break:clone;box-decoration-break:clone}}")
          .Append("h1{font-size:18pt;margin:0 0 4mm}table{width:100%;border-collapse:collapse;margin-top:4mm}")
          .Append("th,td{border:1px solid #000;padding:2mm 3mm;vertical-align:top}th{background:#eee}.r{text-align:right}.c{text-align:center}")
          .Append(".tot td{border:none;padding:1mm 3mm}.sign{display:flex;justify-content:space-between;margin-top:14mm}")
          .Append(".sign div{width:45%}.line{border-bottom:1px solid #000;height:7mm}.small{font-size:10pt;color:#333}")
          .Append("@media print{.noprint{display:none}}</style></head><body>");
        sb.Append("<div class=\"noprint\" style=\"margin-bottom:6mm\"><button onclick=\"window.print()\" style=\"font-size:14pt;padding:6px 18px\">")
          .Append(E(Tr.T("Печать", "Басып чыгаруу", "Print", "Yazdır", "Chop etish"))).Append("</button></div>");

        sb.Append("<h1>").Append(E(title)).Append(" № ").Append(E(number)).Append(" · ").Append(date.ToString("dd.MM.yyyy", Ru)).Append("</h1>");

        var seller = string.IsNullOrWhiteSpace(prefs.StoreName) ? "—" : prefs.StoreName!.Trim();
        sb.Append("<div>").Append(E(Tr.T("Продавец", "Сатуучу", "Seller", "Satıcı", "Sotuvchi"))).Append(": <b>").Append(E(seller)).Append("</b>");
        if (!string.IsNullOrWhiteSpace(prefs.StoreInn))
            sb.Append(", ").Append(E(Tr.T("ИНН", "ИНН", "TIN", "VKN", "STIR"))).Append(' ').Append(E(prefs.StoreInn!.Trim()));
        if (!string.IsNullOrWhiteSpace(prefs.StoreAddress))
            sb.Append(", ").Append(E(prefs.StoreAddress!.Trim()));
        sb.Append("</div>");
        var client = Str(sale, "client_name") ?? Str(sale, "client_display");
        sb.Append("<div>").Append(E(Tr.T("Покупатель", "Сатып алуучу", "Buyer", "Alıcı", "Xaridor"))).Append(": ")
          .Append(string.IsNullOrWhiteSpace(client) ? "____________________________" : "<b>" + E(client) + "</b>").Append("</div>");

        sb.Append("<table><tr><th class=\"c\">№</th><th>").Append(E(Tr.T("Наименование", "Аталышы", "Item", "Ürün", "Nomi")))
          .Append("</th><th class=\"r\">").Append(E(Tr.T("Кол-во", "Саны", "Qty", "Adet", "Soni")))
          .Append("</th><th class=\"r\">").Append(E(Tr.T("Цена", "Баасы", "Price", "Fiyat", "Narxi")))
          .Append("</th><th class=\"r\">").Append(E(Tr.T("Сумма", "Сумма", "Amount", "Tutar", "Summa"))).Append("</th></tr>");
        decimal linesTotal = 0;
        double qtyTotal = 0;
        var n = 0;
        foreach (var line in CartDisplayHelper.EnumerateSaleLineItems(sale))
        {
            var qty = CartDisplayHelper.LineQuantity(line);
            var price = (decimal)CartDisplayHelper.UnitPrice(line);
            if (!decimal.TryParse(CartDisplayHelper.LineTotal(line), NumberStyles.Any, CultureInfo.InvariantCulture, out var sum))
                sum = (decimal)qty * price;
            linesTotal += sum;
            qtyTotal += qty;
            sb.Append("<tr><td class=\"c\">").Append(++n).Append("</td><td>").Append(E(CartDisplayHelper.ItemTitle(line))) // 2026-11-21: название товара + variant_name
              .Append("</td><td class=\"r\">").Append(qty.ToString("0.###", Ru)).Append("</td><td class=\"r\">").Append(M(price))
              .Append("</td><td class=\"r\">").Append(M(sum)).Append("</td></tr>");
        }
        sb.Append("</table>");

        var due = total ?? linesTotal;
        sb.Append("<table class=\"tot\">");
        if (linesTotal - due > 0.005m)
        {
            sb.Append("<tr><td class=\"r\">").Append(E(Tr.T("Сумма без скидки", "Арзандатуусуз сумма", "Subtotal", "Ara toplam", "Chegirmasiz summa"))).Append(":</td><td class=\"r\" style=\"width:35mm\">").Append(M(linesTotal)).Append("</td></tr>");
            sb.Append("<tr><td class=\"r\">").Append(E(Tr.T("Скидка", "Арзандатуу", "Discount", "İndirim", "Chegirma"))).Append(":</td><td class=\"r\">−").Append(M(linesTotal - due)).Append("</td></tr>");
        }
        sb.Append("<tr><td class=\"r\"><b>").Append(E(Tr.T("Итого", "Жыйынтык", "Total", "Toplam", "Jami"))).Append(":</b></td><td class=\"r\" style=\"width:35mm\"><b>")
          .Append(M(due)).Append(' ').Append(E(Tr.T("сом", "сом", "som", "som", "so'm"))).Append("</b></td></tr>");
        // 2026-10-20, владелец (долг Д5): продажа «в долг» — оплачено, в долг, вернуть до / график (журнал кассы SaleReturnLedger).
        if (string.Equals(Str(sale, "payment_method"), "debt", StringComparison.OrdinalIgnoreCase))
        {
            var ledger = SaleReturnLedger.Get(Str(sale, "id"));
            var paid = ledger is { Total: > 0m } ? ledger.PaidCash + ledger.PaidNonCash
                : decimal.TryParse(Str(sale, "cash_received"), NumberStyles.Any, CultureInfo.InvariantCulture, out var cr) ? cr : 0m;
            void Row(string label, string value) =>
                sb.Append("<tr><td class=\"r\">").Append(E(label)).Append(":</td><td class=\"r\">").Append(E(value)).Append("</td></tr>");
            if (paid > 0.005m)
                Row(Tr.T("Оплачено", "Төлөндү", "Paid", "Ödenen", "To'landi"), M(paid));
            Row(Tr.T("В долг", "Карызга", "On credit", "Veresiye", "Qarzga"), M(Math.Max(0m, due - paid)));
            if (ledger is { DebtSchedule.Count: > 1 })
                foreach (var p in ledger.DebtSchedule)
                    Row(Tr.T("Платёж до ", "Төлөм ", "Payment by ", "Ödeme ", "To'lov ") + p.Date.ToString("dd.MM.yyyy", Ru), M(p.Amount));
            else if (ledger?.DebtDueDate is { } dd)
                Row(Tr.T("Вернуть до", "Кайтаруу мөөнөтү", "Repay by", "Son ödeme", "Qaytarish muddati"), dd.ToString("dd.MM.yyyy", Ru));
        }
        sb.Append("</table>");
        sb.Append("<div class=\"small\">").Append(E(Tr.T($"Всего наименований {n}, на сумму {M(due)} сом.", $"Бардыгы {n} аталыш, {M(due)} сомго.",
            $"{n} items in total, {M(due)} som.", $"Toplam {n} kalem, {M(due)} som.", $"Jami {n} nom, {M(due)} so'm."))).Append("</div>");

        var (left, right) = kind == Kind.Waybill
            ? (Tr.T("Отпустил", "Берди", "Released by", "Teslim eden", "Berdi"), Tr.T("Получил", "Алды", "Received by", "Teslim alan", "Oldi"))
            : (Tr.T("Продавец", "Сатуучу", "Seller", "Satıcı", "Sotuvchi"), Tr.T("Покупатель", "Сатып алуучу", "Buyer", "Alıcı", "Xaridor"));
        var cashier = CartDisplayHelper.TryCashierName(sale) ?? PosApp.CurrentUserDisplayName;
        sb.Append("<div class=\"sign\"><div>").Append(E(left)).Append(":<div class=\"line\"></div><div class=\"small\">")
          .Append(E(cashier)).Append("</div></div><div>").Append(E(right)).Append(":<div class=\"line\"></div></div></div>");
        sb.Append("<div class=\"small\" style=\"margin-top:8mm\">").Append(E(Tr.T("М.П.", "М.О.", "Stamp", "Kaşe", "M.O'."))).Append("</div>");
        sb.Append("<script>window.onload=function(){setTimeout(function(){window.print()},300)}</script></body></html>");
        return sb.ToString();
    }

    /// <summary>Сохраняет документ во временную папку и открывает в браузере (там же окно печати).</summary>
    public static string OpenForPrint(JsonElement sale, string? number, decimal? total, Kind kind)
    {
        var dir = Path.Combine(Path.GetTempPath(), "NurMarketKassa", "documents");
        Directory.CreateDirectory(dir);
        var safe = string.Concat((number ?? "sale").Where(ch => char.IsLetterOrDigit(ch) || ch == '-'));
        var path = Path.Combine(dir, $"{(kind == Kind.Waybill ? "nakladnaya" : "tovarny-chek")}-{safe}-{DateTime.Now:HHmmss}.html");
        File.WriteAllText(path, Build(sale, number, total, kind), new UTF8Encoding(true));
        OpenInBrowser(path);
        PosLogger.Log($"Документ по чеку {number} открыт для печати ({kind}).", "PRINTER");
        return path;
    }

    /// <summary>2026-10-04, владелец (снимок): «Документ не открылся: … Указанному файлу не сопоставлено ни одно
    /// приложение» — на компьютере нет программы по умолчанию для .html. Тогда открываем браузером напрямую:
    /// Edge (есть в любой Windows 10/11), Chrome, Firefox.</summary>
    /// <summary>2026-11-06: В4 А5-05 — открытие файла на Android (Intent через FileProvider): общий код не видит Android API,
    /// обработчик подставляет проект Android при старте (AndroidLauncher.Install).</summary>
    public static Func<string, bool>? PlatformOpenFile { get; set; }

    private static void OpenInBrowser(string path)
    {
        // 2026-11-06: В4 А5-05 — не Windows: Android — Intent, Linux/macOS — xdg-open/open (Process.Start с UseShellExecute там ненадёжен).
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (OperatingSystem.IsAndroid())
                {
                    if (PlatformOpenFile?.Invoke(path) == true)
                        return;
                    throw new InvalidOperationException("нет программы для открытия .html");
                }
                var psi = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(path);
                Process.Start(psi)?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Документ: не открылся ({ex.Message}).", "PRINTER");
                throw;
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Документ: нет программы для .html ({ex.Message}) — открываю браузером.", "PRINTER");
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = NurMarketKassa.Services.AppPaths.Local;
        var browsers = new[]
        {
            Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(local, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(pf, @"Mozilla Firefox\firefox.exe"),
            Path.Combine(pf86, @"Mozilla Firefox\firefox.exe"),
        };
        var url = new Uri(path).AbsoluteUri;
        foreach (var exe in browsers.Where(File.Exists))
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, "\"" + url + "\"") { UseShellExecute = false });
                return;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Документ: {Path.GetFileName(exe)} не запустился ({ex.Message}).", "PRINTER");
            }
        }

        // Последняя попытка — протокол Edge, он зарегистрирован в Windows всегда.
        Process.Start(new ProcessStartInfo("microsoft-edge:" + url) { UseShellExecute = true });
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
}
