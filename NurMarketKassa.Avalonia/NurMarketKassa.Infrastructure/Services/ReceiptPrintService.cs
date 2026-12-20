using System.Globalization;
using System.IO;
using NurMarketKassa.Configuration;

namespace NurMarketKassa.Services;

public static class ReceiptPrintService
{
    /// <summary>2026-10-15: одна очередь на чековый принтер — фоновая печать чеков (PosCheckoutService)
    /// и импульс ящика после продажи. Раньше импульс шёл мимо очереди: две наличные продажи подряд —
    /// импульс первой попадал в печать второго чека, порт занят, ящик не открывался (только запись в журнале).
    /// Не реентерабелен: внутри удержания нельзя вызывать то, что берёт его снова.
    /// 2026-10-16: это очередь ПОРЯДКА, не защита порта. Возврат/обмен (OperationReceiptPrinter), повторная печать из
    /// «Продаж», этикетки и keep-alive его не берут — и не должны: каждая запись на порт и так идёт по одной через
    /// блокировку порта в PrinterPortService.SendRawBytes (15 с, затем ошибка «принтер занят»). Порядок блокировок
    /// всегда PrinterGate → порт, обратного нет — взаимной блокировки нет.</summary>
    internal static readonly SemaphoreSlim PrinterGate = new(1, 1);

    /// <summary>2026-10-15: сколько импульс ящика ждёт очередь принтера (зависший принтер не должен держать ящик
    /// закрытым навсегда — по истечении импульс уходит всё равно).</summary>
    private static readonly TimeSpan DrawerGateTimeout = TimeSpan.FromSeconds(20);

    public static void PrintText(ReceiptPrinterSettings cfg, string text, int? charWidth = null, string? qrUrl = null, string? shopQrUrl = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        EscPosTextReceiptPrinter.ValidateSettings(cfg);
        EscPosTextReceiptPrinter.Print(cfg, text, charWidth, qrUrl, shopQrUrl);
    }

    public static void PrintGraphic(GraphicReceiptSettings settings, string text)
    {
        // 2026-11-06 (В18, АЛ-3): графический чек рисует Skia на Linux/Android, GDI+ на Windows (GraphicReceiptPrinter выбирает сам).
        ValidateGraphicSettings(settings);
        GraphicReceiptPrinter.Print(text, settings);
    }

    public static void PrintGraphicTest(GraphicReceiptSettings settings, string storeName)
    {
        ValidateGraphicSettings(settings);
        var bytes = GenerateGraphicTestBytes(settings, storeName);
        PrinterPortService.SendRawBytes(settings.DevicePath, bytes, settings.RetryCount);
    }

    /// <summary>Байты пробного графического чека (ESC *): Windows — GDI+, Linux/Android — Skia.</summary>
    public static byte[] GenerateGraphicTestBytes(GraphicReceiptSettings settings, string storeName) =>
        OperatingSystem.IsWindows() ? GenerateGraphicTestBytesGdi(settings, storeName) : GraphicReceiptSkia.GenerateTestReceiptImage(settings, storeName);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static byte[] GenerateGraphicTestBytesGdi(GraphicReceiptSettings settings, string storeName) =>
        GraphicReceiptGenerator.GenerateTestReceiptImage(settings, storeName);

    public static void SendRawBytes(string port, byte[] bytes, int retries = 3) =>
        PrinterPortService.SendRawBytes(port, bytes, retries);

    /// <summary>Открывает денежный ящик. Ящик подключён к чековому принтеру, а не к компьютеру,
    /// поэтому импульс уходит в тот же порт, что и чек (<see cref="UserPreferences.ReceiptDevicePath"/>).
    /// <paramref name="pinOverride"/> и <paramref name="portOverride"/> задают контакт и порт в обход
    /// сохранённых настроек — нужны кнопке проверки, чтобы перебрать оба контакта и только что
    /// введённый порт, ничего предварительно не сохраняя.
    /// Бросает исключение — вызывается из настроек, где кассиру надо показать причину.</summary>
    public static void OpenCashDrawer(int? pinOverride = null, string? portOverride = null)
    {
        OpenCashDrawer(pinOverride, portOverride, afterSale: false);
        FraudMonitor.OnDrawerNoSale(); // 2026-12-18: ящик открыт не продажей — для правила «ящик без продажи» модуля «ИИ-контроль кассы» (сама проверяет, подключён ли модуль)
    }

    /// <param name="afterSale">2026-10-11, владелец: «ящик открывает один раз и больше не открывает, проблема с принтером тоже».
    /// После продажи принтер может ещё печатать чек: ESC @ (сброс) очищает буфер печати — хвост чека пропадал, а импульс ящика
    /// терялся. После продажи — без сброса: ESC p и следом DLE DC4 (мгновенный импульс, выполняется даже во время печати).
    /// Кнопка проверки в настройках (принтер без дела) — со сбросом, как раньше.</param>
    public static void OpenCashDrawer(int? pinOverride, string? portOverride, bool afterSale)
    {
        var prefs = UserPreferences.Instance;
        var port = HardwarePortHelper.NormalizeLptPort(portOverride ?? prefs.ReceiptDevicePath);
        if (string.IsNullOrWhiteSpace(port))
            throw new InvalidOperationException("Не указан порт принтера, к которому подключён денежный ящик.");

        // 2026-10-01, владелец: «денежный ящик один раз заработал, потом перестал». Отдельное
        // задание из одной команды ESC p принтер выполнял, только если был в исходном состоянии;
        // после чека (режим страницы/графики, незакрытая строка) часть принтеров такую команду
        // молча пропускает. Перед импульсом — ESC @ (сброс принтера в исходное состояние).
        // Каждая попытка пишется в журнал с портом и контактом — по журналу клиента видно,
        // дошла ли команда до принтера.
        var pin = pinOverride ?? prefs.CashDrawerPin;
        using var ms = new MemoryStream();
        if (!afterSale)
        {
            ms.WriteByte(0x1B); // ESC @
            ms.WriteByte(0x40);
        }
        EscPosCommands.WriteOpenCashDrawer(ms, pin);
        if (afterSale)
            EscPosCommands.WriteRealtimeDrawerPulse(ms, pin);
        PosLogger.Log($"Денежный ящик: импульс на порт {port}, контакт {(pin == 1 ? 5 : 2)}{(afterSale ? ", после продажи (без сброса, + DLE DC4)" : "")}.", "PRINTER");
        PrinterPortService.SendRawBytes(port, ms.ToArray(), prefs.ReceiptRetryCount);
    }

    /// <summary>Открывает ящик после продажи, если он включён в настройках и оплата была наличной.
    /// При смешанной оплате ящик нужен только когда реально брали наличные (<paramref name="cashReceived"/> &gt; 0).
    /// Ошибку принтера сюда пускать нельзя: продажа уже проведена, и падение на открытии ящика
    /// выглядело бы для кассира как несостоявшаяся оплата — поэтому она только пишется в журнал.</summary>
    public static void TryOpenCashDrawerAfterSale(string? paymentMethodKey, string? cashReceived) =>
        TryOpenCashDrawerAfterSale(paymentMethodKey, cashReceived, null);

    /// <summary>2026-10-11: ящик — после печати чека (<paramref name="afterPrint"/>): чек и импульс шли на один принтер
    /// одновременно, и после первого раза принтер команду ящика пропускал. Печать не удалась — ящик всё равно открывается.</summary>
    public static void TryOpenCashDrawerAfterSale(string? paymentMethodKey, string? cashReceived, Task? afterPrint)
    {
        var prefs = UserPreferences.Instance;
        if (!prefs.CashDrawerEnabled)
        {
            PosLogger.Log("Денежный ящик: выключен в настройках кассы — не открываю.", "PRINTER");
            return;
        }

        var pm = (paymentMethodKey ?? "").Trim().ToLowerInvariant();
        var takesCash = pm switch
        {
            "cash" => true,
            "mixed" => double.TryParse(cashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var part) && part > 0,
            // 2026-10-27 (аудит кассы, Н-11): продажа в долг с наличной предоплатой — деньги в ящик положили.
            "debt-cash" => double.TryParse(cashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var prepaid) && prepaid > 0.005,
            _ => false,
        };
        if (!takesCash)
        {
            PosLogger.Log($"Денежный ящик: оплата «{pm}» без наличных — не открываю.", "PRINTER");
            return;
        }

        // В фоне, а не в потоке оплаты: порт может отвечать медленно (LPT пишется через отдельный
        // процесс copy, USB-принтер может просыпаться из энергосбережения), а оплата уже прошла —
        // кассир не должен ждать ящик. Ровно по этой причине из потока оплаты вынесена и печать,
        // см. LptReceiptPrinterService (живой баг 2026-09-07: "Проводим оплату…" висело навсегда).
        Task.Run(async () =>
        {
            try
            {
                if (afterPrint is not null)
                {
                    // Ждём чек, но не дольше 20 с: зависший принтер не должен держать ящик закрытым навсегда.
                    await Task.WhenAny(afterPrint, Task.Delay(20_000)).ConfigureAwait(false);
                    // Принтер дорезает и выдаёт чек — короткая пауза, чтобы импульс не попал в хвост печати.
                    await Task.Delay(400).ConfigureAwait(false);
                }

                // 2026-10-15: импульс — через ту же очередь, что и печать чеков (PrinterGate): чек следующей продажи
                // мог уже печататься, и импульс в занятый порт терялся. Очередь берётся только здесь, уже ПОСЛЕ
                // ожидания afterPrint (тот сам берёт и отпускает очередь) — пока ждём чек, очередь не держим,
                // взаимной блокировки нет. Не дождались очереди за 20 с — импульс всё равно отправляем.
                var gateTaken = await PrinterGate.WaitAsync(DrawerGateTimeout).ConfigureAwait(false);
                if (!gateTaken)
                    PosLogger.Log("Денежный ящик: очередь принтера занята дольше 20 с — импульс без очереди.", "PRINTER");
                try
                {
                    try
                    {
                        OpenCashDrawer(null, null, afterSale: true);
                    }
                    catch (Exception first)
                    {
                        // 2026-10-15: порт занят/не ответил — одна короткая повторная попытка.
                        PosLogger.Log($"Денежный ящик: первая попытка не удалась ({first.Message}) — повтор через 0,7 с.", "PRINTER");
                        await Task.Delay(700).ConfigureAwait(false);
                        OpenCashDrawer(null, null, afterSale: true);
                    }
                }
                finally
                {
                    if (gateTaken)
                        PrinterGate.Release();
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Не удалось открыть денежный ящик: {ex.Message}", "PRINTER");
            }
        }).FireAndForget("печать: чек в фоне"); // 2026-12-17: ошибка фона — в журнал
    }

    public static void PrintReceipt(
        string cartJson,
        string? offlineNote = null,
        string? paymentMethodKey = null,
        string? cashReceived = null,
        string? receiptText = null)
    {
        var prefs = UserPreferences.Instance;
        if (!prefs.ReceiptEnabled)
        {
            PosLogger.Log("ReceiptPrintService: печать пропущена — выключена в настройках кассы.", "PRINTER");
            return;
        }

        // 2026-11-26 (красивый чек по QR): ссылка на страницу чека едет первой служебной строкой текста — вынимаем её до любой обработки.
        receiptText = ReceiptShareLink.Split(receiptText ?? "", out var linkQrUrl);

        var text = !string.IsNullOrWhiteSpace(receiptText)
            ? receiptText
            : CartReceiptTextBuilder.BuildSimpleReceipt(cartJson, offlineNote, paymentMethodKey, cashReceived);

        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("Текст чека пуст.");

        // 2026-11-19 (eKassa): фискальный чек ГНС — как есть, с QR-картинкой (текстовый режим); в графическом режиме — текст без метки.
        if (text.StartsWith(FiscalServerReceipt.Marker, StringComparison.Ordinal))
        {
            text = text[FiscalServerReceipt.Marker.Length..];
            if (prefs.SelectedPrintMode != PrintMode.Graphic)
            {
                var fcfg = prefs.ToReceiptPrinterSettings();
                EscPosTextReceiptPrinter.ValidateSettings(fcfg);
                EscPosTextReceiptPrinter.PrintFiscal(fcfg, text);
                return;
            }

            // 2026-12-04: копия фискального чека в графическом режиме — всегда своей картинкой (пометка «КОПИЯ», QR фискальный, без своего QR и витрины).
            if (EkassaReceiptCopy.TryUnflag(ref text))
            {
                if (!prefs.GraphicReceiptEnabled)
                    throw new InvalidOperationException("Графический чек выключен в настройках кассы.");
                var copyGraphic = prefs.ToGraphicReceiptSettings();
                ValidateGraphicSettings(copyGraphic);
                PrinterPortService.SendRawBytes(copyGraphic.DevicePath, EkassaReceiptCopy.BuildGraphicPayload(text, copyGraphic), copyGraphic.RetryCount);
                return;
            }

            // 2026-12-04 (ekassa_print): графический режим — компактный фискальный чек картинкой; не построился — дальше прежний путь с текстом сервера.
            if (EkassaCompactReceipt.TrySplit(text, out var compactFiscal, out var serverText))
            {
                if (prefs.GraphicReceiptEnabled)
                {
                    var fiscalGraphic = prefs.ToGraphicReceiptSettings();
                    ValidateGraphicSettings(fiscalGraphic);
                    if (TryBuildGraphicFiscal(compactFiscal, fiscalGraphic) is { } fiscalBytes)
                    {
                        PrinterPortService.SendRawBytes(fiscalGraphic.DevicePath, fiscalBytes, fiscalGraphic.RetryCount);
                        return;
                    }
                }

                text = serverText;
            }
        }

        // 2026-11-26 (отчёт «Конкуренты», п. 3): адрес витрины магазина для второго QR («Заказать онлайн»); выключено или витрины нет — null.
        var shopQrUrl = prefs.PrintShopQr ? StorefrontLink.PrintableUrl() : null;

        // 2026-10-05: графический чек рисовался через System.Drawing — его нет на Android и Linux; там печатали текстом.
        // 2026-11-06 (В18, АЛ-3): теперь на Linux и Android графический чек рисует Skia — режим работает везде.
        if (prefs.SelectedPrintMode == PrintMode.Graphic)
        {
            if (!prefs.GraphicReceiptEnabled)
                throw new InvalidOperationException("Графический чек выключен в настройках кассы.");

            var graphic = prefs.ToGraphicReceiptSettings();
            if (CompactReceipt.IsCompact(text))
            {
                // 2026-12-04: компактный чек в графическом режиме рисуется целиком (Skia) — с QR слева и реквизитами справа.
                ValidateGraphicSettings(graphic);
                var bytes = CompactReceiptRaster.BuildGraphicPayload(text, graphic, prefs.PrintReceiptLinkQr ? linkQrUrl : null, shopQrUrl);
                PrinterPortService.SendRawBytes(graphic.DevicePath, bytes, graphic.RetryCount);
                return;
            }
            // 2026-11-26 (красивый чек по QR): в графическом режиме QR со ссылкой — картинкой в то же место, что и свой QR (оплаты); если свой QR включён, он важнее.
            string? linkPng = null;
            if (prefs.PrintReceiptLinkQr && linkQrUrl != null && !(graphic.ShowQrCode && !string.IsNullOrEmpty(graphic.QrCodePath) && File.Exists(graphic.QrCodePath)))
            {
                try
                {
                    linkPng = Path.Combine(Path.GetTempPath(), "nurmarket-receipt-link-qr-" + Guid.NewGuid().ToString("N") + ".png");
                    QrPngWriter.Write(linkQrUrl, 240, linkPng);
                    graphic.ShowQrCode = true;
                    graphic.QrCodePath = linkPng;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"QR со ссылкой на чек (графический режим) не создан: {ex.Message}", "PRINTER");
                    linkPng = null;
                }
            }
            // 2026-11-26 (отчёт «Конкуренты», п. 3): QR витрины. В графическом режиме у чека одно место под QR — оно важнее занято своим QR или QR чека;
            // тогда QR витрины не печатается (в текстовом режиме печатаются оба).
            string? shopPng = null;
            if (shopQrUrl != null && !(graphic.ShowQrCode && !string.IsNullOrEmpty(graphic.QrCodePath) && File.Exists(graphic.QrCodePath)))
            {
                try
                {
                    shopPng = Path.Combine(Path.GetTempPath(), "nurmarket-receipt-shop-qr-" + Guid.NewGuid().ToString("N") + ".png");
                    QrPngWriter.Write(shopQrUrl, 240, shopPng);
                    graphic.ShowQrCode = true;
                    graphic.QrCodePath = shopPng;
                    text = text.TrimEnd() + "\n" + StorefrontLink.Caption;
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"QR витрины на чеке (графический режим) не создан: {ex.Message}", "PRINTER");
                    shopPng = null;
                }
            }
            try
            {
                PrintGraphic(graphic, text);
            }
            finally
            {
                if (linkPng != null)
                    try { File.Delete(linkPng); } catch (IOException) { }
                if (shopPng != null)
                    try { File.Delete(shopPng); } catch (IOException) { }
            }
        }
        else
        {
            PrintText(prefs.ToReceiptPrinterSettings(), text, null, prefs.PrintReceiptLinkQr ? linkQrUrl : null, shopQrUrl);
        }
    }

    /// <summary>2026-12-04: байты компактного фискального чека для графического режима; null — не построились (печатается текст сервера).
    /// Своего QR (оплаты) и QR витрины на фискальном чеке нет.</summary>
    internal static byte[]? TryBuildGraphicFiscal(string compactText, GraphicReceiptSettings settings)
    {
        try
        {
            var paper = settings.PaperWidthPixels > 0 ? settings.PaperWidthPixels : ReceiptLayout.RasterWidthPixels;
            if (!EkassaCompactReceipt.QrFits(compactText, paper))
                return null;
            settings.ShowQrCode = false;
            return CompactReceiptRaster.BuildGraphicPayload(compactText, settings, null, null);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: компактный фискальный чек картинкой не построен ({ex.GetType().Name}: {ex.Message}) — печатаю текст сервера.", "WARNING");
            return null;
        }
    }

    private static void ValidateGraphicSettings(GraphicReceiptSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.DevicePath))
            throw new InvalidOperationException("Не указан порт принтера (LPT/COM).");
    }
}
