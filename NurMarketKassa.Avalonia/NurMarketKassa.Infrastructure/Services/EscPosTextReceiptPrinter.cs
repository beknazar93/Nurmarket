using System.IO;
using System.Text;
using NurMarketKassa.Configuration;

namespace NurMarketKassa.Services;

public static class EscPosSelfCheckPrinter
{
    /// <summary>Самопроверка принтера (как print_printer_self_check_page в receipt_printer.py).</summary>
    public static void PrintSelfCheck(ReceiptPrinterSettings cfg)
    {
        var enc = (cfg.TextEncoding ?? "cp866").Trim().ToLowerInvariant();
        var ts = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss");
        var w = ReceiptLayout.CharWidth;
        var lpt = (cfg.DevicePath ?? "LPT1").Trim();
        var lines = new[]
        {
            new string('=', w),
            "  САМОПРОВЕРКА (ПРИЛОЖЕНИЕ)",
            "  NurMarketKassa (C#)",
            new string('=', w),
            $"Дата/время: {ts}",
            new string('-', w),
            "Модель (цель): Cashino EP-200",
            "Версия прошивки: см. отчёт",
            "  принтера (у держ. кнопки)",
            new string('-', w),
            "В отчёте принтера часто:",
            "Код.стр. по умол.: CP936 GBK",
            "Это нормально. Печать из",
            "кассы: ESC % 0 + ESC t 46 +",
            "WPC1251 (байты cp1251).",
            new string('-', w),
            $"Кодировка текста: {enc}",
            new string('-', w),
            $"LPT: {lpt}",
            new string('-', w),
            "Кириллица (тест):",
            "АБВГДЕЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ",
            "абвгдежзийклмнопрстуфхцчшщъыьэюя",
            new string('-', w),
            "Латиница:",
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
            "abcdefghijklmnopqrstuvwxyz",
            new string('-', w),
            "Цифры: 0123456789",
            "Символы: !\"#$%&'()*+,-./:;<=>?",
            new string('-', w),
            "Штрихкод CODE39 (текстом):",
            "*123456*",
            new string('=', w),
            "Самопроверка завершена.",
            "",
        };
        EscPosTextReceiptPrinter.Print(cfg, string.Join("\n", lines));
    }
}

/// <summary>
/// Печать готового текста на ESC/POS через LPT/COM.
/// </summary>
public static class EscPosTextReceiptPrinter
{
    private static bool NoEscPct() =>
        Environment.GetEnvironmentVariable("DESKTOP_MARKET_RECEIPT_NO_ESC_PCT")?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";

    public static void Print(ReceiptPrinterSettings cfg, string text, int? charWidth = null, string? qrUrl = null, string? shopQrUrl = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ValidateSettings(cfg);

        var port = NormalizeDevicePath(HardwarePortHelper.NormalizeLptPort(cfg.DevicePath));
        var payload = BuildEscPosPayload(cfg, text, charWidth, qrUrl, shopQrUrl);

        PosLogger.Log($"EscPos Print: port={port}, encoding={cfg.TextEncoding}, bytes={payload.Length}", "PRINTER");
        PrinterPortService.SendRawBytes(port, payload, cfg.RetryCount);
    }

    /// <summary>2026-11-19 (eKassa, ТЗ Умара 18.11): фискальный чек ГНС — строки как есть (без регистра и переносов), строка «QR&lt;TAB&gt;ссылка» — QR по центру.</summary>
    public static void PrintFiscal(ReceiptPrinterSettings cfg, string text)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var port = NormalizeDevicePath(HardwarePortHelper.NormalizeLptPort(cfg.DevicePath));
        var payload = BuildFiscalPayload(cfg, text);
        PosLogger.Log($"EscPos Print (фискальный): port={port}, encoding={cfg.TextEncoding}, bytes={payload.Length}", "PRINTER");
        PrinterPortService.SendRawBytes(port, payload, cfg.RetryCount);
    }

    public static byte[] BuildFiscalPayload(ReceiptPrinterSettings cfg, string text)
    {
        // 2026-12-04 (ekassa_print): в тексте может быть компактный вид и запасной receipt_text. Байты компактного строятся целиком ДО отправки в порт;
        // не построились — вместо них текст сервера. В порт уходит ровно один чек.
        text ??= "";
        var copy = EkassaReceiptCopy.TryUnflag(ref text); // 2026-12-04: копия из истории чеков — у компактного пометка уже внутри, серверному тексту добавляется здесь
        if (EkassaCompactReceipt.TrySplit(text, out var compactText, out var serverText))
        {
            try
            {
                if (EkassaCompactReceipt.QrFits(compactText, ReceiptLayout.RasterWidthPixels))
                    return BuildEscPosPayload(cfg, compactText);
                PosLogger.Log("eKassa: QR компактного чека не помещается на ленту — печатаю текст сервера.", "PRINTER");
            }
            catch (Exception ex)
            {
                PosLogger.Log($"eKassa: компактный фискальный чек не построен ({ex.GetType().Name}: {ex.Message}) — печатаю текст сервера.", "WARNING");
            }
            text = serverText;
        }

        var utf8 = IsUtf8Pos(cfg.TextEncoding);
        var encName = MapToDotNetEncoding(cfg.TextEncoding);
        Encoding encoding;
        try { encoding = utf8 ? new UTF8Encoding(false) : Encoding.GetEncoding(encName); }
        catch (ArgumentException) { encoding = Encoding.GetEncoding(866); }

        using var s = new MemoryStream();
        EscPosCommands.WriteInitialize(s);
        EscPosCommands.WriteCancelKanjiMode(s);
        if (!utf8)
            EscPosCommands.WriteCodePage(s, cfg.EscPosTableByte ?? DefaultEscPosTableByte(encName), cfg.EscRByte, NoEscPct());
        EscPosCommands.WriteDefaultLineSpacing(s);
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: 1);
        ReceiptMargins.WriteTop(s); // 2026-12-01: отступ сверху настраивается
        if (copy)
            WriteCopyMark(s, encoding);
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.StartsWith("QR\t", StringComparison.Ordinal))
            {
                WriteQr(s, raw[3..].Trim());
                continue;
            }
            if (raw.StartsWith("LOGO\t", StringComparison.Ordinal)) // 2026-12-10: логотип скидочного купона (CouponPrint); в чеках eKassa такой строки не бывает
            {
                WriteLogo(s, raw[5..].Trim());
                continue;
            }
            WriteTextLine(s, encoding, raw);
        }
        if (copy)
            WriteCopyMark(s, encoding);
        ReceiptMargins.WriteBottomAndCut(s); // 2026-12-01: отступ снизу настраивается (раньше LF + ESC d 3 ≈ 17 мм пустоты)
        return s.ToArray();
    }

    /// <summary>2026-12-04: крупная «КОПИЯ» (вдвое шире и выше) по центру; строки фискального чека не меняются.</summary>
    private static void WriteCopyMark(Stream s, Encoding encoding)
    {
        s.Write(new byte[] { 0x1B, 0x45, 0x01 });
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 2, heightMultiplier: 2);
        WriteTextLine(s, encoding, ReceiptLineLayout.Center(EkassaReceiptCopy.Word, ReceiptLayout.CharWidth / 2));
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: 1);
        s.Write(new byte[] { 0x1B, 0x45, 0x00 });
    }

    /// <summary>2026-12-01 (клиент: Xprinter XP-A160H печатал вместо QR текст «1A21C1E0;1P0https://…» — прошивка не знает GS ( k): QR печатается КАРТИНКОЙ,
    /// полосами «ESC *» (понимают все принтеры), родная команда QR принтера не используется вовсе. Матрица ZXing (коррекция M, тихая зона 4 модуля),
    /// модуль <paramref name="moduleDots"/> точек (при нехватке ширины уменьшается до 3), положение <paramref name="align"/>: 0 — слева, 1 — по центру, 2 — справа.
    /// Не помещается даже с модулем 3 — ссылка обычным текстом на ленте (не командой QR). Принтер не сбрасывается и не отрезает.</summary>
    internal static void WriteQr(Stream s, string url, int moduleDots = 6, int align = 1)
    {
        var data = Encoding.ASCII.GetBytes(url);
        if (data.Length == 0 || data.Length > 700)
            return;
        var paperDots = Math.Max(64, ReceiptLayout.RasterWidthPixels);
        ZXing.Common.BitMatrix? m = null;
        try { m = QrPngWriter.Encode(url, 0); } catch (Exception ex) { PosLogger.Log($"QR для ленты не построен: {ex.GetType().Name}", "PRINTER"); }
        var (scale, left, size) = m is null ? (0, 0, 0) : ReceiptQrSizes.Layout(m.Width, moduleDots, align, paperDots);
        if (m is null || scale < 3)
        {
            // Растр не помещается — обычный текст (ASCII), без команды QR.
            s.Write(new byte[] { 0x1B, 0x61, 0x00 });
            s.Write(data);
            EscPosCommands.WriteLineFeed(s);
            return;
        }
        var width = left + size;
        var matrix = m;
        var height = matrix.Height * scale;
        s.Write(new byte[] { 0x1B, 0x61, 0x00 });
        EscPosCommands.WriteLineSpacing(s, 24);
        GraphicReceiptSkia.WriteEscStarBandsCore(s, width, height, (x, y) =>
        {
            var mx = (x - left) / scale;
            return x >= left && mx < matrix.Width && matrix[mx, y / scale];
        });
        EscPosCommands.WriteDefaultLineSpacing(s);
    }

    /// <summary>2026-12-10: логотип по центру ленты — чёрно-белая сетка точек (<see cref="LabelLogo"/>, как логотип на ценниках), полосами «ESC *» тем же ядром, что QR. Не больше 112 точек в высоту
    /// и ширины ленты; файла нет или он не читается — строка молча пропускается (купон печатается без логотипа).</summary>
    internal static void WriteLogo(Stream s, string path)
    {
        var paperDots = Math.Max(64, ReceiptLayout.RasterWidthPixels);
        var cells = LabelLogo.Cells(path, Math.Min(paperDots, 384), 112, out _, out _);
        if (cells is null)
            return;
        var logoWidth = cells.GetLength(0);
        var height = cells.GetLength(1);
        var left = Math.Max(0, (paperDots - logoWidth) / 2);
        s.Write(new byte[] { 0x1B, 0x61, 0x00 });
        EscPosCommands.WriteLineSpacing(s, 24);
        GraphicReceiptSkia.WriteEscStarBandsCore(s, left + logoWidth, height, (x, y) => x >= left && x - left < logoWidth && cells[x - left, y]);
        EscPosCommands.WriteDefaultLineSpacing(s);
    }

    /// <summary>2026-12-01: настройки QR на ленте/чеке — размер (модуль в точках), положение, подпись. Значения по умолчанию = прежний вид.</summary>
    private static (int module, int align) QrLook()
    {
        var p = UserPreferences.Instance;
        return (ReceiptQrSizes.ModuleDots(p.ReceiptQrSize), ReceiptQrSizes.Align(p.ReceiptQrAlign));
    }

    /// <summary>2026-11-26 (красивый чек по QR): <paramref name="qrUrl"/> — ссылка на страницу чека; печатается родным QR принтера в конце чека, перед отрезом.</summary>
    /// <param name="shopQrUrl">2026-11-26: адрес витрины магазина — второй QR с подписью «Заказать онлайн» после QR чека; null — не печатается.</param>
    public static byte[] BuildEscPosPayload(ReceiptPrinterSettings cfg, string text, int? charWidth = null, string? qrUrl = null, string? shopQrUrl = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        var w = charWidth ?? ReceiptLayout.CharWidth;
        // 2026-11-21 (редактор чека): тот же конвейер, что и у предпросмотра в редакторе, — на бумаге то же, что на экране.
        var compact = CompactReceipt.IsCompact(text); // 2026-12-04: компактный чек — обычная высота букв и блок «QR + реквизиты»
        var raw = ReceiptPrintPipeline.Prepare(text ?? string.Empty, w);
        if (raw.Length == 0)
            throw new InvalidOperationException("Пустой текст чека.");

        // 2026-10-05, владелец: «изучи Android POS-кассы … чековый принтер — чтобы работало 100%». Встроенный
        // принтер Sunmi (виртуальный Bluetooth «InnerPrinter») из кириллицы знает только CP866 — без кыргызских
        // ң ө ү. Зато умеет UTF-8 (документация SUNMI Inbuilt Printer: FS & + FS C 0xFF): весь текст как есть.
        if (IsUtf8Pos(cfg.TextEncoding))
            return BuildUtf8PosReceipt(raw, qrUrl, shopQrUrl, compact);

        var encName = MapToDotNetEncoding(cfg.TextEncoding);
        Encoding encoding;
        try
        {
            encoding = Encoding.GetEncoding(encName);
        }
        catch (ArgumentException)
        {
            encoding = Encoding.GetEncoding(866);
        }

        var table = cfg.EscPosTableByte ?? DefaultEscPosTableByte(encName);
        return BuildReceiptBytes(encoding, raw, table, cfg.EscRByte, NoEscPct(), qrUrl, shopQrUrl, compact);
    }

    public static void ValidateSettings(ReceiptPrinterSettings cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.DevicePath))
            throw new InvalidOperationException("Укажите порт принтера: LPT1, COM3, имя очереди Windows или сетевой адрес TCP:192.168.1.50:9100.");

        if (cfg.RetryCount < 1)
            throw new InvalidOperationException("Количество повторов печати должно быть не меньше 1.");
    }

    private static byte[] BuildReceiptBytes(Encoding encoding, string text, int tableByte, int? escRByte, bool noEscPct, string? qrUrl = null, string? shopQrUrl = null, bool compact = false)
    {
        using var ms = new MemoryStream(capacity: Math.Max(512, text.Length * 2));
        WriteReceipt(ms, encoding, text, tableByte, escRByte, noEscPct, qrUrl, shopQrUrl, compact);
        return ms.ToArray();
    }

    private static void WriteReceipt(Stream s, Encoding encoding, string text, int tableByte, int? escRByte, bool noEscPct, string? qrUrl = null, string? shopQrUrl = null, bool compact = false)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        EscPosCommands.WriteInitialize(s);
        EscPosCommands.WriteCancelKanjiMode(s);
        EscPosCommands.WriteCodePage(s, tableByte, escRByte, noEscPct);
        EscPosCommands.WriteDefaultLineSpacing(s);
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: compact ? 1 : TextFontHeightMultiplier());
        ReceiptMargins.WriteTop(s); // 2026-12-01: отступ сверху настраивается

        if (compact)
        {
            WriteCompactBody(s, encoding, lines, qrUrl);
            WriteShopQr(s, encoding, shopQrUrl);
            ReceiptMargins.WriteBottomAndCut(s);
            return;
        }

        var boldFirst = true;
        var laidOut = ReceiptLineStyle.IsLaidOut(text);
        foreach (var line in lines)
        {
            if (laidOut)
            {
                WriteLaidOutLine(s, encoding, line, TextFontHeightMultiplier());
                continue;
            }

            if (boldFirst && !string.IsNullOrWhiteSpace(line))
            {
                s.WriteByte(0x1B);
                s.WriteByte(0x45);
                s.WriteByte(0x01);
                WriteTextLine(s, encoding, line);
                s.WriteByte(0x1B);
                s.WriteByte(0x45);
                s.WriteByte(0x00);
                boldFirst = false;
                continue;
            }

            WriteTextLine(s, encoding, line);
        }

        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: 1);
        WriteLinkQr(s, encoding, qrUrl);
        WriteShopQr(s, encoding, shopQrUrl);
        ReceiptMargins.WriteBottomAndCut(s); // 2026-12-01: отступ снизу настраивается (раньше LF + ESC d 3 ≈ 17 мм пустоты)
    }

    /// <summary>2026-12-04 (компактный чек): строки обычной высоты с плотным интервалом; строки реквизитов собираются в блок «QR слева, реквизиты справа»
    /// (растр «ESC *»). После тела — обычные интервал и размер букв.</summary>
    private static void WriteCompactBody(Stream s, Encoding encoding, string[] lines, string? qrUrl)
    {
        EscPosCommands.WriteLineSpacing(s, CompactReceipt.LineDots);
        var rows = new List<(string Label, string Value)>();
        string? fiscalQr = null;
        var inBlock = false;
        var blockDone = false;

        foreach (var line in lines)
        {
            if (CompactReceipt.TryRequisite(line, out var label, out var value))
            {
                inBlock = true;
                if (label == CompactReceipt.QrLabel)
                    fiscalQr = value;
                else if (label.Length > 0)
                    rows.Add((label, value));
                continue;
            }
            if (inBlock)
            {
                WriteCompactBlock(s, encoding, rows, fiscalQr, qrUrl);
                inBlock = false;
                blockDone = true;
            }
            ReceiptLineStyle.Parse(line, out _, out var size);
            if (size > 1)
                EscPosCommands.WriteLineSpacing(s, CompactReceipt.LineDots * 2); // крупная строка не должна наезжать на следующую
            WriteLaidOutLine(s, encoding, line, baseHeight: 1);
            if (size > 1)
                EscPosCommands.WriteLineSpacing(s, CompactReceipt.LineDots);
        }
        if (inBlock)
            WriteCompactBlock(s, encoding, rows, fiscalQr, qrUrl);
        else if (!blockDone)
            WriteLinkQr(s, encoding, qrUrl);
        EscPosCommands.WriteDefaultLineSpacing(s);
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: 1);
    }

    private static void WriteCompactBlock(Stream s, Encoding encoding, List<(string Label, string Value)> rows, string? fiscalQr, string? linkUrl)
    {
        var url = fiscalQr ?? (ReceiptShareLink.IsPrintable(linkUrl) ? linkUrl!.Trim() : null);
        var look = QrLook();
        var width = ReceiptLayout.CharWidth;
        if (url != null)
        {
            var caption = fiscalQr is null ? ReceiptQrSizes.Caption(UserPreferences.Instance.ReceiptQrCaption) : "";
            SkiaSharp.SKBitmap? picture = null;
            try { picture = CompactReceiptRaster.RenderBlock(rows, url, Math.Max(64, ReceiptLayout.RasterWidthPixels), look.module, look.align); }
            catch (Exception ex) { PosLogger.Log($"Блок «QR + реквизиты» не нарисован — печатаю по отдельности: {ex.Message}", "PRINTER"); }
            if (picture != null)
            {
                using (picture)
                {
                    foreach (var line in ReceiptLineLayout.WrapCenter(caption, width))
                        WriteTextLine(s, encoding, line);
                    s.Write(new byte[] { 0x1B, 0x61, 0x00 });
                    EscPosCommands.WriteLineSpacing(s, 24);
                    GraphicReceiptSkia.WriteEscStarBandsCore(s, picture.Width, picture.Height, (x, y) =>
                    {
                        var p = picture.GetPixel(x, y);
                        return p.Red + p.Green + p.Blue < 384;
                    });
                    EscPosCommands.WriteLineSpacing(s, CompactReceipt.LineDots);
                }
                return;
            }
        }

        foreach (var (label, value) in rows)
            foreach (var line in CompactReceipt.RequisiteText(label, value, width))
                WriteTextLine(s, encoding, line);
        if (url != null)
        {
            WriteQr(s, url, look.module, look.align);
            EscPosCommands.WriteLineSpacing(s, CompactReceipt.LineDots);
        }
    }

    /// <summary>2026-11-26 (отчёт «Конкуренты», п. 3): подпись «Заказать онлайн» и родной QR принтера с адресом витрины магазина, по центру; нет адреса — ничего.</summary>
    private static void WriteShopQr(Stream s, Encoding encoding, string? url)
    {
        if (!ReceiptShareLink.IsPrintable(url))
            return;
        EscPosCommands.WriteLineFeed(s);
        var look = QrLook();
        s.Write(new byte[] { 0x1B, 0x61, (byte)look.align });
        WriteTextLine(s, encoding, StorefrontLink.Caption.ToUpperInvariant());
        s.Write(new byte[] { 0x1B, 0x61, 0x00 });
        WriteQr(s, url!.Trim(), look.module, look.align);
    }

    /// <summary>2026-11-26 (красивый чек по QR): подпись и родной QR принтера со ссылкой на страницу чека, по центру; нет ссылки — ничего.</summary>
    private static void WriteLinkQr(Stream s, Encoding encoding, string? url)
    {
        if (!ReceiptShareLink.IsPrintable(url))
            return;
        EscPosCommands.WriteLineFeed(s);
        var look = QrLook();
        var caption = ReceiptQrSizes.Caption(UserPreferences.Instance.ReceiptQrCaption);
        if (caption.Length > 0)
        {
            s.Write(new byte[] { 0x1B, 0x61, (byte)look.align });
            WriteTextLine(s, encoding, caption.ToUpperInvariant());
            s.Write(new byte[] { 0x1B, 0x61, 0x00 });
        }
        WriteQr(s, url!.Trim(), look.module, look.align);
    }

    /// <summary>2026-12-01: пробная печать QR из «Настройки → Печать»: подпись и QR с текущими настройками, тестовая ссылка без секретов; байты в порт принтера чека.</summary>
    public static byte[] BuildQrTestPayload(ReceiptPrinterSettings cfg) =>
        BuildEscPosPayload(cfg, Tr.T("ПРОБНАЯ ПЕЧАТЬ QR", "QR СЫНАК БАСМА", "QR TEST PRINT", "QR DENEME BASKI", "QR SINOV CHOP ETISH"), null, ReceiptQrSizes.TestUrl);

    /// <summary>Множитель высоты символов из общей настройки "Размер шрифта (px)" — той же,
    /// что использует графический режим (UserPreferences.GraphicFontSize). 2026-09-08: прошлая
    /// версия сводила весь диапазон 6–15px к 1x ("обычный" размер) — владелец пожаловался, что
    /// даже минимальное значение 6 визуально ничего не меняет. Это отчасти неизбежно: термопринтер
    /// физически не может печатать МЕНЬШЕ своего встроенного шрифта, только крупнее (GS ! —
    /// только множители ×1 и выше, обратного хода нет) — но теперь шаг между соседними значениями
    /// в выпадающем списке (6/8/10/12/14/16/18/20/22/24) заметен почти везде, а не только в
    /// верхней трети диапазона: 6px→×1 (родной размер принтера), 8-12px→×2, 14-17px→×3,
    /// 18-22px→×4, 24px→×5. Ширина не меняется (см. EscPosCommands.WriteCharacterSize) — только
    /// высота, чтобы не сломать выравнивание сумм под фиксированную ширину в символах.</summary>
    private static int TextFontHeightMultiplier() =>
        Math.Clamp((int)Math.Round(UserPreferences.Instance.GraphicFontSize / 5.0), 1, 5);

    /// <summary>2026-11-21 (редактор чека): строка чека по шаблону — жирность и размер (двойная высота / двойной размер) этой строки, затем возврат к обычному.</summary>
    private static void WriteLaidOutLine(Stream s, Encoding encoding, string rawLine, int baseHeight)
    {
        var text = ReceiptLineStyle.Parse(rawLine, out var bold, out var size);
        if (bold)
            s.Write(new byte[] { 0x1B, 0x45, 0x01 });
        if (size > 1 && !string.IsNullOrWhiteSpace(text))
            EscPosCommands.WriteCharacterSize(s, widthMultiplier: size >= 3 ? 2 : 1, heightMultiplier: Math.Clamp(baseHeight * 2, 2, 8)); // 2026-11-21: «высокий» — вдвое выше обычного текста (обычный уже зависит от размера шрифта в настройках)
        WriteTextLine(s, encoding, text);
        if (size > 1 && !string.IsNullOrWhiteSpace(text))
            EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: baseHeight);
        if (bold)
            s.Write(new byte[] { 0x1B, 0x45, 0x00 });
    }

    private static void WriteTextLine(Stream s, Encoding encoding, string line)
    {
        if (!string.IsNullOrEmpty(line))
            s.Write(encoding.GetBytes(line));

        EscPosCommands.WriteLineFeed(s);
    }

    /// <summary>2026-10-05: кодировка «utf8-pos» — встроенный принтер Android-кассы в режиме UTF-8 (Sunmi).</summary>
    public const string Utf8PosEncoding = "utf8-pos";

    private static bool IsUtf8Pos(string? userEnc) =>
        string.Equals((userEnc ?? "").Trim(), Utf8PosEncoding, StringComparison.OrdinalIgnoreCase);

    private static byte[] BuildUtf8PosReceipt(string text, string? qrUrl = null, string? shopQrUrl = null, bool compact = false)
    {
        using var s = new MemoryStream(capacity: Math.Max(512, text.Length * 3));
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        EscPosCommands.WriteInitialize(s);
        // FS & — многобайтовый режим, FS C 0xFF — кодировка UTF-8.
        s.Write(new byte[] { 0x1C, 0x26, 0x1C, 0x43, 0xFF });
        EscPosCommands.WriteDefaultLineSpacing(s);
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: compact ? 1 : TextFontHeightMultiplier());
        ReceiptMargins.WriteTop(s); // 2026-12-01: отступ сверху настраивается
        var utf8 = new UTF8Encoding(false);
        if (compact)
        {
            WriteCompactBody(s, utf8, lines, qrUrl);
            WriteShopQr(s, utf8, shopQrUrl);
            ReceiptMargins.WriteBottomAndCut(s);
            return s.ToArray();
        }
        var boldFirst = true;
        var laidOut = ReceiptLineStyle.IsLaidOut(text);
        foreach (var line in lines)
        {
            if (laidOut)
            {
                WriteLaidOutLine(s, utf8, line, TextFontHeightMultiplier());
                continue;
            }

            if (boldFirst && !string.IsNullOrWhiteSpace(line))
            {
                s.Write(new byte[] { 0x1B, 0x45, 0x01 });
                WriteTextLine(s, utf8, line);
                s.Write(new byte[] { 0x1B, 0x45, 0x00 });
                boldFirst = false;
                continue;
            }
            WriteTextLine(s, utf8, line);
        }
        EscPosCommands.WriteCharacterSize(s, widthMultiplier: 1, heightMultiplier: 1);
        WriteLinkQr(s, utf8, qrUrl);
        WriteShopQr(s, utf8, shopQrUrl);
        ReceiptMargins.WriteBottomAndCut(s); // 2026-12-01: отступ снизу настраивается (раньше LF + ESC d 3 ≈ 17 мм пустоты)
        return s.ToArray();
    }

    private static string NormalizeDevicePath(string raw)
    {
        var d = HardwarePortHelper.NormalizeLptPort(raw);
        if (d.StartsWith(@"\\", StringComparison.Ordinal))
            return d;
        return d;
    }

    private static string MapToDotNetEncoding(string userEnc)
    {
        var u = (userEnc ?? "cp866").Trim().ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal)
            .Replace("_", "", StringComparison.Ordinal);
        return u switch
        {
            "utf-8" or "utf8" => "windows-1251",
            "cp1251" or "windows-1251" or "wpc1251" => "windows-1251",
            "cp855" => "ibm855",
            "cp866" or "ibm866" => "cp866",
            _ => "cp866",
        };
    }

    private static int DefaultEscPosTableByte(string dotnetEncName)
    {
        if (dotnetEncName.Contains("1251", StringComparison.OrdinalIgnoreCase))
            return 46;
        if (string.Equals(dotnetEncName, "ibm855", StringComparison.OrdinalIgnoreCase))
            return 34;
        return 17;
    }
}
