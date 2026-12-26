﻿using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Configuration;

namespace NurMarketKassa.Services;

public enum PrintMode
{
    Text,   // Текстовый ESC/POS
    Graphic // Графический чек
}

/// <summary>2026-09-08: личные коды доступа сотрудника для 4 защищённых действий кассы
/// (по просьбе владельца — "проверяй акаунт если это сотрудник, то по каждому доступу должен
/// быть код"). Пустой/null-код у конкретного сотрудника означает "этот код ещё не выдан" —
/// такой сотрудник не сможет выполнить именно это действие, пока владелец не впишет код в
/// разделе Настройки → Сотрудники. См. EmployeeAccessGate.</summary>
public sealed class EmployeeAccessCode
{
    public string Name { get; set; } = "";

    // 2026-10-18, аудит: открытые коды больше не хранятся — только что введённый код лежит здесь до
    // ближайшего сохранения настроек, затем превращается в хэш (EmployeeAccessGate.SecureStoredCodes).
    // Поля оставлены для чтения старого user-settings.json и старого облачного поля (кассы 1.17.58).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CartDeleteCode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WarehouseDeleteCode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductEditCode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductAddCode { get; set; }
    /// <summary>2026-10-18: код на приём оплаты долга (действие debtPayment, включается в «Оплате долга»).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DebtPaymentCode { get; set; }

    /// <summary>2026-10-18: хэши личных кодов (PBKDF2-SHA256 со случайной солью, см. EmployeeAccessGate) —
    /// только они хранятся на диске и уходят в облако.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CartDeleteCodeHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WarehouseDeleteCodeHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductEditCodeHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProductAddCodeHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DebtPaymentCodeHash { get; set; }

    /// <summary>2026-10-18, решение владельца (коды — 6 цифр): действия, у которых заданный код короче/не из 6 цифр
    /// (заданы до правила). Такие коды продолжают работать, у карточки — пометка «замените на 6 цифр».</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ShortCodes { get; set; }

    /// <summary>2026-09-08: id сотрудника на app.nurcrm.kg, если карточка появилась из
    /// "Загрузить с сайта" или "Добавить сотрудника" (создан через API) — нужен, чтобы кнопка
    /// "Удалить сотрудника" могла также удалить его на сервере. Null у карточек, введённых
    /// вручную (только локальный код доступа, без реального аккаунта на сайте).</summary>
    public string? ServerId { get; set; }

    /// <summary>2026-09-08: email сотрудника (логин на app.nurcrm.kg) — заполняется при создании
    /// через кассу или при "Загрузить с сайта".</summary>
    public string? Email { get; set; }

    /// <summary>2026-09-08: пароль, который сервер сам сгенерировал при создании сотрудника.
    /// 2026-10-18, аудит: пароль больше НЕ хранится (ни на диске, ни в облаке — облачные настройки
    /// компании читает любой сотрудник). Его показывают один раз в окне «Логин сотрудника»; поле
    /// оставлено только чтобы прочитать и стереть пароли, сохранённые прежними версиями.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LoginPassword { get; set; }

    /// <summary>2026-11-08, решение владельца («рабочее время сотрудника»): ограничение рабочего времени кассира. null/false — ограничения нет
    /// (смены открывают и закрывают вручную, как раньше). Поля едут в облако вместе со списком сотрудников (ToCloudSecure, версия списка),
    /// поэтому действуют на всех кассах магазина. См. WorkSchedule.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WorkLimitEnabled { get; set; }
    /// <summary>2026-11-08: начало и конец рабочего времени «ЧЧ:ММ» (местные часы ПК). Конец раньше начала — ночная смена (22:00–06:00).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkFrom { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkTo { get; set; }
    /// <summary>2026-11-08: дни недели рабочего времени (0 = воскресенье … 6 = суббота, как System.DayOfWeek); null/пусто — каждый день.
    /// Ночная смена относится к дню её начала.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? WorkDays { get; set; }
}

/// <summary>Локальные настройки POS (%AppData%\NurMarketKassa\user-settings.json).</summary>
public sealed partial class UserPreferences
{
    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public string ScaleComPort { get; set; } = "COM2";
    public int ScaleBaudRate { get; set; } = 9600;
    public bool ScaleEnabled { get; set; }

    // Дополнительные весы (2026-09-26, «подключение одновременно 2–3 весов»): свой COM-порт и
    // скорость, протокол (запрос веса, интервал опроса) — как у основных весов.
    public bool Scale2Enabled { get; set; }
    public string Scale2ComPort { get; set; } = "";
    public int Scale2BaudRate { get; set; } = 9600;
    public bool Scale3Enabled { get; set; }
    public string Scale3ComPort { get; set; } = "";
    public int Scale3BaudRate { get; set; } = 9600;
    public string? ScaleRequestHex { get; set; }
    public int ScalePollMs { get; set; }

    /// <summary>Бренд весов для выгрузки PLU (экран «Весы» в Настройках) — "shtrikh" (сервер
    /// сам говорит с весами по LAN) или "rongta" (через встроенный запуск RLS1000, см.
    /// RongtaScaleAutomationService).</summary>
    public string ScaleBrand { get; set; } = "shtrikh";

    /// <summary>Источник данных для Rongta — "site" (скачать .txp с сервера, по умолчанию) или
    /// "server" (свой TCP-сервер прямо из локального каталога, RongtaTcpServerService — по
    /// просьбе владельца 2026-09-19, работает без обращения к сайту в момент отправки).</summary>
    public string RongtaDataSource { get; set; } = "site";

    /// <summary>IP-адрес сетевых PLU-весов (Штрих-М или Rongta) — чисто для проверки связи
    /// («Проверить подключение» на экране Весы), кассой напрямую не используется: у Штрих-М
    /// связь целиком серверная, у Rongta — через RLS1000 (см. её doc-comment).</summary>
    public string? ScaleNetworkIp { get; set; }

    /// <summary>Порт своего TCP-сервера для Rongta (см. RongtaDataSource="server") — тот же
    /// порт нужно один раз вручную указать в самой RLS1000 (File → Options → TCP/IP).</summary>
    public int RongtaServerPort { get; set; } = 5001;

    /// <summary>2026-09-28: IP-адрес самих весов Rongta (окно «Настройки весов Rongta» и поиск
    /// весов в сети). Раньше Rongta делила поле ScaleNetworkIp со Штрих-М — теперь у каждой
    /// марки свой адрес; пустое значение при первом открытии окна подставляется из
    /// ScaleNetworkIp, если марка выбрана Rongta.</summary>
    public string? RongtaScaleIp { get; set; }

    /// <summary>TCP-порт для «Проверить связь» с весами Rongta. В руководствах Rongta порт самих
    /// весов не указан; 5001 — порт связи RLS1000 по умолчанию (SYSTEM.CFG [TCPIP] Port).</summary>
    public int RongtaScalePort { get; set; } = 5001;

    /// <summary>2026-09-28: IP-адрес весов TM-30F (JHScale) — для «Проверить связь» и подсказок
    /// по Spec150–153 в окне «Настройки весов TM-30F».</summary>
    public string? TmScaleIp { get; set; }

    /// <summary>Строка формата штрих-кода для весов TM-30F (конструктор в окне настроек),
    /// например B201E500J500A000A000A000. null — рекомендуемая под раскладку компании.</summary>
    public string? TmScaleBarcodeFormat { get; set; }

    /// <summary>2026-09-28: TCP-порт весов TM-30F (Dahua TM-A/TM-F). 4001 — зашит в datatransters.dll
    /// их программы «Русский масштаб» (в весах сетевой модуль ZLG ZNE-100T).</summary>
    public int TmScalePort { get; set; } = 4001;

    /// <summary>Знаков после запятой в цене на весах — должен совпадать с «Price point» в системных
    /// параметрах весов (у владельца «Integer [123]» → 0). Цена в строке PLU = сом × 10^знаков.</summary>
    public int TmScalePriceDecimals { get; set; }

    /// <summary>Знаков после запятой в цене для весов TM-30F (Dahua). 2026-09-28: живая запись обмена
    /// показала цену в тиынах (120 → «012000», 34,50 → «003450»), то есть 2 знака; прежнее поле
    /// TmScalePriceDecimals успело сохраниться в файлах нулём (ошибочное допущение), поэтому новое поле.</summary>
    public int TmScalePricePoint { get; set; } = 2;

    /// <summary>Разбирает <see cref="ScaleAmountPrefixes"/> в набор двузначных префиксов 20–29.</summary>
    public static HashSet<string> ParseAmountPrefixes(string? text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim();
            if (p.Length == 2 && p[0] == '2' && char.IsDigit(p[1]))
                set.Add(p);
        }
        return set;
    }

    /// <summary>«Префикс штрихкода» товара (F/FF в формате ШК весов). 20 — вес в режиме «авто» кассы.</summary>
    public int TmScaleBarcodePrefix { get; set; } = 20;

    /// <summary>2026-11-06: настройки весов «Штрих РС-200» одной строкой JSON (общая папка обмена, имена файлов, знаков в цене, раскладка штрихкода) —
    /// см. <see cref="NurMarketKassa.Services.Hardware.ShtrikhPcSettings"/>. null — по умолчанию из руководства.</summary>
    public string? ShtrikhPcConfig { get; set; }

    /// <summary>2026-11-13: настройки весов CAS одной строкой JSON (IP, порт, модель, префикс, знаки цены, форматы, параметры файла для CL-Works) —
    /// см. <see cref="NurMarketKassa.Services.Hardware.CasScaleSettings"/>. Только локально, на сервер не уходит. null — по умолчанию.</summary>
    public string? CasScaleConfig { get; set; }

    /// <summary>2026-11-06: пароль Windows весов РС-200 для сетевой папки. В памяти — открытым, в user-settings.json — только зашифрованный (ShtrikhPcPasswordProtected),
    /// в журнал и отчёты не попадает.</summary>
    public string? ShtrikhPcPassword { get; set; }

    /// <summary>Формат ШК весов Dahua (один из 15, DahuaTmBarcodeFormat.Variants) — только для
    /// примера и сверки в окне настроек: на весы касса его не отправляет. null — рекомендуемый.</summary>
    public string? TmScaleDahuaBarcode { get; set; }

    /// <summary>«line» — по строке с ответом (как их программа, по умолчанию), «batch» — одним пакетом.</summary>
    public string TmScaleSendMode { get; set; } = "line";

    /// <summary>Срок годности, дней, для всех отправляемых товаров (0 — не задан).</summary>
    public int TmScaleShelfLifeDays { get; set; }

    /// <summary>2026-11-13: весы Масса-К серий R/SL (протокол массы-К, TCP 5001, <see cref="NurMarketKassa.Services.Hardware.MassaKProtocol"/>): адрес весов.</summary>
    public string? MassaKScaleIp { get; set; }

    /// <summary>2026-11-13: TCP-порт весов Масса-К (по умолчанию 5001).</summary>
    public int MassaKScalePort { get; set; } = 5001;

    /// <summary>2026-11-13: префикс штрихкода товара на весах Масса-К (20…26, поле BarcodePrefix записи товара).</summary>
    public int MassaKBarcodePrefix { get; set; } = 20;

    /// <summary>2026-11-13: срок годности, дней, для товаров Масса-К (0 — не задан; на весах хранится в минутах).</summary>
    public int MassaKShelfLifeDays { get; set; }

    /// <summary>2026-11-13: название товара на весах Масса-К латиницей (если кириллица печатается мусором).</summary>
    public bool MassaKLatinNames { get; set; }

    /// <summary>2026-11-13: владелец подтвердил на живых весах, что товар и этикетка вышли верно (кнопка в окне «Масса-К»). Пока false — запись
    /// на весы идёт с подтверждением и пометкой «не проверено на весах», автоотправка выключена.</summary>
    public bool MassaKVerified { get; set; }

    /// <summary>2026-11-13: «больше не спрашивать» перед отправкой на Масса-К; действует только при <see cref="MassaKVerified"/>.</summary>
    public bool MassaKSkipConfirm { get; set; }

    /// <summary>2026-09-30: RongtaDataSource = «lan» — касса сама пишет товары на весы Rongta
    /// (протокол Dahua «!0V», TCP 4001, проверено на весах владельца).</summary>
    public bool RongtaDirectLan => string.Equals(RongtaDataSource, "lan", StringComparison.OrdinalIgnoreCase);

    /// <summary>Префикс весового штрих-кода, который Rongta печатает для отправленных кассой товаров.</summary>
    public int RongtaLanBarcodePrefix { get; set; } = 20;

    /// <summary>Срок годности, дней, для товаров, отправленных на Rongta напрямую (0 — не задан).</summary>
    public int RongtaLanShelfLifeDays { get; set; }

    /// <summary>2026-11-06: знаков после запятой в цене на весах Rongta (напрямую по сети) — «Price point» весов, 0..3; по умолчанию 2
    /// (так у владельца). Поле цены — 6 цифр, поэтому при 2 знаках предел 9999,99 сом, при 1 — 99 999,9, при 0 — 999 999.
    /// Должно совпадать с параметром на самих весах (касса его не меняет).</summary>
    public int RongtaPricePoint { get; set; } = 2;

    /// <summary>Тип штрих-кода, выбранный на весах Rongta (Appendix II, RongtaBarcodeFormat). На весах
    /// владельца 30.09 — 02: «DD IIIII PPPPP C» (этикетка 2034567002908).
    /// 2026-11-13: для НОВЫХ настроек по умолчанию 07 («DD IIIII WW.WWW C», префикс 20) — проверено вживую на RLS1000: штрихкод есть при любой сумме (тип 02 терял его от 1000 сом).
    /// Тем, у кого настройки уже сохранены (в файле есть тип), значение не меняется — см. UserPreferences.Load.</summary>
    public int RongtaBarcodeType { get; set; } = 7;

    /// <summary>2026-11-13 (руководство RLS1000, команда 0110: поле «Barcode type», 2 цифры): тип штрихкода, который касса пишет в каждую запись товара
    /// в способе «свой сервер» (через программу RLS1000). null — структура в «Настройках весов Rongta» → «Штрих-код» ещё не выбиралась: как раньше
    /// тип 05 и отдел 21. Задаётся выбором структуры там же (и кнопкой «Выбрать структуру без ограничения суммы»). В прямом режиме (порт 4001)
    /// тип карточки кассой не задаётся — поле madv4 проверено на весах владельца 12.11, не влияет.
    /// 2026-11-13: у НОВЫХ настроек выбрана структура 07 (рекомендуемая, проверена вживую) — касса пишет её в весовые карточки по UDP 5001 при «Отправить на весы»;
    /// у уже сохранённых настроек, где структура не выбиралась, остаётся null (см. UserPreferences.Load) — молча ничего не меняем.</summary>
    public int? RongtaServerBarcodeType { get; set; } = 7;

    /// <summary>2026-09-30: сколько кнопок быстрого вызова на весах (окно «Кнопки весов»).</summary>
    public int ScaleKeyCount { get; set; } = 70;

    // Дисплей цены покупателя (отдельная COM-коробочка, не второй монитор — см.
    // PoleDisplayService, 2026-09-04)
    public string PoleDisplayComPort { get; set; } = "COM3";
    public int PoleDisplayBaudRate { get; set; } = 2400;
    public bool PoleDisplayEnabled { get; set; }
    /// <summary>«led» — цифровое табло на 8 цифр (LED8N, как на корпусе CY25), «text» — текстовый
    /// дисплей 2×20 (CD5220). См. PoleDisplayService.</summary>
    public string PoleDisplayProtocol { get; set; } = "led";

    // Принтер – общие настройки
    public string ReceiptDevicePath { get; set; } = "LPT1";
    public bool ReceiptEnabled { get; set; }

    /// <summary>2026-09-29, просьба магазина: переключатель «Напечатать чек» в окне оплаты
    /// запоминает последний выбор кассира — между оплатами, после перезапуска и обновления.
    /// null — кассир его ещё не трогал: окно оплаты, как и раньше, берёт <see cref="ReceiptEnabled"/>
    /// («Печатать чек после оплаты» в настройках). Без включённой печати в настройках чек не
    /// печатается при любом значении.</summary>
    public bool? CheckoutPrintReceipt { get; set; }

    /// <summary>Начальное положение «Напечатать чек» в окне оплаты (см. <see cref="CheckoutPrintReceipt"/>).</summary>
    public bool CheckoutPrintReceiptDefault => ReceiptEnabled && (CheckoutPrintReceipt ?? true);

    /// <summary>2026-11-06 (Д4-15): в окне оплаты «Безналичные» последний выбор «Карта» (терминал, без банка и QR) или «QR» (false — QR, как было). Запоминается между оплатами и перезапусками.</summary>
    public bool CheckoutCardPay { get; set; }

    /// <summary>Денежный ящик подключается не к компьютеру, а к чековому принтеру (разъём "DK"),
    /// поэтому отдельного порта у него нет — импульс уходит в <see cref="ReceiptDevicePath"/>.
    /// Выключено по умолчанию: у кассы без ящика лишняя команда принтеру не нужна.</summary>
    public bool CashDrawerEnabled { get; set; }

    /// <summary>Контакт разъёма для импульса: 0 — контакт 2 (обычный случай), 1 — контакт 5.
    /// Зависит от распайки кабеля ящика; при неверном значении ящик просто не открывается,
    /// ошибки не будет — поэтому значение вынесено в настройки, а рядом есть кнопка проверки.</summary>
    public int CashDrawerPin { get; set; }

    /// <summary>Путь устройства/имя принтера для печати ценников (spooler-имя, \\.\USBxxx,
    /// LPT/COM или WinUSB-адрес VID:PID) — см. PrinterDiscoveryService.Discover().</summary>
    public string? LabelPrinterDevicePath { get; set; }

    /// <summary>2026-11-01: запомненные сетевые принтеры (LAN, TCP 9100) через «;» — «TCP:192.168.1.50:9100;…»; попадают в списки принтеров чеков и этикеток.</summary>
    public string? KnownNetworkPrinters { get; set; }

    // 2026-10-01, владелец: «настройка штрихкодовой: пропускает наклейки и печатает не на том
    // месте». Калибровка принтера этикеток (на этом ПК, для этикеток и ценников):
    // LabelPageFromTemplate — размер страницы драйверу из шаблона (иначе драйвер тянул ленту по
    // своему размеру бумаги и проскакивал наклейку); зазор между наклейками; сдвиг картинки;
    // язык прямой печати (без драйвера): escpos — как раньше, escpos_gap — после этикетки подача
    // до следующей (GS FF), tspl — команды этикеточных принтеров (SIZE/GAP/BITMAP/PRINT).
    public bool LabelPageFromTemplate { get; set; } = true;

    // 2026-10-31: документы перемещения создаются сами при «Отправить» (карточка перемещения, вкладка «Документы»):
    // накладная — по умолчанию ВКЛ, акт приёма-передачи и транспортный документ — по умолчанию ВЫКЛ.
    public bool TransferAutoWaybill { get; set; } = true;
    public bool TransferAutoOther { get; set; }

    // 2026-11-09 (владелец: «при повторном скане того же товара — окно «Сколько штук?», и на закупках в десктопе»): «Склад → Приёмка» и «Закупки → Приём товара».
    // По умолчанию ВКЛ; кто набирает количество серией сканов «пик-пик», выключает в «Настройки → Операции». Только на этом компьютере (облачной синхронизации нет).
    public bool AskQtyOnRepeatScan { get; set; } = true;

    // 2026-12-03 (отзыв клиента через владельца: «после другой продажи касса сама возвращается в отложенный чек, и при спешке его продают вместе с новым»):
    // «Отложенный чек остаётся отложенным, пока не откроют сами». По умолчанию выключено — касса ведёт себя как раньше. Только на этом компьютере.
    public bool HeldReceiptStaysHeld { get; set; }

    // 2026-12-03 (просьба владельца): «Запомнить последний поиск» — набранный в поиске кассы текст сам не стирается после добавления товара
    // и сохраняется после перезапуска. По умолчанию выключено — касса ведёт себя как раньше. Только на этом компьютере.
    public bool RememberLastSearch { get; set; }

    // 2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов» для Windows): кнопка камеры в чеке, поиске и приёмке.
    // 0 — «Сам» (по умолчанию): кнопка есть, только если в компьютере найдена камера; 1 — «Всегда»; 2 — «Никогда». Только на этом компьютере.
    public int CameraScanButtonMode { get; set; }

    // 2026-12-12: какая камера выбрана в окне «Сканер камерой» (если их несколько) — идентификатор устройства из браузера окна; пусто — первая.
    public string CameraScanDeviceId { get; set; } = "";
    public double LabelGapMm { get; set; } = 2;
    public double LabelOffsetXMm { get; set; }
    public double LabelOffsetYMm { get; set; }
    public string LabelRawLanguage { get; set; } = "escpos";

    // 2026-11-01 (П-7, из веба): команды TSPL принтера этикеток. null — «не задавать»: в задание команда не добавляется (поведение прежнее).
    /// <summary>DENSITY 0–15 (темнее/светлее).</summary>
    public int? LabelTsplDensity { get; set; }
    /// <summary>SPEED 2–6.</summary>
    public int? LabelTsplSpeed { get; set; }
    /// <summary>DIRECTION: true — 1 (повернуть на 180°), false — 0.</summary>
    public bool? LabelTsplFlip { get; set; }
    /// <summary>Датчик: "gap" — зазор (SET GAP ON + GAP), "bline" — чёрная метка (BLINE).</summary>
    public string? LabelTsplSensor { get; set; }
    /// <summary>Ширина ленты: 58 (узкая) или 80 (широкая) мм.</summary>
    public int ReceiptPaperWidthMm { get; set; } = ReceiptPaperProfile.Paper58mm;

    // 2026-10-01: своя ширина печати для 58 и 80 мм (символов в строке — по ней же длина линий
    // «-----», и точек графики), 0 — стандарт. Сразу передаётся в ReceiptPaperProfile.
    private int _receiptCharWidth58, _receiptCharWidth80, _receiptDots58, _receiptDots80;
    public int ReceiptCharWidth58 { get => _receiptCharWidth58; set { _receiptCharWidth58 = value; ReceiptPaperProfile.CharWidth58Override = value; } }
    public int ReceiptCharWidth80 { get => _receiptCharWidth80; set { _receiptCharWidth80 = value; ReceiptPaperProfile.CharWidth80Override = value; } }
    public int ReceiptDots58 { get => _receiptDots58; set { _receiptDots58 = value; ReceiptPaperProfile.Dots58Override = value; } }
    public int ReceiptDots80 { get => _receiptDots80; set { _receiptDots80 = value; ReceiptPaperProfile.Dots80Override = value; } }

    // ===== ТЕКСТОВЫЙ РЕЖИМ =====
    public string ReceiptEncoding { get; set; } = "wpc1251";
    public int? ReceiptEscPosTable { get; set; }
    public int? ReceiptEscR { get; set; }
    public int ReceiptRetryCount { get; set; } = 3;

    // ===== ГРАФИЧЕСКИЙ РЕЖИМ =====
    public bool GraphicReceiptEnabled { get; set; } = false;
    public string QrCodePath { get; set; } = "";
    public int GraphicPaperWidthPixels { get; set; } = 384;
    public string GraphicFontFamily { get; set; } = "Consolas";
    public float GraphicFontSize { get; set; } = 16f; // 16 — более крупный, как на фото
    public PrintMode SelectedPrintMode { get; set; } = PrintMode.Text;

    // Элементы графического чека
    public bool ShowStoreName { get; set; } = true;
    public bool ShowAddress { get; set; } = true;
    public bool ShowInn { get; set; } = true;
    public bool ShowReceiptNumber { get; set; } = true;
    public bool ShowDate { get; set; } = true;
    public bool ShowItems { get; set; } = true;
    public bool ShowTotal { get; set; } = true;
    public bool ShowQrCode { get; set; } = false;
    /// <summary>2026-11-26 (красивый чек по QR): печатать на чеке QR со ссылкой на страницу чека (покупатель наводит камеру — открывается чек).
    /// По умолчанию включено; ссылку даёт сервер (share_url), нет ссылки — QR не печатается.</summary>
    public bool PrintReceiptLinkQr { get; set; } = true;

    // 2026-12-01 (владелец: «QR невозможно настроить», «очень большой отступ сверху и снизу чека»): настройки QR на чеке и отступы ленты.
    // В файле настроек — nullable (старый файл = значения по умолчанию).
    /// <summary>Размер QR: 0 — маленький, 1 — средний (по умолчанию), 2 — большой.</summary>
    public int ReceiptQrSize { get; set; } = 1;
    /// <summary>Положение QR: 0 — слева, 1 — по центру (по умолчанию), 2 — справа.</summary>
    public int ReceiptQrAlign { get; set; } = 1;
    /// <summary>Подпись над QR электронного чека; null — стандартная «Электронный чек», пусто — без подписи.</summary>
    public string? ReceiptQrCaption { get; set; }
    // 2026-12-04 (компактный чек по примеру владельца): вид чека продажи. false — прежний («Обычный»), true — «Компактный» (CompactReceipt).
    // У действующих клиентов чек не меняется (в старом файле настроек поля нет — false); новой установке без следов прежней — true (UserPreferences.Load.cs).
    public bool ReceiptCompact { get; set; }
    /// <summary>Отступ сверху чека, мм (0–30), по умолчанию 0.</summary>
    public int ReceiptTopMarginMm { get; set; } = ReceiptMargins.DefaultTopMm;
    /// <summary>Отступ снизу перед отрезкой, мм (0–30), по умолчанию 8.</summary>
    public int ReceiptBottomMarginMm { get; set; } = ReceiptMargins.DefaultBottomMm;
    /// <summary>2026-11-26 (отчёт «Конкуренты», п. 3): печатать на чеке второй QR — на витрину магазина (market.nurcrm.kg/catalog/{slug}) с подписью «Заказать онлайн».
    /// По умолчанию выключено: у действующих клиентов чек после обновления не меняется. Нет витрины (нет адреса) — QR не печатается.</summary>
    public bool PrintShopQr { get; set; }
    /// <summary>2026-11-27 (просьба владельца, чек Умага): печатать штрихкод товара в строке позиции чека продажи, копии и возврата — «Название [штрихкод]».
    /// По умолчанию выключено: чеки действующих клиентов не меняются. Пусто у товара (весовой без кода, нет штрихкода) — скобки не печатаются.</summary>
    public bool ReceiptItemBarcode { get; set; }
    /// <summary>2026-11-27: где печатать штрихкод — false: в скобках после названия (как у Умага), true: отдельной строкой под названием.</summary>
    public bool ReceiptItemBarcodeOwnLine { get; set; }
    /// <summary>2026-11-26: адрес витрины (slug) магазина, запомненный с сервера, и компания, которой он принадлежит (чтобы после смены входа чужой адрес не печатался).</summary>
    public string? StorefrontSlug { get; set; }
    public string? StorefrontSlugCompany { get; set; }

    // Остальные настройки
    public bool Fullscreen { get; set; } = true;

    /// <summary>Этап 8 бэклога "Доработки": "настоящий" полноэкранный режим (Avalonia
    /// WindowState.FullScreen) вместо текущего "полный экран в окне" (SystemDecorations=None +
    /// Maximized) — на части моноблоков/неоптимизированных Windows последний всё равно даёт
    /// проглядывать панели задач/меню "Пуск". Действует только когда Fullscreen тоже включён
    /// (см. FullscreenHelper.Apply) — самостоятельного смысла без него не имеет.</summary>
    public bool TrueFullscreen { get; set; } = true;
    /// <summary>
    /// 2026-12-02: «Лёгкий интерфейс» (раньше «режим слабого устройства»): без анимаций, размытия, узоров, теней и обоев, полная синхронизация каталога реже.
    /// Отрисовку (видеокарта/программная) НЕ меняет — её выбирают отдельно («Режим отрисовки»); раньше режим включал программный рендер и на слабых моноблоках ухудшал работу.
    /// Применяется сразу, без перезапуска.
    /// </summary>
    public bool LowPerformanceMode { get; set; }

    /// <summary>2026-11-21 (просьба владельца «при включении режима слабого ПК не обязательно перезаходить»): режим слабого устройства меняется на лету.
    /// Событие — для окон и служб, которые читают настройку один раз при построении (тема, обои, стекло); анимации, затемнение под модалками, интервалы
    /// опроса сервера читают её при каждом использовании и подхватывают сами. Только программная отрисовка (рендер Avalonia) задаётся при запуске.</summary>
    public static event Action? LowPerformanceModeChanged;

    /// <summary>2026-11-21: переключатель режима слабого устройства — сразу, без «Сохранить»; зовёт <see cref="LowPerformanceModeChanged"/>.</summary>
    public static void SetLowPerformanceMode(bool on)
    {
        if (Instance.LowPerformanceMode == on)
            return;
        Instance.LowPerformanceMode = on;
        Instance.SaveToDisk();
        LowPerformanceModeChanged?.Invoke();
    }

    /// <summary>2026-11-21: единое чистое правило автоопределения слабого ПК: мало оперативной памяти (до 4 ГБ) или мало ядер (до 2).
    /// Принимает цифры, чтобы проверяться тестом без железа.</summary>
    public static bool LooksLikeWeakPc(long totalMemoryBytes, int logicalCores) =>
        (totalMemoryBytes > 0 && totalMemoryBytes <= 4L * 1024 * 1024 * 1024 + 256L * 1024 * 1024) || (logicalCores > 0 && logicalCores <= 2);

    /// <summary>2026-11-21: подсказка «Включить режим слабого ПК?» уже показывалась на этом компьютере (один раз; настройка этого ПК).</summary>
    public bool WeakPcHintShown { get; set; }

    /// <summary>2026-11-11 (решение владельца): размытие фона под модалками — «для мощных ПК». По умолчанию ВЫКЛ (на встроенной видеокарте
    /// размытие всего окна тормозило открытие модалок). Настройка этого компьютера: в облако не уходит, при смене компании не сбрасывается.
    /// Применяется сразу (ModalMotion.BlurEnabled читает её при каждом открытии модалки); в «режиме слабого устройства» не действует.</summary>
    public bool ModalBackgroundBlur { get; set; }

    /// <summary>2026-11-11: переключатель размытия — сразу, без «Сохранить».</summary>
    public static void SetModalBackgroundBlur(bool on)
    {
        if (Instance.ModalBackgroundBlur == on)
            return;
        Instance.ModalBackgroundBlur = on;
        Instance.SaveToDisk();
    }

    /// <summary>2026-11-11 (решение владельца, «после сворачивания остаётся пол-окна» на некоторых видеокартах): режим отрисовки Windows —
    /// "auto" (как было: DirectComposition), "compat" (без DirectComposition) или "software" (без видеокарты). Только Windows,
    /// настройка этого компьютера (в облако не уходит), применяется при следующем запуске (Program читает user-settings.json до старта окна).</summary>
    public string WindowsRenderMode { get; set; } = "auto";

    /// <summary>2026-11-06 (Л4-19, решение владельца): просить PIN владельца при запуске программы владельца на ПК, где стоит касса. По умолчанию ВЫКЛ — владелец включает
    /// в настройках программы владельца. Раньше PIN спрашивался всегда, а у многих PIN не задан — без него на этом ПК не войти без пароля.</summary>
    public bool AskOwnerPinOnKassaPc { get; set; }

    /// <summary>Голосовое управление кассой (Vosk, офлайн, 2026-09-04) — кассир говорит
    /// ключевое слово "касса" и название товара с количеством, касса сама ищет и добавляет
    /// его в чек. Выключено по умолчанию — постоянное прослушивание нагружает CPU, включать
    /// только на достаточно мощном железе.
    /// 2026-10-27: голосовое управление убрано (есть ИИ-ассистент) — поле осталось только для совместимости файла настроек, не используется.</summary>
    public bool VoiceControlEnabled { get; set; }

    public int AppliedPublishDefaultsVersion { get; set; }
    public DateTime? LastUpdateCheckUtc { get; set; }
    public bool DarkTheme { get; set; } = true;
    /// <summary>Выбранная тема оформления (см. AccentThemeService.AvailableThemes). 2026-09-23:
    /// прежний набор тем снят, значение по умолчанию — "classic", родной вид кассы. Старые
    /// значения ("gold", "navy", "glass"…) в уже сохранённых настройках не мешают: неизвестный
    /// id сводится к "classic".</summary>
    // 2026-10-22: для новых установок и настроек без сохранённого выбора — брендовая тема «NUR CRM» (id "nurmarket"); сохранённый выбор не трогаем.
    public string AccentTheme { get; set; } = "nurmarket";

    /// <summary>Раскладка главного экрана кассы (2026-09-06): "standard" — текущая (каталог +
    /// корзина рядом, resizable), "onec" — альтернативная, в стиле 1С "Рабочее место кассира"
    /// (крупные плитки, чек фиксированной колонкой справа, numpad для количества). Переключается
    /// в Настройках → Экран, применяется мгновенно без перезапуска (см. App.ApplyMainLayoutMode).</summary>
    public string MainLayoutMode { get; set; } = "standard";

    /// <summary>Прозрачность темы "Жидкое стекло" (0–100, где 100 — почти полностью прозрачно,
    /// 0 — почти непрозрачно) — настраивается ползунком в Маркетплейс → Темы, влияет только
    /// на тему glass (см. AccentThemeService.GlassCardBrush).</summary>
    public double GlassOpacityPercent { get; set; } = 80;

    /// <summary>Вкл/выкл эффекта "Жидкое стекло" (п.1.3 бэклога) — включено (по умолчанию):
    /// как сейчас, глянцевая полупрозрачная текстура карточек + мягкий блюр на кассе.
    /// Выключено: матовые, слабо прозрачные карточки, без блюра — тема "glass" сохраняет
    /// только форму/скруглённость, не стеклянный вид.</summary>
    public bool LiquidGlassEnabled { get; set; } = true;

    /// <summary>Масштаб интерфейса кассы (Настройки → Экран → «Масштаб»), 50–200%, 100 —
    /// обычный размер. Применяется через LayoutTransformControl в MainWindow (см.
    /// MainWindow.RefreshUiScale) — в отличие от простого RenderTransform, он также
    /// корректно пересчитывает координаты кликов/попаданий курсором под новым масштабом.</summary>
    public double UiScalePercent { get; set; } = 100;

    /// <summary>2026-10-04, владелец: «сделай редизайн, учитывай маленькие экраны и сенсорные моноблоки,
    /// где не умещается всё». Компактный вид «Классики» (шапка с меню «⋯», строки чека в два ряда,
    /// кнопки не меньше 44 точек): "auto" — сам включается, когда обычный вид не помещается на экран
    /// в выбранном масштабе (1024×768, 1280×800, 1366×768…), "on" — всегда, "off" — никогда (как до
    /// 1.17.46). По умолчанию "auto": у старых настроек поля нет — обновление их не меняет.</summary>
    public string CompactLayoutMode { get; set; } = "auto";

    /// <summary>2026-11-29 (владелец: «Windows иногда видит сенсорный экран/моноблок как мышь»): ручной переключатель «Сенсорный режим» (Настройки → Экран).
    /// "auto" — как раньше (касса сама решает по размеру окна, сенсору и первому касанию), "on" — всегда сенсорные размеры и поведение
    /// (кнопки не меньше 44, порог прокрутки пальцем, клавиатура по нажатию в поле), "off" — никогда. По умолчанию "auto": у старых настроек поля нет —
    /// обновление их не меняет. Свойство этого компьютера (в облако не уходит, при смене компании не сбрасывается). Читает ScreenProfile.TouchOverride.</summary>
    public string TouchMode { get; set; } = "auto";

    /// <summary>2026-12-02: вопрос «Это сенсорный экран?» (TouchModeAdvisor): null — не спрашивали, "done" — ответили, иначе дата ISO, раньше которой не спрашиваем (после «Отмена» — 7 дней).
    /// Нет в старом файле — null (спросим один раз на небольшом экране без сенсора). Свойство этого компьютера.</summary>
    public string? TouchQuestionState { get; set; }

    /// <summary>2026-11-29: «Сенсорный режим» изменён в настройках — открытые окна подхватывают его сразу (TouchFit.Reapply).</summary>
    public static event Action? TouchModeChanged;

    public static void SetTouchMode(string mode)
    {
        mode = ResolveTouchMode(mode);
        if (Instance.TouchMode == mode)
            return;
        Instance.TouchMode = mode;
        Instance.SaveToDisk();
        TouchModeChanged?.Invoke();
    }

    /// <summary>Код тестировщика обновлений (см. UpdateChannel). Пусто — обычный канал.</summary>
    public string UpdateTesterCode { get; set; } = "";

    /// <summary>Размер карточек каталога кассы (Настройки → Экран), 70–160%, 100 — как задумано
    /// темой. Отдельно от общего масштаба: крупные плитки нужны сенсорному экрану, мелкие —
    /// большому каталогу, а шапку и чек при этом менять незачем.</summary>
    public double CatalogTileScalePercent { get; set; } = 100;

    /// <summary>2026-10-30, владелец: сортировка списка Склада по столбцу («stock:asc», «name:desc»…; пусто — без сортировки).</summary>
    public string WarehouseProductSort { get; set; } = "";

    /// <summary>Сфера магазина (2026-09-25, Настройки → Операции): «grocery» — продуктовый, как было;
    /// «clothing» — одежда и похожие, при оплате можно указать консультанта; «services» — чаще всего
    /// продаются услуги, каталог открывается на них.</summary>
    public string MarketSphere { get; set; } = MarketSpheres.Grocery;

    /// <summary>2026-09-29, правило владельца «при обновлениях не меняй установленные клиентом
    /// настройки»: вид магазина с сервера, который касса уже видела (см. MarketSphereSync). Пока он не
    /// меняется на сервере, выбор клиента в этой кассе не перезаписывается — раньше серверный вид
    /// затирал его при каждом запуске и после каждого обновления. null — ещё не видела.</summary>
    public string? MarketSphereServerSeen { get; set; }

    /// <summary>2026-10-06, владелец: «новым клиентам при первом запуске спрашивать сферу маркета». true — новая установка
    /// (файла настроек ещё не было): после входа касса один раз спросит вид магазина, если у компании на сервере он не задан
    /// (MarketSphereChoiceWindow). У уже работающих касс в файле этого поля нет — false, ничего не спрашивается.</summary>
    public bool MarketSphereChoicePending { get; set; } = true;

    /// <summary>В файле настроек был вид магазина — касса уже была настроена (не новая установка).
    /// Только на время запуска, на диск не пишется.</summary>
    public bool MarketSphereWasInFile { get; private set; }

    /// <summary>2026-10-26 (ТЗ хозмаг ХМ1 + СФ1): точная сфера магазина (например «hardware»), когда она не совпадает с базовой.
    /// MarketSphere всегда остаётся БАЗОВОЙ (grocery / clothing / services) — от неё зависят прежние ветки и поле market_sphere
    /// на сервере (значение hardware сервер отклонит). null — точная сфера не задана (все существующие магазины).
    /// Ключ общих настроек компании (SettingsCloudSync.CompanyKeys): другие кассы магазина видят ту же сферу.</summary>
    public string? MarketSphereDetail { get; set; }

    /// <summary>2026-11-08: метка последнего применённого назначения вида магазина от техподдержки (MarketSphereLock, ключ
    /// SupportMarketSphere общих настроек). Каждое назначение применяется один раз; null — назначений не было.</summary>
    public string? SupportSphereAppliedStamp { get; set; }

    /// <summary>Ручной оверрайд скруглённости кнопок (px) поверх значения активной темы —
    /// null означает "как задано в теме" (см. AccentThemeService.Apply).</summary>
    public double? CustomButtonRadius { get; set; }

    /// <summary>Ручной оверрайд скруглённости карточек/окон (px) поверх значения активной
    /// темы — null означает "как задано в теме".</summary>
    public double? CustomCardRadius { get; set; }

    /// <summary>Свой акцентный цвет по HEX (например "#FF6B00") — используется только когда
    /// AccentTheme == "custom" (см. AccentThemeService.BuildCustomTheme).</summary>
    public string? CustomAccentHex { get; set; }

    /// <summary>Оверрайд шрифта приложения (семейство) поверх системного по умолчанию — null
    /// означает "как всегда было" (Segoe UI). Настраивается в модалке "⚙ Настройка темы".</summary>
    public string? CustomFontFamily { get; set; }

    /// <summary>Оверрайд базового размера шрифта (px) — null означает "как всегда было".</summary>
    public double? CustomFontSize { get; set; }

    /// <summary>Оверрайд цвета текста по HEX поверх BrushText (светлого/тёмного режима) — null
    /// означает "как всегда было" (нативный цвет темы). Настраивается в модалке "⚙ Настройка
    /// темы" вместе со шрифтом.</summary>
    public string? CustomTextColor { get; set; }

    /// <summary>ID платных тем, разблокированных вводом серийного номера (см.
    /// MarketplaceView.TryValidateSerial) — "gold"/"blue" сюда не попадают, они и так
    /// бесплатны. Пока нет реальной оплаты/сервера лицензий — это офлайн-список,
    /// подтверждённый только локальной проверкой серийника.</summary>
    public List<string> UnlockedThemeIds { get; set; } = new();

    /// <summary>2026-09-07: мастер-ключ (LicenseKeys.MasterTestSerial) теперь даёт временный
    /// доступ на 15 минут, а не навсегда — постоянные ключи для реальной покупки отдельные
    /// (см. LicenseKeys.IsPermanentSerial и docs/paid-serial-keys.md). Эти два поля — учёт того,
    /// что именно было открыто мастер-ключом и когда истекает: по истечении LicenseKeys.ExpireIfDue()
    /// сбрасывает обратно ровно эти флаги/темы, не трогая то, что куплено постоянным ключом.</summary>
    public DateTime? MasterAccessExpiresAtUtc { get; set; }
    public List<string> MasterUnlockedFeatureFlags { get; set; } = new();

    /// <summary>2026-10-05: пакеты функций «Стандарта», подключённые на «Старте» (TariffGate.Packs).</summary>
    public List<string> UnlockedPacks { get; set; } = new();

    /// <summary>2026-10-05: разделы меню, которые владелец скрыл в настройках (SectionVisibility).</summary>
    public List<string> HiddenSections { get; set; } = new();
    public List<string> MasterUnlockedThemeIds { get; set; } = new();

    /// <summary>Голосовое управление — платная доп. услуга (см. MarketplaceView, "Доп. функции"):
    /// пакет распознавания речи (~113 МБ) больше не входит в базовую установку, его нужно
    /// разблокировать серийным номером и скачать отдельно.
    /// 2026-10-27: функция убрана — поле осталось только для совместимости файла настроек, не используется.</summary>
    public bool VoiceControlUnlocked { get; set; }

    /// <summary>Платный «Языковой пакет» (2026-09-07): английский, турецкий и узбекский интерфейс.
    /// По умолчанию доступны только русский и кыргызский; активируется серийным номером в
    /// Маркетплейс → Доп. функции (см. LanguagePackGate).</summary>
    public bool LanguagePackUnlocked { get => _keyLanguagePackUnlocked || ServerAddons.IsOpenWithoutKey("language", LastDataAccountKey); set => _keyLanguagePackUnlocked = value; }
    private bool _keyLanguagePackUnlocked;

    /// <summary>Аналитика склада и редактор ценников — тоже платные доп. услуги (2026-09-04),
    /// каждая со своим независимым флагом разблокировки (см. LicenseKeys).</summary>
    public bool WarehouseAnalyticsUnlocked { get => _keyWarehouseAnalyticsUnlocked || ServerAddons.IsOpenWithoutKey("analytics", LastDataAccountKey); set => _keyWarehouseAnalyticsUnlocked = value; }
    private bool _keyWarehouseAnalyticsUnlocked;
    public bool PriceTagEditorUnlocked { get => _keyPriceTagEditorUnlocked || ServerAddons.IsOpenWithoutKey("pricetag", LastDataAccountKey); set => _keyPriceTagEditorUnlocked = value; }
    private bool _keyPriceTagEditorUnlocked;

    /// <summary>Редактор этикеток (2026-09-07) — раньше был бесплатным (см. историю в
    /// MarketplaceView.AddLabelEditorCard), по явной просьбе пользователя стал платным.</summary>
    public bool LabelEditorUnlocked { get => _keyLabelEditorUnlocked || ServerAddons.IsOpenWithoutKey("labeleditor", LastDataAccountKey); set => _keyLabelEditorUnlocked = value; }
    private bool _keyLabelEditorUnlocked;

    /// <summary>Массовая печать ценников (2026-09-04) — независимая от PriceTagEditorUnlocked
    /// доп. услуга (пользователь явно попросил разделить: активация одной не должна включать
    /// другую), хотя UI-код обеих живёт в одном месте (WarehouseWindow/BulkPriceTagPrintDialog).</summary>
    public bool BulkPriceTagUnlocked { get => _keyBulkPriceTagUnlocked || ServerAddons.IsOpenWithoutKey("bulktag", LastDataAccountKey); set => _keyBulkPriceTagUnlocked = value; }
    private bool _keyBulkPriceTagUnlocked;

    /// <summary>Голосовой замок (2026-09-05) — если голос, произнёсший команду, не совпадает с
    /// зарегистрированным (см. SpeakerVerificationService), команда не выполняется, показывается
    /// предупреждение. По умолчанию выключено (даже после регистрации голоса) — включать явно, а
    /// не молча запирать существующим пользователям голосовое управление.</summary>
    public bool VoiceLockEnabled { get; set; }

    /// <summary>Доп. услуга «Выгрузка аналитики» (2026-09-22): отчёт по продажам и складу
    /// в Excel и Word с графиками. На «Стандарт» и выше входит в тариф, на «Старт» — платная.</summary>
    public bool AnalyticsExportUnlocked { get => _keyAnalyticsExportUnlocked || ServerAddons.IsOpenWithoutKey("export", LastDataAccountKey); set => _keyAnalyticsExportUnlocked = value; }
    private bool _keyAnalyticsExportUnlocked;

    /// <summary>Доп. услуга «Телеграм-бот владельца» (2026-09-22): сводка по смене, ответы на
    /// команды (выручка, топ товаров, что заказать, должники) и напоминания о долге. На тарифе
    /// «Стандарт» и выше входит в тариф, на «Старт» — покупается в Маркетплейс → Доп. функции.</summary>
    public bool TelegramBotUnlocked { get => _keyTelegramBotUnlocked || ServerAddons.IsOpenWithoutKey("telegram", LastDataAccountKey); set => _keyTelegramBotUnlocked = value; }
    private bool _keyTelegramBotUnlocked;

    /// <summary>Доп. услуга «Расширенные итоги смены» (2026-09-22): возвраты, списания, расход,
    /// оплата долгов и скидки в окне смены, X/Z-отчёте и сводке в Telegram. На «Стандарт» и выше
    /// входит в тариф, на «Старт» — платная.</summary>
    public bool ShiftAnalyticsUnlocked { get => _keyShiftAnalyticsUnlocked || ServerAddons.IsOpenWithoutKey("shiftstats", LastDataAccountKey); set => _keyShiftAnalyticsUnlocked = value; }
    private bool _keyShiftAnalyticsUnlocked;

    /// <summary>Доп. услуга "Учёт сотрудников" (2026-09-05) — табель по кассирам (часы, смены,
    /// выручка), см. StaffTimesheetService/StaffTimesheetWindow.</summary>
    public bool StaffTimesheetUnlocked { get => _keyStaffTimesheetUnlocked || ServerAddons.IsOpenWithoutKey("timesheet", LastDataAccountKey); set => _keyStaffTimesheetUnlocked = value; }
    private bool _keyStaffTimesheetUnlocked;

    /// <summary>2026-11-13 (решение владельца: «ремонт и trade-in — как доп. услуги в маркетплейсе, чтобы желающие могли подключить»): «Ремонт и сервис» —
    /// приём техники в ремонт с квитанцией, статусами и выдачей. Отдельная подключаемая функция любой сферы (не часть «Электроники»).
    /// Включается ключом или сервером (addon «kassa-repair»); данные — локальный файл repair-orders.json (RepairOrderStore).</summary>
    public bool RepairUnlocked { get => _keyRepairUnlocked || ServerAddons.IsGranted("repair", LastDataAccountKey); set => _keyRepairUnlocked = value; }
    private bool _keyRepairUnlocked;

    /// <summary>2026-11-13: «Trade-in / скупка» — приём б/у у клиента с выплатой или зачётом в покупку (addon «kassa-trade_in»); данные — trade-in-records.json (TradeInStore).</summary>
    public bool TradeInUnlocked { get => _keyTradeInUnlocked || ServerAddons.IsGranted("trade_in", LastDataAccountKey); set => _keyTradeInUnlocked = value; }
    private bool _keyTradeInUnlocked;

    /// <summary>2026-11-19 («Смета», ТЗ 19.11): модуль «Смета» включён в Маркетплейсе (бесплатно, без ключа; в сфере «Хозтовары и стройматериалы» доступен и без этого — см. <see cref="EstimateFeature"/>).
    /// Данные смет — локальный файл estimates.json (EstimateStore).</summary>
    public bool EstimateEnabled { get; set; }

    /// <summary>2026-11-20, решение владельца: «аренда по умолчанию только в строймаге, у остальных — через Маркетплейс». Модуль «Прокат (аренда)» включён
    /// (бесплатно, без ключа); в сфере «Хозтовары и стройматериалы» доступен и без этого, а у компаний с уже имеющимся прокатом признак ставится сам — см. <see cref="RentalFeature"/>.</summary>
    public bool RentalEnabled { get; set; }

    /// <summary>2026-11-26 (просьба владельца: функция для мясных магазинов): модуль «Выход мяса при приходе» включён в Маркетплейсе (бесплатно; сервер модуль carcass_yield пока не знает — решает этот признак, см. <see cref="CarcassYieldFeature"/>).
    /// При приходе весового товара можно указать вес «с костью» и выход в % — на склад идёт вес для продажи, а себестоимость пересчитывается на килограмм в продаже.</summary>
    public bool CarcassYieldEnabled { get; set; }

    /// <summary>2026-11-28 (просьба владельца: кассир не знает PLU весового товара): модуль «PLU весовых товаров в каталоге» включён в Маркетплейсе (бесплатно; сервер модуль plu_catalog пока не знает — решает этот признак,
    /// см. <see cref="PluCatalogFeature"/>). По умолчанию ВЫКЛЮЧЕН; в user-settings.json поле необязательное (нет поля — выключено): обновление настроек клиентов не меняет.</summary>
    public bool PluCatalogEnabled { get; set; }

    /// <summary>2026-12-07 (владелец: «верни наверху сумму кассы» — функцией Маркетплейса): в шапке главного экрана кассы видна строка «Касса: N сом» (см. <see cref="HeaderCashFeature"/>).
    /// По умолчанию ВЫКЛЮЧЕНО; поле в user-settings.json необязательное (нет поля — выключено): у клиентов после обновления ничего не меняется. Своё у каждой кассы.</summary>
    public bool HeaderCashEnabled { get; set; }

    /// <summary>2026-12-18 (владелец: «Отчёт по ТМЗ» в «Отчётах» — только если установлен из Маркетплейса): функция «Отчёт по ТМЗ» установлена (бесплатно, без сервера).
    /// По умолчанию НЕ установлена; поле в user-settings.json необязательное (нет поля — не установлена): у клиентов после обновления ничего не появляется. Своё у каждого ПК.</summary>
    public bool StockTurnoverInstalled { get; set; }

    /// <summary>2026-12-20 (владелец: «модуль мяса пока пусть локально делает и пусть проверяет сама»): «Мясной отдел» установлен из Маркетплейса на этом ПК — пока сервер не знает модуль meat_counter.
    /// По умолчанию НЕ установлен (нет поля — не установлен). Когда сервер заведёт meat_counter, решает сервер, этот признак не используется.</summary>
    public bool MeatCounterInstalled { get; set; }

    /// <summary>Доп. услуга "Весы" (2026-09-21, по просьбе владельца — "весы надо добавить в
    /// доп услуги в тарифе старт") — на тарифе «Старт» отправка PLU на весы (Штрих-М/Rongta,
    /// экран Настройки → Весы) требует серийного номера, как остальные карточки в Маркетплейс →
    /// Доп. функции (см. TariffGate.CanUseScales). На тарифе «Стандарт» и выше весы бесплатны
    /// всегда — сам этот флаг там не проверяется. Для уже настроивших весы ДО этого обновления
    /// флаг проставляется в true при первой загрузке файла без него (см.
    /// LoadFromDiskAndMergeDefaults) — апдейт не должен молча отключить уже работающие весы
    /// прямо на смене.</summary>
    public bool ScalesUnlocked { get => _keyScalesUnlocked || ServerAddons.IsOpenWithoutKey("scales", LastDataAccountKey); set => _keyScalesUnlocked = value; }
    private bool _keyScalesUnlocked;

    /// <summary>2026-11-30 (задача I, решение владельца): «Весы» (отправка цен/PLU на весы) — входят в «Стандарт», на «Старте», «Мини» и «Своё» подключаются отдельно. Тем, кто уже пользовался весами
    /// (label-scales.json: адрес, автоотправка или отправленные товары), при первом запуске 1.18.0 даётся льгота: до этой даты (сегодня + 30 дней) всё работает и показывается плашка.
    /// null — ещё не решали (поля в старом user-settings.json нет); дата не позже сегодняшней — льготы нет или она кончилась (повторно не выдаётся). Поле необязательное; облаком настроек не передаётся.</summary>
    public DateTime? ScalesGraceUntil { get; set; }

    /// <summary>2026-12-13 (аудит 13.12, Н-1): отметка «снимок «как было до схемы «Старт»» уже брался на этом ПК» (дата и время). Лежит в user-settings.json (Roaming) рядом с самим снимком:
    /// если файл снимка пропал, а настройки остались, снимок заново с текущих настроек не берётся (иначе всё, что клиент включил во время пробы, стало бы «было до схемы» и бесплатным навсегда).
    /// null — снимка ещё не было (старый файл настроек или новая установка). Облаком настроек не передаётся.</summary>
    public string? StartSchemeSnapshotAt { get; set; }

    /// <summary>Последние настройки массовой печати ценников (2026-09-05, по просьбе
    /// пользователя: "зона где настраивается высота и ширина этикеток и прочее должно
    /// запоминаться") — BulkPriceTagPrintDialog заполняет свои поля этими значениями при
    /// открытии вместо жёстко заданных по умолчанию, и сохраняет их сюда при печати. Null-поля
    /// означают "ещё ни разу не печатали" — тогда используется прежнее поведение по умолчанию.</summary>
    public int? BulkPriceTagKind { get; set; }
    public double? BulkPriceTagWidthMm { get; set; }
    public double? BulkPriceTagHeightMm { get; set; }
    public bool BulkPriceTagTargetIsA4 { get; set; }
    public int? BulkPriceTagCopies { get; set; }

    /// <summary>Показывать ли на экране покупателя QR с УЖЕ ВПИСАННОЙ суммой чека вместо
    /// статического (см. DynamicPaymentQrService). 2026-11-26 (отчёт «Конкуренты», п. 1): на новой установке ВКЛЮЧЕНО — касса сама проверяет QR каждого банка
    /// (контрольная сумма его QR должна сойтись с формулой ELQR, ElqrQrBuilder.Inspect) и собирает QR с суммой только для таких; остальным показывает обычный QR.
    /// Раньше было выключено «пока не проверят другие банки». У тех, кто уже сохранил настройку (в том числе «выключено»), значение не меняется.</summary>
    public bool DynamicPaymentQrEnabled { get; set; } = true;

    /// <summary>2026-10-16, редизайн (этап 1): «слепой пересчёт» при закрытии смены (Настройки → Операции).
    /// Включено — кассир сначала вводит пересчитанные наличные и нажимает «Пересчитал», и только потом видит
    /// сумму по системе и расхождение (CloseShiftDialog). По умолчанию выключено — прежний вид.</summary>
    public bool BlindCashCount { get; set; }

    /// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 1): «слепая ревизия» (Настройки → Операции). Включено — кассир (не владелец/администратор) при ревизии склада не видит
    /// учётный остаток, разницу и деньги по расхождению, а остатки на вкладке «Склад» скрыты, пока ревизия не закончена; расхождения открываются только после PIN или бейджа
    /// старшего (RevisionBlindRules). Общая для всех касс магазина (SettingsCloudSync). По умолчанию выключено — прежний вид.</summary>
    public bool RevisionBlind { get; set; }

    /// <summary>2026-10-17, ревью этапа 1: первый слепой пересчёт, после которого окно закрытия смены
    /// закрыли отменой («ввёл любое число → увидел ожидаемое → отмена → ввёл показанное»). Формат
    /// "дата-время ISO|введено|по системе" (инвариантная культура); очищается после закрытия смены.</summary>
    public string? BlindCountFirstAttempt { get; set; }

    /// <summary>2026-10-17, редизайн (этап 4, «Контроль удалений»): спрашивать причину, когда из чека убирают
    /// строку на сумму от <see cref="CartRemovalReasonThreshold"/> (Настройки → Операции). По умолчанию выключено —
    /// кассир удаляет как раньше; журнал «Удалено из чека» пишется всегда (CartRemovalLogStore).</summary>
    public bool AskCartRemovalReason { get; set; }

    /// <summary>2026-10-17, этап 4: порог суммы строки (сом) для вопроса о причине удаления.</summary>
    public double CartRemovalReasonThreshold { get; set; } = 1000;

    /// <summary>2026-12-05 (просьба владельца): в окнах кода доступа и PIN владельца при удалении из чека можно отсканировать бейдж администратора или владельца
    /// (<see cref="RemovalBadgeApproval"/>). По умолчанию выключено — обновление ничего не меняет. Общее для магазина (SettingsCloudSync).</summary>
    public bool RemovalBadgeApproval { get; set; }

    /// <summary>2026-12-05: реестр «QR для подтверждения удалений» администраторов и владельца (только хэши, формат <see cref="CashierBadgeRegistry"/>);
    /// войти в кассу по ним нельзя. Общее для магазина; null — не выпускали.</summary>
    public string? RemovalApprovalBadgesJson { get; set; }

    /// <summary>Телеграм-бот владельца: вечерняя сводка по смене приходит ему в телефон.
    /// Токен в памяти лежит открытым, а НА ДИСК пишется через DPAPI (см. SaveToDisk) — файл
    /// настроек читает любой, у кого доступ к этому компьютеру, а токен позволяет писать
    /// сообщения от имени бота магазина.</summary>
    public string? TelegramBotToken { get; set; }

    /// <summary>Кому слать. Определяется один раз: владелец пишет боту «/start», касса читает
    /// chat_id через getUpdates.</summary>
    public string? TelegramChatId { get; set; }

    /// <summary>Имя получателя — только чтобы владелец видел в настройках, что подключился
    /// именно его чат, а не чужой.</summary>
    public string? TelegramChatTitle { get; set; }

    // 2026-10-24 (ТЗ «Склад…», пакет Г1): «Группа заказов» — отдельный получатель заказов из бота. Подключается командой /group <код>
    // от подтверждённого владельца (TelegramBotOwner.TryHandleGroup). Сводки смены, отчёты, долги в группу заказов не идут никогда.
    /// <summary>Чат группы заказов; пусто — группа не подключена.</summary>
    public string? TelegramOrdersChatId { get; set; }

    /// <summary>Название группы заказов — для статуса в окне бота.</summary>
    public string? TelegramOrdersChatTitle { get; set; }

    /// <summary>Кому слать заказы: "owner" (по умолчанию — как раньше, только чат владельца), "group" или "both" (группа и личка владельца).</summary>
    public string TelegramOrdersTarget { get; set; } = "owner";

    /// <summary>Показывать ли в группе сумму заказа и телефон покупателя. По умолчанию выключено: группу читают сотрудники.</summary>
    public bool TelegramOrdersShowAmount { get; set; }

    /// <summary>Когда группа подключена (UTC) — для строки статуса.</summary>
    public DateTime? TelegramOrdersBoundAtUtc { get; set; }

    /// <summary>Бота удалили из группы заказов (my_chat_member) — окно показывает «Бот удалён из группы».</summary>
    public bool TelegramOrdersBotRemoved { get; set; }

    /// <summary>Отправлять ли сводку при закрытии смены. Выключено по умолчанию: выручка
    /// магазина уходит во внешний сервис, это должно быть осознанным решением владельца.</summary>
    public bool TelegramShiftSummaryEnabled { get; set; }

    /// <summary>Отвечает ли бот на команды владельца (/segodnya, /dolgi, /zakaz и т.п.).
    /// Включено по умолчанию: бот без ответов — это только вечерняя сводка, ради которой
    /// отдельную настройку заводить незачем. Опрос идёт, лишь пока касса включена.</summary>
    public bool TelegramCommandsEnabled { get; set; } = true;

    /// <summary>2026-10-03, клиент: «при оплате долга предоплата куда падает? Надо добавить выбор, как он даёт
    /// предоплату; функцию можно включать и выключать в настройках». Включено — в окне оплаты «В долг» у
    /// «Получено сейчас» выбор «Наличные / Безнал». Выключено (по умолчанию) — как раньше, наличными.</summary>
    public bool DebtPrepaymentChooseMethod { get; set; }

    /// <summary>2026-11-21, владелец: «если товара нет на складе, сделай так, чтобы кассир мог продавать в минус». Включено (по умолчанию) — касса не блокирует продажу товара
    /// без остатка / сверх остатка, не задаёт вопросов, лишь мягко отмечает «остаток будет в минусе»; чек уходит на сервер с allow_negative_stock. Выключено — как раньше
    /// (окно «Нет в наличии» с пополнением склада, лимит «+» в строке чека, блок оплаты). Общее для магазина (SettingsCloudSync, CompanyKeys). См. <see cref="NegativeStockPolicy"/>.</summary>
    // 2026-12-25, владелец: «убери по умолчанию продажу в минус … при следующем обновлении кому нужно включат сами». С 1.18.15 по умолчанию ВЫКЛЮЧЕНО.
    // Чтобы прежнее сохранённое «включено» (у всех было по умолчанию) не вернулось из файла и облака, значение хранится под новым ключом SellIntoMinus;
    // старый ключ SellWithoutStock больше не читается и не синхронизируется (его читают только кассы до обновления). Имя свойства в коде — прежнее.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SellWithoutStock { get => SellIntoMinus; set => SellIntoMinus = value; }

    /// <summary>2026-12-25: хранимое значение «Продавать товар без остатка (в минус)» (файл и облако, CompanyKeys). По умолчанию выключено. См. <see cref="SellWithoutStock"/>.</summary>
    public bool SellIntoMinus { get; set; }

    /// <summary>2026-10-30, владелец: «Нур Советник: в настройках тумблеры его возможностей». JSON «id → true/false» — только
    /// отличия от значений по умолчанию (все возможности включены, null = ничего не менялось). Общее для магазина: меняет владелец
    /// или администратор, на все кассы идёт через SettingsCloudSync (CompanyKeys). См. AdvisorCapabilities.</summary>
    public string? AdvisorCapabilitiesJson { get; set; }

    /// <summary>2026-11-27: реестр QR-бейджей кассиров (вход по QR) — JSON с хэшами кодов, без секретов (см. CashierBadgeRegistry).
    /// Выпускает и отзывает владелец («Сотрудники» → «QR для входа»), на все кассы идёт через SettingsCloudSync (CompanyKeys). null — бейджей не выпускали.</summary>
    public string? CashierBadgesJson { get; set; }

    /// <summary>2026-11-12 (ХМ15, ТЗ хозмаг): общие настройки сфер магазина — JSON-объект «раздел → значение» (hardware: размер, скан коробки…), ≤ 16 КБ.
    /// Общее для магазина, идёт через SettingsCloudSync (CompanyKeys); null — ничего не менялось. Разбор и запись — <see cref="SphereSettings"/>.</summary>
    public string? SphereSettingsJson { get; set; }

    /// <summary>2026-11-12 (ХМ15 / ХМ8): отметки клиентов «Покупает по оптовой цене (прораб)» — JSON-массив id, ≤ 16 КБ; null — отметок нет. См. <see cref="ClientPriceGroups"/>.</summary>
    public string? ClientPriceGroupsJson { get; set; }

    /// <summary>2026-12-10: реестр скидочных купонов (хэши кодов, без самих кодов) — JSON, ≤ 64 КБ. Выдают и блокируют владелец и администратор, на все кассы идёт через SettingsCloudSync
    /// (CompanyKeys). null — купонов не выдавали. Разбор и запись — <see cref="CouponRegistry"/>.</summary>
    public string? CouponsJson { get; set; }

    /// <summary>2026-12-10: пороги статусов клиентов по посещаемости (любитель / постоянник / VIP) и ручные отметки — JSON, ≤ 16 КБ. Общее для магазина (CompanyKeys).
    /// См. <see cref="ClientVisitStatus"/>.</summary>
    public string? ClientVisitStatusJson { get; set; }

    /// <summary>2026-11-21 («Редактор ценников»): сохранённые шаблоны ценников/этикеток («Мои шаблоны») — JSON-массив, ≤ 256 КБ; null — нет. Общее для магазина (SettingsCloudSync, CompanyKeys); разбор — <see cref="LabelDesignLibrary"/>.</summary>
    public string? LabelDesignsJson { get; set; }

    /// <summary>2026-11-27 («Быстрая печать» ценников как в Умаге): вид «Этикетка/Ценник» и настройки каждого (рамка, цена, штрихкод, доп. штрихкод, магазин, шрифт, размер, мм) — JSON ≤ 8 КБ; null — по умолчанию.
    /// Общее для магазина (SettingsCloudSync, CompanyKeys); разбор — <see cref="QuickLabelSettings"/>.</summary>
    public string? QuickLabelsJson { get; set; }

    /// <summary>2026-11-21 («Редактор чека»): шаблон печатного чека — блоки, порядок, выравнивание, свой текст шапки/подвала — JSON ≤ 16 КБ; null — стандартный чек. Общее для магазина (SettingsCloudSync, CompanyKeys); разбор — <see cref="ReceiptTemplate"/>.</summary>
    public string? ReceiptTemplateJson { get; set; }

    /// <summary>2026-11-21 (просьба владельца): отметки «Без заводского штрихкода» (хлеб, выпечка…) — JSON-массив id товаров, ≤ 256 КБ; null — отметок нет. Общее для магазина
    /// (SettingsCloudSync, CompanyKeys; серверное поле — позже), локально — кэш. Разбор и запись — <see cref="NoFactoryBarcodes"/>.</summary>
    public string? NoFactoryBarcodeIdsJson { get; set; }

    /// <summary>2026-12-25 (модуль «Касса Плюс»): запреты продажи — товары/категории 18+ и «не продаётся с … до …», JSON ≤ 64 КБ; null — правил нет. Общее для магазина
    /// (SettingsCloudSync, CompanyKeys), правит владелец; разбор и запись — <see cref="SaleRestrictions"/>.</summary>
    public string? SaleRestrictionsJson { get; set; }

    /// <summary>2026-10-30, редактор накладных закупок: окно правки проведённой накладной — "24" (по умолчанию) / "48" / "always". Общее для магазина:
    /// меняет владелец (Настройки → Операции), на все кассы идёт через SettingsCloudSync (CompanyKeys). null — ничего не меняли (24 ч). См. ReceiptEditPolicy.</summary>
    public string? PurchaseEditWindow { get; set; }

    /// <summary>2026-11-08 (запрос владельца «авто отметка в настройках»): автоотметка сотрудника в табеле — "off" (по умолчанию, null = выкл), "shift" (при открытии смены кассиром),
    /// "login" (при входе в кассу). Общее правило магазина (SettingsCloudSync, CompanyKeys). Ручная отметка владельца приоритетнее. См. StaffAutoMark.</summary>
    public string? StaffAutoMarkMode { get; set; }

    /// <summary>2026-11-08 (решение владельца «рабочее время сотрудника»): выход из аккаунта при бездействии, минут — только у кассиров с включённым
    /// ограничением рабочего времени (EmployeeAccessCode.WorkLimitEnabled). null — не меняли (60 минут), 0 — не выходить. Общее правило магазина
    /// (SettingsCloudSync, CompanyKeys); меняет владелец в «Настройки → Сотрудники». См. WorkSchedule.IdleLogoutMinutes.</summary>
    public int? IdleLogoutMinutes { get; set; }

    /// <summary>2026-11-28 (решение владельца: «в продуктовом закрытие по времени 23:59 по компьютеру, должна закрываться сама, если не закрыта»): автозакрытие открытой смены в 23:59
    /// по часам ПК (предупреждение с 23:57), только если в смене было движение. null — не меняли: ВКЛ в сфере «Продуктовый», в остальных сферах правило не действует вовсе
    /// (переключатель в Настройках → Операции виден только в «Продуктовом»). Поле необязательное — у существующих настроек его нет, обновление их не меняет. См. MidnightShiftRule.</summary>
    public bool? ShiftAutoCloseMidnight { get; set; }

    /// <summary>2026-10-04, клиент: «тумблер, который переключает скидку с процента на сом, сделать
    /// запоминающим — последняя нажатая кнопка остаётся». Окно скидки (на чек и на товар) без уже
    /// заданной скидки открывается в последнем выбранном режиме. Запоминается только режим, не сумма.</summary>
    public bool DiscountModePercent { get; set; } = true;

    /// <summary>Имя бота без «@» — нужно, чтобы построить персональную ссылку для покупателя
    /// (t.me/ИмяБота?start=idКлиента). Заполняется автоматически при определении получателя.</summary>
    public string? TelegramBotUsername { get; set; }

    /// <summary>Телефон владельца — подставляется в рассылки клиентам как обратный контакт
    /// («по вопросам: +996 ...»). Сам по себе он НЕ даёт кассе отправлять SMS, см.
    /// комментарий в TelegramBotService и разговор с владельцем 2026-09-22.</summary>
    public string? OwnerPhone { get; set; }

    /// <summary>2026-09-30, «добавь ИИ, чтобы бот отвечал и общался»: бесплатный ключ Google Gemini
    /// (aistudio.google.com). Есть ключ — на вопросы, которые не узнал помощник бота, отвечает
    /// нейросеть по сводке магазина. Как и токен бота, на диск пишется только через DPAPI.</summary>
    public string? TelegramAiKey { get; set; }

    /// <summary>2026-10-26, владелец: «добавь возможность добавить API Gemini из нескольких Google-аккаунтов». Дополнительные ключи
    /// Gemini и метка/флаг основного — строка JSON (формат в GeminiKeyPool). Основной ключ остаётся в <see cref="TelegramAiKey"/> —
    /// его читают мобилка, бот на сервере и старые кассы. Как и ключ, на диск — только через DPAPI, в облако — в «secrets».</summary>
    public string? TelegramAiKeysExtra { get; set; }

    /// <summary>2026-10-05, владелец: «найди бесплатную модель, которая ищет в интернете», «настрой несколько моделей».
    /// Бесплатные ключи запасных моделей (AiProviders): Groq — поиск в интернете (gpt-oss + browser_search) и запасные
    /// ответы; OpenRouter — бесплатные модели, когда у Gemini кончился лимит. На диск — только через DPAPI.</summary>
    public string? GroqApiKey { get; set; }

    public string? OpenRouterApiKey { get; set; }

    /// <summary>Обмен продажами между кассами и программой владельца, когда нет интернета:
    /// по локальной сети (нужен одинаковый код магазина) или внутри одного компьютера.
    /// Включено по умолчанию — внутри одного ПК работает без настроек.</summary>
    public bool LanSyncEnabled { get; set; } = true;

    /// <summary>Код магазина: одинаковый на всех кассах одной точки. Пустой — обмен только
    /// внутри этого компьютера (в сеть касса не слушает).</summary>
    public string? LanShopCode { get; set; }

    /// <summary>Постоянный номер этого рабочего места в обмене (создаётся один раз).</summary>
    public string? LanDeviceId { get; set; }

    /// <summary>Как касса общается с весами Штрих-М: false — через сервер NurCRM (как было
    /// всегда), true — напрямую по витой паре из самой кассы (ShtrikhPrintLanScaleService).
    /// По умолчанию false: серверный путь рабочий и проверенный, прямой — написан по
    /// спецификации, но на живых весах не испытан.</summary>
    public bool ShtrikhDirectLan { get; set; }

    /// <summary>UDP-порт весов. В протоколе не указан — берётся из системного меню весов.
    /// 1111 подтверждён на живых весах (2026-09-22).</summary>
    public int ScaleLanPort { get; set; } = 1111;

    /// <summary>Пароль администратора весов — 4 цифры. 0030 подтверждён на живых весах
    /// (2026-09-22); «0000» весы не принимают.</summary>
    public string ScaleLanPassword { get; set; } = "0030";

    public Dictionary<string, string> BankQrPaths { get; set; } = new();
    public Dictionary<string, string> BankLogoPaths { get; set; } = new();

    /// <summary>Banks the cashier added themselves via Настройки → Операции → "Добавить банк",
    /// beyond the app's built-in default list (Элкарт/MBank/ФинкаБанк) — see OperationsSettingsView.</summary>
    public List<string> CustomBankNames { get; set; } = new();

    /// <summary>Какие банки показывать кассиру при безналичной оплате. Отмечаются в
    /// «Настройки → Операции». Пустой список означает «владелец ещё не выбирал» — тогда
    /// берётся KyrgyzBanks.DefaultVisible, то есть те же три банка, что были до обновления.</summary>
    public List<string> VisibleBankNames { get; set; } = new();

    public List<EmployeeAccessCode> EmployeeAccessCodes { get; set; } = new();

    /// <summary>2026-10-18, повторное ревью: версия списка сотрудников с кодами (время последней правки, мс UTC) —
    /// облачный список новее локального применяется целиком (удалённые на другой кассе не «воскресают»).</summary>
    public long EmployeeAccessCodesVersion { get; set; }

    /// <summary>2026-10-18, 5-й круг: компания, для которой получен список сотрудников с кодами (вход в другой магазин
    /// на этом ПК не должен ни проверять, ни отправлять чужой список). Пусто — касса до обновления.</summary>
    public string? EmployeeAccessCodesCompanyId { get; set; }

    /// <summary>2026-10-18, владелец: общие настройки «Оплата долга» (способы в кассе и у владельца, код сотрудника) —
    /// последние полученные с сервера (api/main/app-settings/nurmarket-kassa/, см. DebtPaymentSettings). null — ещё не
    /// получены: действуют значения по умолчанию (касса — наличные и безнал (с 2026-11-26; раньше только наличные), владелец — всё, код не нужен).</summary>
    public DebtPaymentOptions? DebtPaymentOptions { get; set; }

    /// <summary>2026-10-18: компания, для которой получены <see cref="DebtPaymentOptions"/> (у другой компании на этом ПК не действуют).</summary>
    public string? DebtPaymentOptionsCompanyId { get; set; }

    /// <summary>2026-11-26: последний способ, выбранный кассиром в окне оплаты долга ("cash" / "transfer"); null — не выбирал (наличные).</summary>
    public string? LastDebtPaymentMethod { get; set; }

    /// <summary>Бонусная программа (AI-фичи 2026-09-04) — баланс хранится ЛОКАЛЬНО на этой кассе
    /// (см. ClientLoyaltyStore), т.к. в API клиентов NurCRM пока нет поля для баллов. По умолчанию
    /// выключено — новая функция, меняющая сумму к оплате, не должна включаться сама собой.</summary>
    public bool LoyaltyEnabled { get => _keyLoyaltyEnabled || ServerAddons.IsGranted("loyalty", LastDataAccountKey) || ServerAddons.LoyaltyByPlan(LoyaltyOnByPlan); set => _keyLoyaltyEnabled = value; }
    private bool _keyLoyaltyEnabled;

    // 2026-12-03 (решение владельца: «в тарифе Стандарт открыть всё»): баллы меняют сумму к оплате, поэтому сами не включаются — на «Стандарте» их включают
    // кнопкой в Маркетплейсе без ключа. Отдельный признак, а не ключ: на другом тарифе он не действует. Поле в user-settings.json необязательное (нет — выключено).
    public bool LoyaltyOnByPlan { get; set; }

    /// <summary>Блок «Быстрые товары» (избранное) в пустом чеке «Классики». Владелец попросил
    /// возможность его отключить (2026-09-28); по умолчанию включён, как было.</summary>
    public bool ShowQuickProducts { get; set; } = true;

    /// <summary>Переключатель «Быстрые товары» применяется сразу, без «Сохранить» —
    /// чек подписан и прячет/показывает блок (2026-09-28).</summary>
    public static event Action? ShowQuickProductsChanged;

    public static void SetShowQuickProducts(bool show)
    {
        if (Instance.ShowQuickProducts == show)
            return;
        Instance.ShowQuickProducts = show;
        Instance.SaveToDisk();
        ShowQuickProductsChanged?.Invoke();
    }

    /// <summary>2026-10-01, «Умная допродажа»: подсказка «С этим часто берут» над итогом чека.
    /// По умолчанию выключена — новая функция не должна появиться у кассира сама после обновления;
    /// включается в «Настройки → Экран» и применяется сразу.</summary>
    public bool UpsellEnabled { get; set; }

    public static event Action? UpsellEnabledChanged;

    public static void SetUpsellEnabled(bool enabled)
    {
        if (Instance.UpsellEnabled == enabled)
            return;
        Instance.UpsellEnabled = enabled;
        Instance.SaveToDisk();
        UpsellEnabledChanged?.Invoke();
    }

    /// <summary>Процент от финальной суммы чека, начисляемый клиенту бонусами при включённой
    /// программе лояльности.</summary>
    public double LoyaltyEarnPercent { get; set; } = 5;

    /// <summary>2026-09-28, BE-11: продажа одним запросом POST api/main/pos/checkout/ с
    /// Idempotency-Key (вместо sales/start → позиции → скидка → checkout). Выключатель на случай,
    /// если новый адрес NurCRM поведёт себя не так: false — всегда старый путь. Проверено вживую
    /// на тестовом аккаунте, поэтому по умолчанию включено.</summary>
    public bool QuickCheckoutEnabled { get; set; } = true;

    /// <summary>2026-11-01 (чеки старше 7 суток по PIN владельца): кнопка «Провести по PIN владельца» в «Нестандартных чеках». По умолчанию ВЫКЛЮЧЕНА, пока Умар
    /// не подтвердил ответ POST users/auth/pin/verify/ (в каком поле токен) и поле accept_late (см. SyncService.LateAccept.cs). Включается вручную в user-settings.json: "AcceptLateEnabled": true.</summary>
    public bool AcceptLateEnabled { get; set; }

    public Dictionary<string, string> PosHotkeys { get; set; } = new();

    // 2026-12-04 (отзывы клиентов): облегчённый вид «Простая касса»; null — не включали, обычная касса не меняется.
    public SimpleKassaSettings? SimpleKassa { get; set; }

    public bool Autostart { get; set; }
    public bool AutoShowTouchKeyboard { get; set; } = true;

    /// <summary>2026-12-03 (владелец: «клавиатуру можно»): вместо клавиатуры Windows — своя лёгкая экранная клавиатура программы (OwnKeyboard). По умолчанию выключено.</summary>
    public bool OwnScreenKeyboard { get; set; }

    /// <summary>2026-12-03 (задача владельца: упростить окно «Весы»): раскрыта ли часть «Дополнительно» (номера PLU, кнопки весов, штрих-код этикетки, файл). По умолчанию свёрнута.</summary>
    public bool ScalesAdvancedOpen { get; set; }
    public CatalogViewMode CatalogViewMode { get; set; } = CatalogViewMode.Cards;
    /// <summary>Показывать ли загруженные фото товаров в плитках каталога кассира.</summary>
    public bool ShowCatalogPhotos { get; set; } = true;

    /// <summary>2026-11-21 (просьба владельца): в каталоге кассы сначала стоят товары без заводского штрихкода (хлеб и т. п.), потом остальные.
    /// Только обычный просмотр — результат поиска идёт по совпадению. По умолчанию включено; переключатель применяется сразу, без «Сохранить».</summary>
    public bool CatalogNoBarcodeFirst { get; set; } = true;

    /// <summary>2026-11-22 (просьба владельца: «в штрих-кодах добавь отображение товаров списком»): «Склад → Ценники и штрихкоды → Печать» показывает товары списком строк (true)
    /// или плитками-карточками (false, по умолчанию — как раньше). Выбор запоминается; применяется сразу, без «Сохранить».</summary>
    public bool BarcodePrintListView { get; set; }

    public static event Action? CatalogNoBarcodeFirstChanged;

    public static void SetCatalogNoBarcodeFirst(bool on)
    {
        if (Instance.CatalogNoBarcodeFirst == on)
            return;
        Instance.CatalogNoBarcodeFirst = on;
        Instance.SaveToDisk();
        CatalogNoBarcodeFirstChanged?.Invoke();
    }

    /// <summary>2026-11-27 (просьба владельца «добавь линии, разделение по категориям»): плитки и список каталога кассы идут группами по категориям — над группой
    /// тонкая линия и заголовок «Категория · N». По умолчанию включено; действует только если в каталоге есть хотя бы две категории (см. CatalogCategoryGrouping),
    /// при поиске по тексту — выключено (порядок по совпадению). Переключатель применяется сразу, без «Сохранить».</summary>
    public bool CatalogGroupByCategory { get; set; } = true;

    public static event Action? CatalogGroupByCategoryChanged;

    public static void SetCatalogGroupByCategory(bool on)
    {
        if (Instance.CatalogGroupByCategory == on)
            return;
        Instance.CatalogGroupByCategory = on;
        Instance.SaveToDisk();
        CatalogGroupByCategoryChanged?.Invoke();
    }
    /// <summary>2026-11-06: адрес страницы Маркетплейса на сайте (кнопка «Открыть Маркетплейс на сайте»). Пусто — адрес по умолчанию (<see cref="MarketplaceWebLink.DefaultUrl"/>).
    /// Только https; токен и пароль в адрес не передаются — вход на сайте делает сам клиент.</summary>
    public string MarketplaceWebUrl { get; set; } = MarketplaceWebLink.DefaultUrl;
    /// <summary>2026-11-06: «Устанавливать купленные темы автоматически» — темы, купленные на сайте, сами скачиваются в программу после проверки покупок. По умолчанию включено.</summary>
    public bool AutoInstallPurchasedThemes { get; set; } = true;
    /// <summary>2026-12-16 (аудит 16.12, п. 2.2а): «Обновлять автоматически» — новая версия тихо скачивается в фоне и ставится при выходе из кассы или по вопросу после закрытия смены. По умолчанию ВКЛ
    /// (в старых настройках без поля тоже включено); настройка этого ПК, при смене компании не сбрасывается.</summary>
    public bool AutoUpdateEnabled { get; set; } = true;
    /// <summary>Язык интерфейса (пока только экран кассира).</summary>
    public AppLanguage Language { get; set; } = AppLanguage.Russian;
    /// <summary>2026-11-05 (жалоба «ИИ сам уходит на узбекский/турецкий»; просьба владельца «кыргызча жооп бер»): язык, на котором говорит и пишет ИИ-советник.
    /// null — как язык интерфейса. Меняется ТОЛЬКО явной командой пользователя («отвечай по-кыргызски», «русча жооп бер»); не путать с <see cref="Language"/>.</summary>
    public AppLanguage? AiLanguageOverride { get; set; }
    /// <summary>Касса, выбранная вручную в настройках — перекрывает автовыбор первой
    /// активной кассы, если автовыбор берёт не ту (напр. с другого филиала).</summary>
    public string? PreferredCashboxId { get; set; }
    public string? PreferredCashboxName { get; set; }
    public bool SingleClickToCart { get; set; }
    public bool ResetManualAddQtyAfterAdd { get; set; } = true;
    /// <summary>Версия, для которой кассир уже видел окно "Что нового" после обновления.</summary>
    public string LastSeenAppVersion { get; set; } = "";
    /// <summary>2026-09-09: время последнего успешного онлайн-обращения к API (UTC, ISO 8601) —
    /// обновляется в NurMarketApiClient.SendOnceAsync при КАЖДОМ успешном ответе сервера, не
    /// только при логине. Основа для 60-часового потолка офлайн-работы обычного (не автономного)
    /// режима — см. OfflineGraceGuardService/OnlineOfflineAuthenticationService.</summary>
    public string? LastOnlineContactAtUtc { get; set; }
    /// <summary>2026-09-09: автономный (офлайн, без NurCRM) режим активирован на этом ПК —
    /// ключ активации был один раз успешно проверен онлайн (см. GithubLicenseRegistryClient).
    /// Дальше касса в этом режиме не обращается в интернет вообще.</summary>
    public bool AutonomousModeActivated { get; set; }
    /// <summary>Ключ, которым была выполнена активация — хранится только для показа владельцу
    /// (например, в диагностике), повторно на сервер не отправляется.</summary>
    public string? AutonomousModeActivationKey { get; set; }
    /// <summary>2026-09-10: последний успешный вход на этом ПК был локальным (LoginLocal) — при
    /// следующем запуске кассы автономная сессия продолжается автоматически, без повторного
    /// прохождения экрана логина (см. IAutonomousAuthService.TryAutoResume). Снимается при выходе
    /// из кассы и при успешном входе через обычный NurCRM-логин.</summary>
    public bool AutonomousAutoResume { get; set; }
    /// <summary>2026-09-13, по просьбе владельца ("с онлайна на офлайн переходил с базой") —
    /// одноразовый флаг: следующий LoginLocal НЕ должен чистить локальный каталог, потому что
    /// он был явно подготовлен (полная синхронизация с сервера) специально для переноса из
    /// текущего онлайн-аккаунта. Взводится MigrateToOfflineDialog перед выходом из NurCRM-сессии
    /// и сбрасывается самим LoginLocal сразу после использования — не переживает обычный вход.</summary>
    public bool PreserveCatalogOnNextAutonomousLogin { get; set; }
    /// <summary>Раскладка весового штрих-кода компании: "plu" или "code" (см. WeightBarcodeParser).</summary>
    public string ScaleBarcodeLayout { get; set; } = "plu";
    /// <summary>Режим значения весового штрих-кода: "auto"/"weight"/"amount".</summary>
    public string ScaleBarcodeMode { get; set; } = "auto";

    /// <summary>Префиксы весового штрихкода через запятую, где записана сумма (см.
    /// WeightBarcodeParser.AmountPrefixes), например «21» для TM-30F с форматом FFWWWWWEEEEEC. 2026-09-28.</summary>
    public string ScaleAmountPrefixes { get; set; } = "";

    /// <summary>2026-09-28: префиксы, про которые кассир уже ответил «в штрихкоде ВЕС» — чтобы касса
    /// больше не спрашивала при скане (см. BasketPanelViewModel.ConfirmWeightBarcodeKindAsync).</summary>
    public string ScaleWeightPrefixes { get; set; } = "";
    /// <summary>2026-09-14: единица суммы в весовом штрих-коде для mode="amount" (или "auto" с
    /// суммовым префиксом) — "tiyin" (значение ÷100) или "som" (значение как есть). Раньше не
    /// запрашивалась и не хранилась вовсе — касса всегда считала как "tiyin", хотя NurCRM
    /// поддерживает и "som" (см. WeightBarcodeParser).</summary>
    public string ScaleBarcodeAmountUnit { get; set; } = "tiyin";

    /// <summary>2026-11-05: ЛОКАЛЬНАЯ единица суммы этикетки на этой кассе — «tiyin» или «som»; null = брать серверную
    /// (<see cref="ScaleBarcodeAmountUnit"/>). Важнее серверной, синхронизация с сайтом её не затирает (хотфикс: у клиента на сервере
    /// стояло «som», а весы Штрих-М печатают сумму в тыйынах — сумма читалась в 100 раз больше).</summary>
    public string? ScaleBarcodeAmountUnitLocal { get; set; }

    /// <summary>2026-11-05: предел суммы на весовой этикетке, сом (выше — «сумма выглядит нереально»). По умолчанию 20 000.</summary>
    public double ScaleMaxLabelAmountSom { get; set; } = 20000;

    /// <summary>2026-11-11, решение владельца «правила префиксов — синхронизацию через облако, быструю»: все правила разбора весовой этикетки
    /// одной строкой JSON для общих настроек компании (SettingsCloudSync.CompanyKeys). Вычисляемое: на диск не пишется (поля выше пишутся сами),
    /// сеттер проверяет значение и применяет только целое и допустимое (см. <see cref="ScaleBarcodeRulesSync"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ScaleBarcodeRulesShared
    {
        get => ScaleBarcodeRulesSync.Build(this);
        set => ScaleBarcodeRulesSync.TryApply(this, value);
    }

    /// <summary>2026-11-05: единица суммы, которой касса реально пользуется: локальная ?? серверная.</summary>
    public string EffectiveScaleAmountUnit =>
        NurMarketKassa.Core.Application.WeightBarcodeParser.ResolveAmountUnit(ScaleBarcodeAmountUnitLocal, ScaleBarcodeAmountUnit);

    /// <summary>2026-11-05: задаёт локальную единицу суммы («tiyin» / «som»; null — вернуться к серверной), сохраняет настройки
    /// и сразу применяет к разбору этикеток (без перезапуска).</summary>
    public void SetLocalScaleAmountUnit(string? unit)
    {
        var t = (unit ?? "").Trim().ToLowerInvariant();
        ScaleBarcodeAmountUnitLocal = t is NurMarketKassa.Core.Application.WeightBarcodeParser.UnitSom or NurMarketKassa.Core.Application.WeightBarcodeParser.UnitTiyin ? t : null;
        SaveToDisk();
        NurMarketKassa.Core.Application.WeightBarcodeParser.AmountUnit = EffectiveScaleAmountUnit;
    }

    public bool ToolsPanelExpanded { get; set; }
    /// <summary>Абсолютный путь к пользовательским обоям.</summary>
    public string BackgroundImagePath { get; set; } = "";
    /// <summary>"Плотность стекла" — альфа-канал белой/тёмной подложки поверх обоев (0.05–0.8),
    /// НЕ прозрачность самих обоев (см. UI-заголовок в SettingsView.axaml).</summary>
    public double BackgroundOpacity { get; set; } = 0.15;
    /// <summary>Размытие фоновых обоев в процентах (0–100) — 0 отключает blur полностью.</summary>
    public double BackgroundBlurPercent { get; set; } = 40;
    /// <summary>Показывать ли обои (с размытием/плотностью стекла выше) на основном экране
    /// кассира (MainWindow), а не только в самих Настройках — см.
    /// MainWindow.RefreshBackgroundWallpaper.</summary>
    public bool ApplyBackgroundToCashierScreen { get; set; }
    public string LastLoginEmail { get; set; } = "";
    public string LastLoginPassword { get; set; } = "";
    /// <summary>Ключ владельца локального каталога (email|userId) для изоляции при смене аккаунта.</summary>
    public string LastCatalogUserKey { get; set; } = "";
    /// <summary>Чьи локальные данные сейчас лежат в рабочих папках (см. AccountDataIsolation):
    /// «c:{id компании}» либо «u:{id пользователя}» для автономного входа.</summary>
    public string LastDataAccountKey { get; set; } = "";
    public string? PostgreSqlConnectionStringEncrypted { get; set; }
    public string? LastFilterCategory { get; set; }
    public string? LastFilterBrand { get; set; }
    public DateTime? LastFilterDateFrom { get; set; }
    public DateTime? LastFilterDateTo { get; set; }
    public string? LastFilterClient { get; set; }
    public string? LastFilterStatus { get; set; }
    public string? LastFilterHotkeyGroup { get; set; }
    public bool LastFilterOnlyWeight { get; set; }
    public bool LastFilterOnlyPiece { get; set; }
    public bool LastFilterOnlyInStock { get; set; }
    public bool LastFilterOnlyFavorite { get; set; }
    /// <summary>Программа владельца: левое меню свёрнуто до иконок (бургер-кнопка).</summary>
    public bool OwnerSidebarCollapsed { get; set; }
    /// <summary>2026-10-06, владелец: «займись редизайном и удобством админки». Свёрнутые группы меню программы
    /// владельца — ключи через запятую (products, sales, reports…).</summary>
    public string? OwnerNavCollapsedGroups { get; set; }
    /// <summary>2026-12-04 (1.18.2, задача 3): «Избранное» и «Недавние» разделы программы владельца — ключи пунктов меню через запятую.
    /// null — ничего не отмечено (меню выглядит как раньше, пока не открыть «Избранное и недавние»).</summary>
    public string? OwnerNavFavorites { get; set; }
    public string? OwnerNavRecent { get; set; }
    /// <summary>2026-12-04 (1.18.2, задача 4): короткая форма нового товара — основные поля, остальное под «Дополнительно». null — как раньше, полная форма.</summary>
    public bool? ShortNewProductForm { get; set; }
    /// <summary>2026-10-18, владелец: вид меню программы владельца — "new" (тёмная колонка групп и колонка пунктов, по умолчанию),
    /// "burger" (меню спрятано, кнопка ☰ открывает его поверх раздела) или "old" (как до редизайна). Личная настройка.</summary>
    public string? OwnerMenuStyle { get; set; }
    /// <summary>2026-12-19: состав меню программы владельца — "basic" («Основное»: 12 главных пунктов + группа «Ещё») или "full" («Всё меню»); null — ещё не решено (OwnerMenuMode.IsBasic выберет по умолчанию и запишет). Личная настройка этого ПК.</summary>
    public string? OwnerMenuMode { get; set; }
    /// <summary>2026-10-19, владелец: «так же и в кассе сделай старое/новое для выбора» — вид меню ☰ кассы: null/"old" — как
    /// в выпуске 1.17.58 (по умолчанию, у кассиров ничего не меняется), "new" — по макету KassaMenus (две колонки групп,
    /// все пункты сразу). Личная настройка.</summary>
    public string? KassaMenuStyle { get; set; }
    /// <summary>2026-10-22 (меню, сворачиваемые разделы), владелец: «в кассе разделы сделай сворачиваемыми» — свёрнутые группы нового
    /// вида меню ☰ кассы, ключи через запятую (sales, money, goods, work, reports, screen, system). null — все раскрыты. Только этот ПК:
    /// в облако не уходит (нет в списках SettingsCloudSync).</summary>
    public string? KassaMenuCollapsedGroups { get; set; }
    /// <summary>2026-10-19, владелец: «Выплатить» в «Зарплате» — касса компании, из которой выплачивалась зарплата в прошлый
    /// раз (id кассы NurCRM). Личная настройка; касса другой компании в списке не найдётся — выберется касса по умолчанию.</summary>
    public string? SalaryPayoutCashboxId { get; set; }
    /// <summary>2026-10-19, пятая проверка выплаты зарплаты: id категории расходов «Зарплата» по компаниям («компания=id;…») —
    /// чтобы после перезапуска не создать на сервере вторую «Зарплата». Личная настройка.</summary>
    public string? SalaryCategoryIds { get; set; }
    /// <summary>2026-10-06, владелец: «при загрузке и создании товаров из накладной надо сразу ставить маржу минимум 20%».
    /// Минимальная наценка ИИ при приходе по накладной и создании товара (процентов).</summary>
    public double AiMinMarkupPercent { get; set; } = 20;
    public string? LastFilterSearchQuery { get; set; }
    public string LastFilterCatalogKind { get; set; } = "Все";
    public double? LastFilterPriceMin { get; set; }
    public double? LastFilterPriceMax { get; set; }
    public string StoreName { get; set; } = "MARKET PLUS";

    /// <summary>Имя тарифного плана с прошлого успешного входа. Нужно, чтобы при недоступной
    /// компании (старт без сети, протухший токен, 5xx) касса не открывала платные разделы
    /// бесплатно — см. TariffGate.IsStartTariff.</summary>
    public string? LastKnownPlanName { get; set; }

    /// <summary>2026-12-26 (аудит «Старта», Б1): код тарифа (capabilities.plan.code) с прошлого ответа сервера — для той же компании, что <see cref="LastKnownPlanCompanyKey"/>.</summary>
    public string? LastKnownPlanCode { get; set; }

    /// <summary>2026-12-26 (Б1): ключ данных («c:&lt;id&gt;») компании, для которой записаны <see cref="LastKnownPlanName"/> и <see cref="LastKnownPlanCode"/>.
    /// Раньше имя тарифа в файл не писалось вовсе — после перезапуска без сети «Старт» открывал всё платное. Чужая компания на этом ПК сохранённый тариф не наследует. В облако не уходит.</summary>
    public string? LastKnownPlanCompanyKey { get; set; }

    /// <summary>2026-12-03: компания («c:&lt;id&gt;»), у которой при прошлом входе был тариф «Стандарт» (<see cref="TariffGate.AllIncludedInPlan"/>) — чтобы до ответа сервера открытое тарифом не закрывалось. Поле необязательное, в облако не уходит.</summary>
    public string? StandardPlanCompanyKey { get; set; }

    /// <summary>2026-12-19 (аудит тарифов): признаки (features) компании с прошлой загрузки с сервера — чтобы без связи «Мини»/«Своё» не открывали всё платное (<see cref="TariffGate.KnownFeatures"/>).
    /// Действуют только для компании <see cref="LastKnownFeaturesCompanyKey"/>; null — сервер список не присылал. При смене компании сбрасываются (CompanyScopedSettings). В облако не уходят.</summary>
    public List<string>? LastKnownFeatures { get; set; }

    /// <summary>2026-12-19: ключ данных («c:&lt;id&gt;») компании, для которой записан <see cref="LastKnownFeatures"/>.</summary>
    public string? LastKnownFeaturesCompanyKey { get; set; }

    /// <summary>2026-12-19: предел работы без интернета по тарифу (дней) — plan.offline_max_days с последнего ответа capabilities. null/0 — сервер не прислал: общий потолок 60 часов
    /// (<see cref="OfflineAuthSessionStore.MaxOfflineDuration"/>). Хранится на диске: проверка нужна при входе без сети, до ответа сервера.</summary>
    public int? LastKnownOfflineMaxDays { get; set; }

    /// <summary>2026-12-19: наибольшее «серверное время» (заголовок Date успешных ответов, UTC, ISO) — защита срока подписки от перевода часов назад (<see cref="NurMarketKassa.Services.Billing.SubscriptionTerm"/>). Свойство этого ПК, при смене компании не сбрасывается.</summary>
    public string? LastServerTimeUtc { get; set; }

    public CustomerDisplaySettings CustomerDisplay { get; set; } = new();

    public string StoreAddress { get; set; } = "";

    public string StoreInn { get; set; } = "";

    /// <summary>2026-10-06, владелец: «в чек при прокате — сумма за день, итог, дата от и до и инфо о штрафе за просрочку;
    /// и в долге тоже». Штраф за каждые сутки просрочки проката, сом — подставляется в окне «Новый прокат» (там его можно
    /// поменять для конкретного проката) и печатается в чеке. 0 — строка о штрафе в чек не печатается.</summary>
    public double RentalLatePenaltyPerDay { get; set; }

    /// <summary>2026-10-06: условия штрафа за просрочку долга — печатаются в чеке продажи в долг («50 сом за каждый день»,
    /// «1% от суммы в день»). Пусто — строка о штрафе в чек не печатается.</summary>
    public string DebtLatePenaltyText { get; set; } = "";

    /// <summary>2026-10-29: «Макс. долг без связи» — предел долга на одного клиента (сом), до которого касса без интернета оформляет «в долг».
    /// 0 — по лимиту клиента с сервера; лимита нет нигде — касса просит подтверждение кассира (OfflineDebtRules).</summary>
    public double OfflineDebtMaxPerClient { get; set; }

    /// <summary>2026-10-06, исследование «Кассы для одежды» (О-31): срок обмена и возврата товара надлежащего качества, дней.
    /// Закон КР «О защите прав потребителей» — 14 дней, не считая дня покупки. Позже касса предупреждает и просит подтвердить
    /// (брак принимают дольше — поэтому не запрет). 0 — срок не проверять. Действует в сфере «Одежда».</summary>
    public int ExchangeDaysLimit { get; set; } = 14;

    /// <summary>2026-10-06 (О-32): категории, товары которых не обменивают и не возвращают, если нет брака (нижнее бельё,
    /// чулки и носки, парфюмерия, ювелирные изделия — перечень Правительства КР), через «;». null — владелец ещё не настраивал:
    /// берутся категории, в названии которых есть слова из этого перечня (см. NonExchangeableRules).</summary>
    public string? NonExchangeableCategories { get; set; }

    /// <summary>Последняя известная дата окончания подписки NurCRM (Company.end_date, ISO),
    /// сохраняется при каждом успешном обновлении данных компании — используется для отсчёта
    /// дней до истечения офлайн, когда нет связи с сервером (см. CompanyInfoService.GetCachedSubscriptionStatus).</summary>
    public string? SubscriptionEndDateRaw { get; set; }

    /// <summary>2026-10-31, ТЗ Умара «функции маркетплейса — с сервера»: свойства платных функций (LoyaltyEnabled и *Unlocked) отдают
    /// «ключ активации ИЛИ функция включена на сервере» (ServerAddons.IsGranted) — одно место проверки для всех окон и TariffGate.
    /// В файл настроек и в облако пишется только «ключ» (ServerAddons.RawView), иначе включённое сервером осталось бы навсегда.
    /// Здесь — «ключ» без сервера: на плитке Маркетплейса отличает «Подключено» (сервер) от «Куплено» (ключ).</summary>
    public bool IsKeyUnlocked(string slug) => slug.ToLowerInvariant() switch
    {
        "loyalty" => _keyLoyaltyEnabled,
        "timesheet" => _keyStaffTimesheetUnlocked,
        "repair" => _keyRepairUnlocked,     // 2026-11-13
        "trade_in" => _keyTradeInUnlocked,  // 2026-11-13
        "analytics" => _keyWarehouseAnalyticsUnlocked,
        "pricetag" => _keyPriceTagEditorUnlocked,
        "bulktag" => _keyBulkPriceTagUnlocked,
        "labeleditor" => _keyLabelEditorUnlocked,
        "scales" => _keyScalesUnlocked,
        "export" => _keyAnalyticsExportUnlocked,
        "telegram" => _keyTelegramBotUnlocked,
        "shiftstats" => _keyShiftAnalyticsUnlocked,
        "language" => _keyLanguagePackUnlocked,
        _ => false,
    };

    public static UserPreferences Instance { get; } = new();

    private static string SettingsAppFolder => NurMarketKassa.Services.AppMode.DataFolderName;

    // Программа владельца при первом запуске читает настройки кассы (язык, тема), но сохраняет
    // уже в свою папку — дальше файлы не пересекаются (см. AppMode.DataFolderName).
    private static string[] SettingsSearchFolders => NurMarketKassa.Services.AppMode.IsOwner
        ? new[] { "NurMarketOwner", "NurMarketKassa", "NurCrmKassa" }
        : new[] { "NurMarketKassa", "NurCrmKassa" };

    private static string FilePath =>
        Path.Combine(
            NurMarketKassa.Services.AppPaths.Roaming,
            SettingsAppFolder,
            "user-settings.json");

    private static string? FindExistingSettingsFile()
    {
        var appData = NurMarketKassa.Services.AppPaths.Roaming;
        foreach (var folder in SettingsSearchFolders)
        {
            var path = Path.Combine(appData, folder, "user-settings.json");
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    /// <summary>2026-09-30, владелец: «проверь бота, он не работает». Бот подключали в программе
    /// владельца, а она хранит настройки в своей папке (NurMarketOwner) — касса, в которой бот и
    /// работает (опрос команд, сводка при закрытии смены), о нём не знала и не запускала его.
    /// 2026-10-05, владелец: «при подключении в админке бота и ИИ касса тоже должна автоматически подключаться».
    /// Раньше брали только пустое (бот и ключ Gemini) — ключи Groq/OpenRouter и смена ключа или бота во второй
    /// программе до кассы не доходили. Теперь ключи ИИ (Gemini, Groq, OpenRouter) и бот (токен, получатель,
    /// переключатели) у кассы и программы владельца на одном компьютере общие, в обе стороны: берём значение
    /// второй программы, если у нас пусто, если оно там изменилось (раньше мы видели там другое) или — при первом
    /// чтении после запуска — если файл второй программы новее нашего. Пустое там (удалили) у нас не стирается.
    /// Вызывается при запуске и раз в минуту (StartTelegramBot в кассе и программе владельца). true — взят бот.</summary>
    public static bool AdoptTelegramBotFromOtherApp()
    {
        var p = Instance;
        try
        {
            var other = NurMarketKassa.Services.AppMode.IsOwner ? "NurMarketKassa" : "NurMarketOwner";
            var path = Path.Combine(NurMarketKassa.Services.AppPaths.Roaming, other, "user-settings.json");
            if (!File.Exists(path))
                return false;
            var written = File.GetLastWriteTimeUtc(path);
            if (written == _otherSettingsWrittenUtc)
                return false;
            var first = _otherSettingsWrittenUtc == default;
            _otherSettingsWrittenUtc = written;

            var fromFile = JsonSerializer.Deserialize<UserPreferencesDto>(File.ReadAllText(path), JsonOpt);
            if (fromFile is null)
                return false;
            // 2026-10-29: вторая программа ещё работает с другой компанией (она не успела сменить аккаунт) — её ключи, бот и
            // платные флаги чужие, брать их нельзя (иначе ключи прежней компании вернулись бы после очистки при смене аккаунта).
            if (!string.IsNullOrEmpty(fromFile.LastDataAccountKey) && !string.IsNullOrEmpty(p.LastDataAccountKey)
                && !string.Equals(fromFile.LastDataAccountKey, p.LastDataAccountKey, StringComparison.OrdinalIgnoreCase))
                return false;
            var otherIsNewer = first && File.Exists(FilePath) && written > File.GetLastWriteTimeUtc(FilePath);

            bool Take(string field, string? theirs, string? mine)
            {
                theirs = theirs?.Trim();
                var changedThere = SeenInOtherApp.TryGetValue(field, out var seen) && seen != (theirs ?? "");
                SeenInOtherApp[field] = theirs ?? "";
                if (string.IsNullOrWhiteSpace(theirs) || theirs == mine?.Trim())
                    return false;
                return string.IsNullOrWhiteSpace(mine) || changedThere || otherIsNewer;
            }

            static string? Open(string? protectedValue) =>
                string.IsNullOrWhiteSpace(protectedValue) ? null : WindowsDpapiHelper.UnprotectFromBase64(protectedValue);

            var taken = new List<string>();
            var gemini = Open(fromFile.TelegramAiKeyProtected);
            if (Take("gemini", gemini, p.TelegramAiKey))
            {
                p.TelegramAiKey = gemini;
                taken.Add("ключ ИИ Gemini");
            }
            // 2026-10-26: дополнительные ключи Gemini общие у кассы и программы владельца так же, как основной ключ.
            var geminiExtra = Open(fromFile.TelegramAiKeysExtraProtected);
            if (Take("geminiextra", geminiExtra, p.TelegramAiKeysExtra))
            {
                p.TelegramAiKeysExtra = geminiExtra;
                taken.Add("дополнительные ключи Gemini");
            }
            var groq = Open(fromFile.GroqApiKeyProtected);
            if (Take("groq", groq, p.GroqApiKey))
            {
                p.GroqApiKey = groq;
                taken.Add("ключ Groq");
            }
            var router = Open(fromFile.OpenRouterApiKeyProtected);
            if (Take("openrouter", router, p.OpenRouterApiKey))
            {
                p.OpenRouterApiKey = router;
                taken.Add("ключ OpenRouter");
            }

            var token = Open(fromFile.TelegramBotTokenProtected);
            var botTaken = Take("bot", token, p.TelegramBotToken);
            var chatTaken = Take("chat", fromFile.TelegramChatId, p.TelegramChatId);
            if (botTaken)
            {
                p.TelegramBotToken = token;
                if (!string.IsNullOrWhiteSpace(fromFile.TelegramChatId))
                    p.TelegramChatId = fromFile.TelegramChatId;
                if (!string.IsNullOrWhiteSpace(fromFile.TelegramChatTitle))
                    p.TelegramChatTitle = fromFile.TelegramChatTitle;
                if (!string.IsNullOrWhiteSpace(fromFile.TelegramBotUsername))
                    p.TelegramBotUsername = fromFile.TelegramBotUsername;
                if (fromFile.TelegramShiftSummaryEnabled is not null)
                    p.TelegramShiftSummaryEnabled = fromFile.TelegramShiftSummaryEnabled.Value;
                if (fromFile.TelegramCommandsEnabled is not null)
                    p.TelegramCommandsEnabled = fromFile.TelegramCommandsEnabled.Value;
                if (fromFile.TelegramBotUnlocked == true)
                    p.TelegramBotUnlocked = true;
                if (string.IsNullOrWhiteSpace(p.OwnerPhone) && !string.IsNullOrWhiteSpace(fromFile.OwnerPhone))
                    p.OwnerPhone = fromFile.OwnerPhone;
                taken.Add($"Телеграм-бот (получатель {(string.IsNullOrWhiteSpace(p.TelegramChatId) ? "не задан" : "задан")})");
            }
            else if (chatTaken && string.Equals(token?.Trim(), p.TelegramBotToken?.Trim(), StringComparison.Ordinal))
            {
                // Тот же бот, во второй программе определили получателя.
                p.TelegramChatId = fromFile.TelegramChatId;
                if (!string.IsNullOrWhiteSpace(fromFile.TelegramChatTitle))
                    p.TelegramChatTitle = fromFile.TelegramChatTitle;
                taken.Add("получатель бота");
            }

            // 2026-10-24 (Г1): группа заказов, как и бот, общая у кассы и программы владельца (бот один). Подключили, сменили получателей
            // или нажали «Отключить» в одной программе — вторая подхватывает (пустое значение здесь — осознанное «Отключить», поэтому
            // сравниваем всю подпись, а не только непустое). При первом чтении берём только непустую группу и только если у нас её нет.
            var ordersSig = $"{fromFile.TelegramOrdersChatId}|{fromFile.TelegramOrdersChatTitle}|{fromFile.TelegramOrdersTarget}|{fromFile.TelegramOrdersShowAmount}|{fromFile.TelegramOrdersBotRemoved}";
            var ordersChangedThere = SeenInOtherApp.TryGetValue("orders", out var seenOrders) && seenOrders != ordersSig;
            SeenInOtherApp["orders"] = ordersSig;
            var sameBot = !string.IsNullOrWhiteSpace(token) && string.Equals(token.Trim(), p.TelegramBotToken?.Trim(), StringComparison.Ordinal);
            var theirsHasGroup = !string.IsNullOrWhiteSpace(fromFile.TelegramOrdersChatId) || fromFile.TelegramOrdersBotRemoved == true;
            var mineEmpty = string.IsNullOrWhiteSpace(p.TelegramOrdersChatId) && !p.TelegramOrdersBotRemoved;
            var mySig = $"{p.TelegramOrdersChatId}|{p.TelegramOrdersChatTitle}|{p.TelegramOrdersTarget}|{p.TelegramOrdersShowAmount}|{p.TelegramOrdersBotRemoved}";
            if (sameBot && ordersSig != mySig && (ordersChangedThere || (first && theirsHasGroup && (mineEmpty || otherIsNewer))))
            {
                p.TelegramOrdersChatId = string.IsNullOrWhiteSpace(fromFile.TelegramOrdersChatId) ? null : fromFile.TelegramOrdersChatId;
                p.TelegramOrdersChatTitle = string.IsNullOrWhiteSpace(fromFile.TelegramOrdersChatTitle) ? null : fromFile.TelegramOrdersChatTitle;
                p.TelegramOrdersTarget = fromFile.TelegramOrdersTarget is "owner" or "group" or "both" ? fromFile.TelegramOrdersTarget : "owner";
                p.TelegramOrdersShowAmount = fromFile.TelegramOrdersShowAmount == true;
                p.TelegramOrdersBoundAtUtc = fromFile.TelegramOrdersBoundAtUtc;
                p.TelegramOrdersBotRemoved = fromFile.TelegramOrdersBotRemoved == true;
                taken.Add("группа заказов бота");
                NurMarketKassa.Services.TelegramBotOwner.NotifyOrdersGroupChanged();
            }

            if (taken.Count == 0)
                return false;
            p.SaveToDisk();
            NurMarketKassa.Services.PosLogger.Log($"Настройки из {other} подключены автоматически: {string.Join(", ", taken)}.", "TELEGRAM");
            return botTaken;
        }
        catch (Exception ex)
        {
            NurMarketKassa.Services.PosLogger.Log($"Телеграм-бот и ИИ: настройки второй программы не прочитаны ({ex.Message}).", "TELEGRAM");
            return false;
        }
    }

    private static DateTime _otherSettingsWrittenUtc;
    private static readonly Dictionary<string, string> SeenInOtherApp = new();

    /// <summary>2026-10-05: вызывается сразу после <see cref="LoadFromDiskAndMergeDefaults"/> (AvaloniaHostServiceRegistration).
    /// Android ставит сюда автонастройку встроенного принтера POS-терминала — до этой минуты в <see cref="Instance"/>
    /// значения по умолчанию, и сохранение затёрло бы файл настроек кассы.</summary>
    public static Action? AfterLoadedFromDisk { get; set; }
}

/// <summary>Сферы магазина для UserPreferences.MarketSphere.</summary>
public static class MarketSpheres
{
    public const string Grocery = "grocery";
    public const string Clothing = "clothing";
    public const string Services = "services";
    /// <summary>2026-10-26 (ТЗ хозмаг ХМ1): «Хозтовары и стройматериалы». Только в MarketSphereDetail; в MarketSphere и на
    /// сервер уходит базовая grocery.</summary>
    public const string Hardware = "hardware";

    /// <summary>БАЗОВАЯ сфера (grocery / clothing / services). 2026-10-26: id из каталога сфер (hardware…) → его базовая;
    /// неизвестное значение → grocery, как и раньше. Именно это значение пишется в MarketSphere и уходит в market_sphere.</summary>
    public static string Normalize(string? value) => value switch
    {
        Clothing => Clothing,
        Services => Services,
        _ => SphereCatalog.TryGet(value)?.BaseBehavior ?? Grocery,
    };

    public static bool IsClothing => UserPreferences.Instance.MarketSphere == Clothing;
    public static bool IsServices => UserPreferences.Instance.MarketSphere == Services;

    /// <summary>2026-11-28: «Продуктовый» в строгом смысле — профиль grocery (а не Хозмаг, Базар, Канцтовары, Электроника, Автозапчасти с той же серверной базой grocery).
    /// По нему включается автозакрытие смены в 23:59 (<see cref="MidnightShiftRule"/>).</summary>
    public static bool IsGroceryShop => Profile.Id == Grocery;

    /// <summary>2026-10-26 (ХМ1): профиль текущей сферы — точный (hardware…), если он задан и совместим с базовой сферой, иначе базовый.</summary>
    public static SphereProfile Profile => SphereCatalog.Resolve(UserPreferences.Instance.MarketSphere, UserPreferences.Instance.MarketSphereDetail);

    /// <summary>2026-10-26 (ХМ1): магазин «Хозтовары и стройматериалы». Для других сфер всегда false — их поведение не меняется.</summary>
    /// <summary>2026-11-20: теперь это семейство «Хозмаг» + «Строймаг» (общая серверная база hardware): истинно для обоих; различия Сметы / проката — признаки профиля
    /// (<see cref="SphereProfile.HasEstimate"/>, <see cref="SphereProfile.HasRentalsByDefault"/>). Старое значение hardware читается как Строймаг.</summary>
    public static bool IsHardware => Profile.HardwareFamily;

    /// <summary>2026-11-20: «Строймаг» (в том числе старое hardware).</summary>
    public static bool IsStroymag => Profile.Id == HardwareProfile.StroymagId;

    /// <summary>2026-11-20: «Хозмаг».</summary>
    public static bool IsHozmag => Profile.Id == HardwareProfile.HozmagId;

    /// <summary>2026-11-20: «Базар» (розница / опт — <see cref="SphereSettings.GetBazaarMode"/>). Базовая сфера у него grocery, но продуктовой он не считается — проверяйте этот признак, а не «база grocery».</summary>
    public static bool IsBazaar => Profile.Id == BazaarProfile.Id;

    /// <summary>2026-11-12 (КТ1): магазин «Канцтовары и книги». Для других сфер всегда false — их поведение не меняется.</summary>
    public static bool IsStationery => Profile.Id == StationeryProfile.Id;

    /// <summary>2026-11-20 (ТЗ «Автозапчасти», АЗ1): магазин «Автозапчасти и автотовары». Для других сфер всегда false — их поведение не меняется.</summary>
    public static bool IsAutoParts => Profile.Id == AutoPartsProfile.Id;

    /// <summary>2026-12-17 (сфера «Аптека»): магазин «Аптека». Для других сфер всегда false — их поведение не меняется.</summary>
    public static bool IsPharmacy => Profile.Id == PharmacyProfile.Id;

    /// <summary>2026-10-20, владелец: «добавь возможность проката во всех видах магазина» — прокат есть в любой сфере
    /// (было только «Одежда» и «Услуги»). Убрать — галочкой в «Показывать разделы» (kassa.rental / rentals).
    /// 2026-11-20, решение владельца: теперь только строймаркет, у остальных — модуль из Маркетплейса или уже имеющийся прокат (одно место — <see cref="RentalFeature.IsAvailable"/>).</summary>
    public static bool HasRentals => RentalFeature.IsAvailable;

    /// <summary>Сфера сменилась в настройках — окна, которые от неё зависят, перестраиваются сразу.</summary>
    public static event Action? Changed;

    public static void Set(string sphere)
    {
        var prefs = UserPreferences.Instance;
        var normalized = Normalize(sphere);
        // 2026-10-26 (ХМ1): точная сфера. Id из каталога с другой базой (hardware) запоминается как есть; выбор обычной сферы
        // трогает MarketSphereDetail только если точная сфера уже была (тогда пишется явное значение, иначе другие кассы магазина
        // вернули бы старое hardware из облака). Магазины без точной сферы файл не меняют: Detail остаётся null.
        var exact = SphereCatalog.TryGet(sphere)?.Id;
        var detail = exact is not null && exact != normalized
            ? exact
            : prefs.MarketSphereDetail is null ? null : normalized;
        if (prefs.MarketSphere == normalized && prefs.MarketSphereDetail == detail)
            return;
        var becameStationery = detail == StationeryProfile.Id && prefs.MarketSphereDetail != detail; // 2026-11-12: КТ1
        var becamePharmacy = detail == PharmacyProfile.Id && prefs.MarketSphereDetail != detail; // 2026-12-17: сфера «Аптека»
        prefs.MarketSphere = normalized;
        prefs.MarketSphereDetail = detail;
        prefs.SaveToDisk();
        if (becameStationery)
            StationeryProfile.ApplyDefaultsOnSelect(); // раздел «Весы» скрыт по умолчанию только в этой сфере
        if (becamePharmacy)
            PharmacyProfile.ApplyDefaultsOnSelect(); // 2026-12-17: в аптеке весового товара нет — раздел «Весы» скрыт по умолчанию
        Changed?.Invoke();
    }

    /// <summary>2026-10-26: точная сфера пришла из общих настроек компании (SettingsCloudSync) — окна перестраиваются.</summary>
    public static void RaiseChanged() => Changed?.Invoke();
}
