using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-13 (аудит 13.12, пакет «Старт», С-1…С-3; правило владельца «обновление не трогает настройки и данные клиентов»):
/// снимок «что было включено ДО схемы «Старт» (до 1.18.7)». Пишется один раз при первом запуске новой версии (<see cref="Capture"/>, сразу после чтения user-settings.json)
/// и дальше не меняется. Раньше платное, «уже настроенное», работало без покупки по живому значению настройки — и всё, что клиент включил во время 7-дневной пробы,
/// оставалось бесплатным навсегда. Теперь без покупки продолжает работать только то, что есть в снимке; остальное после окончания пробы закрывается
/// (сохранённые значения настроек НЕ стираются — после покупки модуля всё снова работает).
/// В снимке: экран покупателя, слепой пересчёт, ревизия вслепую, причина удаления, бейдж старшего, принтер этикеток, скрытые разделы меню, а также признак «касса уже стояла до схемы»
/// (<see cref="Legacy"/>): у такой кассы «Выгрузка в 1С» и «Перенос данных» были и не закрываются (сервер модули export_1c / data_transfer пока не присылает).
/// Новая установка — пустой снимок: на «Старте» платное только после покупки.
/// Снимок не взят (тесты, старт до чтения настроек) — работает прежнее правило «по живому значению» (ничего у клиента не отнимаем).</summary>
public static class StartSchemeGrandfather
{
    private sealed class Snapshot
    {
        public int V { get; set; } = 1;
        public string? TakenAt { get; set; }
        public bool FreshInstall { get; set; }
        public bool CustomerDisplay { get; set; }
        public bool BlindCashCount { get; set; }
        public bool RevisionBlind { get; set; }
        public bool AskCartRemovalReason { get; set; }
        public bool RemovalBadgeApproval { get; set; }
        public bool LabelPrinter { get; set; }
        public List<string> HiddenSections { get; set; } = new();
        /// <summary>2026-12-13 (Н-3): сколько весов (профилей в label-scales.json) было настроено на момент снимка; null — ещё не записано (старый снимок).</summary>
        public int? ScalesCount { get; set; }
        /// <summary>2026-12-13 (решение владельца 13.12): дата начала 30-дневной льготы действующему клиенту (yyyy-MM-dd) — день первого запуска версии со снимком; у старого снимка без даты — первый запуск этой версии.</summary>
        public string? GraceFrom { get; set; }
        /// <summary>Последняя виденная дата запуска: перевод часов назад срок не продлевает (берётся бóльшая из неё и сегодняшней).</summary>
        public string? LastSeen { get; set; }
        /// <summary>Какие плашки «функции ещё работают до …» уже показаны: start / d7 / d1.</summary>
        public List<string> NoticeShown { get; set; } = new();
        /// <summary>2026-12-26 (аудит «Старта», Б5): компания («c:&lt;id&gt;», как UserPreferences.LastDataAccountKey), чей это снимок. Раньше снимок был на весь ПК, и новая компания
        /// на этом ПК получала чужую льготу (30 дней, «Выгрузка в 1С», скрытые разделы). Пусто — старый снимок: привязывается к текущей компании ПК при первом запуске новой версии.</summary>
        public string? Company { get; set; }
    }

    private const string FileName = "start-scheme-before.json";

    private static readonly object Sync = new();
    private static Snapshot? _snap;

    /// <summary>2026-12-26 (Б5): снимок, который видит компания, не владеющая снимком этого ПК: как новая установка — ничего «до схемы» не было, весов одни, льготы нет.</summary>
    private static readonly Snapshot ForeignSnap = new() { FreshInstall = true, ScalesCount = TariffGateScalesFree };

    /// <summary>2026-12-26 (Б5): ключ компании, чьи данные сейчас на этом ПК.</summary>
    private static string AccountKeyNow => UserPreferences.Instance.LastDataAccountKey ?? "";

    /// <summary>2026-12-26 (Б5): привязать снимок без компании к текущей компании ПК (миграция: у действующего клиента всё «как было» остаётся за ним) и записать. Вызывать под <see cref="Sync"/>.</summary>
    private static void BindToCurrentCompany(Snapshot s)
    {
        var key = AccountKeyNow;
        if (!string.IsNullOrWhiteSpace(s.Company) || key.Length == 0)
            return;
        s.Company = key;
        TryWrite(FilePath(), s);
        PosLogger.Log("Схема «Старт»: снимок «как было до обновления» привязан к компании этого ПК — другая компания его не наследует.", "TARIFF");
    }

    /// <summary>2026-12-26 (Б5): снимок для текущей компании — свой, или «как новая установка», если снимок принадлежит другой компании. Вызывать под <see cref="Sync"/>.</summary>
    private static Snapshot? EffectiveLocked()
    {
        if (_snap is not { } s)
            return null;
        if (string.IsNullOrWhiteSpace(s.Company))
        {
            BindToCurrentCompany(s); // компании ещё не было при запуске (первый вход на ПК) — снимок достаётся первой вошедшей
            return s;
        }
        var key = AccountKeyNow;
        return key.Length == 0 || string.Equals(s.Company, key, StringComparison.OrdinalIgnoreCase) ? s : ForeignSnap;
    }

    /// <summary>2026-12-13 (п. 2, 3): снимка в этом запуске нет, потому что файл снимка или файл настроек не прочитан (а не потому что «не брали»). Тогда ничего не закрываем:
    /// признаки «было до схемы» отвечают «да» (в том числе «Выгрузка в 1С» и скрытые разделы). Следующий запуск попробует снова.</summary>
    private static bool _unavailable;

    /// <summary>Папка снимка этой программы в тестах (в бою — %APPDATA%\&lt;AppMode.DataFolderName&gt;: у кассы <see cref="AppPaths.KassaRoaming"/>, у программы владельца своя).</summary>
    internal static string? FolderOverride { get; set; }

    /// <summary>2026-12-13 (п. 1): папка кассы в тестах — в ней владелец ищет «общий» снимок тестовой сборки (в бою — <see cref="AppPaths.KassaRoaming"/>).</summary>
    internal static string? KassaFolderOverride { get; set; }

    /// <summary>2026-12-13: тесты подменяют «это программа владельца» (в бою — <see cref="AppMode.IsOwner"/>).</summary>
    internal static bool? OwnerOverride { get; set; }

    private static bool IsOwnerMode => OwnerOverride ?? AppMode.IsOwner;

    /// <summary>Папка, где снимок лежал в первой версии (<see cref="AppPaths.KassaLocal"/> — корень установки Velopack, стирается при удалении программы). Тесты подменяют; при <see cref="FolderOverride"/> без неё старая папка не читается.</summary>
    internal static string? LegacyFolderOverride { get; set; }

    /// <summary>Сохранение настроек (отметка «снимок взят»); тесты подменяют, чтобы не писать в файл настроек прогона.</summary>
    internal static Action SaveSettings { get; set; } = () => UserPreferences.Instance.SaveToDisk();

    // 2026-12-13 (аудит 13.12, Н-1): снимок лежит в Roaming рядом с user-settings.json — удаление/переустановка программы стирает Local (корень Velopack), а настройки остаются; раньше после переустановки
    // снимок брался заново с текущих настроек (с тем, что включили во время пробы) и проба становилась бесплатной навсегда.
    // 2026-12-13 (аудит 13.12, п. 1): снимок у каждой программы СВОЙ — рядом с её user-settings.json (касса — NurMarketKassa, владелец — NurMarketOwner). Раньше путь был один (папка кассы) на обе программы,
    // а настройки и весы у них разные: кто запустился первым, того снимок и действовал для второй, и она теряла свои функции и весы. Снимок тестовой сборки в папке кассы кассе подходит как есть.
    private static string FilePath() => Path.Combine(FolderOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName), FileName);

    private static string KassaFilePath() => Path.Combine(KassaFolderOverride ?? AppPaths.KassaRoaming, FileName);

    // Старый файл в Local читает только касса: общий снимок первой версии лежал в папке кассы, у владельца он не его.
    private static string? LegacyFilePath() =>
        IsOwnerMode ? null
        : LegacyFolderOverride is { } legacy ? Path.Combine(legacy, FileName)
        : FolderOverride is null ? Path.Combine(AppPaths.KassaLocal, FileName) : null;

    /// <summary>Снимок взят (или прочитан с диска) в этом запуске.</summary>
    public static bool Captured
    {
        get { lock (Sync) return _snap is not null; }
    }

    /// <summary>Только для тестов: забыть снимок в памяти (файл не трогаем).</summary>
    internal static void ResetForTests()
    {
        lock (Sync)
        {
            _snap = null;
            _unavailable = false;
        }
    }

    private static bool Unavailable
    {
        get { lock (Sync) return _unavailable; }
    }

    /// <summary>Взять снимок: есть файл — прочитать его; файла нет, а в старой папке (Local) он лежит — перенести в Roaming; иначе записать текущие настройки (<paramref name="freshInstall"/> — настроек на этом ПК раньше не было, ничего не сохраняем «по старому»).
    /// Файла нигде нет, но в настройках стоит отметка «снимок уже брался» (<see cref="UserPreferences.StartSchemeSnapshotAt"/>) — файл потерян: заново с текущих настроек не берём (Н-1), берём строгий снимок «ничего до схемы не было».
    /// Вызывать один раз при старте, сразу после <c>UserPreferences.LoadFromDiskAndMergeDefaults</c>.</summary>
    public static void Capture(bool freshInstall, bool settingsUnread = false)
    {
        lock (Sync)
        {
            if (_snap is not null)
                return;
            _unavailable = false;
            var path = FilePath();
            // 2026-12-13 (п. 2): «файла нет» и «файл есть, но не читается (занят, обрезан)» — разные вещи. Нечитаемый снимок считался пропавшим и затирался строгим/свежим;
            // теперь ничего не пишем, в этом запуске снимка нет (все признаки «как раньше» — ничего не закрываем), следующий запуск попробует снова.
            var own = TryRead(path, out var saved);
            if (own == ReadState.Unreadable)
            {
                _unavailable = true;
                return;
            }
            if (own == ReadState.Ok)
            {
                _snap = saved;
                BindToCurrentCompany(saved!); // 2026-12-26 (Б5): миграция — старый снимок принадлежит компании, чьи данные на ПК при обновлении
                if (TouchGrace(saved!))
                    TryWrite(path, saved!);
                if (!settingsUnread)
                    EnsureMarker(saved!);
                return;
            }
            // 2026-12-13 (Н-1): снимок первой версии лежал в Local — читаем один раз и переносим в Roaming (только касса).
            if (LegacyFilePath() is { } legacyPath)
            {
                var old = TryRead(legacyPath, out var moved);
                if (old == ReadState.Unreadable)
                {
                    _unavailable = true;
                    return;
                }
                if (old == ReadState.Ok)
                {
                    _snap = moved;
                    if (string.IsNullOrWhiteSpace(moved!.Company) && AccountKeyNow.Length > 0)
                        moved.Company = AccountKeyNow; // 2026-12-26 (Б5): записывается ниже вместе с переносом
                    TouchGrace(moved!);
                    if (TryWrite(path, moved!))
                    {
                        try { File.Delete(legacyPath); }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Схема «Старт»: старый снимок не удалён ({ex.Message}).", "WARNING"); }
                    }
                    if (!settingsUnread)
                        EnsureMarker(moved!);
                    PosLogger.Log("Схема «Старт»: снимок «как было до обновления» перенесён из папки установки в настройки пользователя.", "TARIFF");
                    return;
                }
            }

            // 2026-12-13 (п. 3): user-settings.json есть, но не прочитан — в памяти настройки по умолчанию; снимок с них закрыл бы клиенту всё настроенное и записался бы навсегда.
            // Не берём, не пишем: в этом запуске ничего не закрываем, попробуем в следующий.
            if (settingsUnread)
            {
                _unavailable = true;
                PosLogger.Log("Схема «Старт»: файл настроек не прочитан — снимок «как было до обновления» не взят, повтор при следующем запуске; в этом запуске ничего не закрывается.", "WARNING");
                return;
            }

            var prefs = UserPreferences.Instance;
            var snap = new Snapshot
            {
                TakenAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                FreshInstall = freshInstall,
                Company = AccountKeyNow.Length > 0 ? AccountKeyNow : null, // 2026-12-26 (Б5)
            };
            // 2026-12-13 (п. 1): у владельца своего снимка нет, а в папке кассы он есть (кассу запустили первой / тестовая сборка) — отметка «снимок брался» в настройках могла прийти оттуда
            // (владелец читает настройки кассы), файл владельца не потерян: берём свой снимок с его настроек, не строгий.
            var kassaSnapshotExists = IsOwnerMode && File.Exists(KassaFilePath());
            if (!freshInstall && !kassaSnapshotExists && !string.IsNullOrWhiteSpace(prefs.StartSchemeSnapshotAt))
            {
                // Н-1: касса уже работала со схемой «Старт», а файл снимка пропал (удалён, переустановка со стиранием данных не считается — тогда нет и настроек). Что было «до схемы», уже не узнать:
                // текущие настройки могут содержать включённое во время пробы — не даём им стать бесплатными навсегда. Строгий снимок: ничего из платного «до схемы» не было, весов — одни.
                snap.FreshInstall = true;
                snap.ScalesCount = TariffGateScalesFree;
                _snap = snap;
                TryWrite(path, snap);
                PosLogger.Log($"Схема «Старт»: файл снимка «как было до обновления» не найден, хотя снимок уже брался ({prefs.StartSchemeSnapshotAt}) — платное, настроенное до схемы, не восстанавливается; настройки не стёрты, после покупки модулей всё работает.", "WARNING");
                return;
            }
            if (!freshInstall)
            {
                snap.CustomerDisplay = CustomerDisplayGate.ConfiguredNow;
                snap.BlindCashCount = prefs.BlindCashCount;
                snap.RevisionBlind = prefs.RevisionBlind;
                snap.AskCartRemovalReason = prefs.AskCartRemovalReason;
                snap.RemovalBadgeApproval = prefs.RemovalBadgeApproval;
                snap.LabelPrinter = !string.IsNullOrWhiteSpace(prefs.LabelPrinterDevicePath);
                snap.HiddenSections = prefs.HiddenSections.ToList();
            }
            _snap = snap;
            TouchGrace(snap); // 2026-12-13: у действующего клиента (не новая установка) начинается 30-дневная льгота
            if (!TryWrite(path, snap))
                PosLogger.Log("Схема «Старт»: снимок «как было до обновления» не записан в файл.", "WARNING");
            EnsureMarker(snap);
            PosLogger.Log(freshInstall
                ? "Схема «Старт»: новая установка — платное только после покупки."
                : $"Схема «Старт»: снимок «как было до обновления» взят (экран покупателя {snap.CustomerDisplay}, слепой пересчёт {snap.BlindCashCount}, ревизия вслепую {snap.RevisionBlind}, причина удаления {snap.AskCartRemovalReason}, бейдж {snap.RemovalBadgeApproval}, принтер этикеток {snap.LabelPrinter}, скрытых разделов {snap.HiddenSections.Count}).", "TARIFF");
        }
    }

    /// <summary>Одни весы на «Старте» бесплатны (то же число, что <c>TariffGate.ScalesFreeCountOnStart</c>).</summary>
    private const int TariffGateScalesFree = 1;

    private enum ReadState { Missing, Ok, Unreadable }

    /// <summary>2026-12-13 (п. 2): Missing — файла нет; Ok — прочитан; Unreadable — файл есть, но занят, обрезан или не разобран (его нельзя ни затирать, ни считать пропавшим).</summary>
    private static ReadState TryRead(string path, out Snapshot? snap)
    {
        snap = null;
        try
        {
            if (!File.Exists(path))
                return ReadState.Missing;
            snap = JsonSerializer.Deserialize<Snapshot>(AtomicFile.ReadWithRetry(path));
            if (snap is not null)
                return ReadState.Ok;
            PosLogger.Log("Схема «Старт»: снимок «как было до обновления» пуст — не перезаписываем, в этом запуске ничего не закрывается.", "WARNING");
            return ReadState.Unreadable;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ReadState.Missing; // исчез между проверкой и чтением
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Схема «Старт»: снимок «как было до обновления» не прочитан ({ex.Message}) — не перезаписываем, в этом запуске ничего не закрывается, повтор при следующем запуске.", "WARNING");
            snap = null;
            return ReadState.Unreadable;
        }
    }

    private static bool TryWrite(string path, Snapshot snap)
    {
        try
        {
            AtomicFile.WriteAllTextWithRetry(path, JsonSerializer.Serialize(snap)); // 2026-12-13 (п. 2): атомарно (временный файл → замена), обрыв не оставит полфайла
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Схема «Старт»: снимок «как было до обновления» не записан: {ex.Message}", "WARNING");
            return false;
        }
    }

    /// <summary>Отметка в user-settings.json «снимок уже брался» (Н-1). Уже есть — ничего не пишем.</summary>
    private static void EnsureMarker(Snapshot snap)
    {
        var prefs = UserPreferences.Instance;
        if (!string.IsNullOrWhiteSpace(prefs.StartSchemeSnapshotAt))
            return;
        prefs.StartSchemeSnapshotAt = snap.TakenAt ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        try { SaveSettings(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Схема «Старт»: отметка «снимок взят» не сохранена ({ex.Message}).", "WARNING"); }
    }

    /// <summary>Как узнать число настроенных весов (label-scales.json): задаёт приложение (<c>ScalesGate.Install</c>); тесты подменяют.</summary>
    public static Func<int>? ScalesCountProbe { get; set; }

    /// <summary>2026-12-13 (Н-3): записать в снимок, сколько весов уже было настроено. Один раз — пока в снимке числа нет; весов больше этого числа без модуля «Этикетки и весы» на «Старте» не получают товары.</summary>
    public static void RecordScalesCount()
    {
        lock (Sync)
        {
            if (EffectiveLocked() is not { ScalesCount: null } snap || ReferenceEquals(snap, ForeignSnap) || ScalesCountProbe is not { } probe) // 2026-12-26 (Б5): только свой снимок
                return;
            try
            {
                snap.ScalesCount = Math.Max(0, probe());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Схема «Старт»: число весов для снимка не прочитано ({ex.Message}).", "WARNING");
                return;
            }
            TryWrite(FilePath(), snap);
        }
    }

    /// <summary>Только для тестов: подменить число весов в снимке в памяти (файл не пишем). Снимок не взят — ничего не делает.</summary>
    internal static void SetScalesCountForTests(int? count)
    {
        lock (Sync)
            if (_snap is not null)
                _snap.ScalesCount = count;
    }

    /// <summary>Сколько весов было настроено до схемы «Старт» (null — не записано или снимок не взят: тогда число не ограничиваем).</summary>
    public static int? ScalesCount => Current?.ScalesCount;

    private static Snapshot? Current
    {
        get { lock (Sync) return EffectiveLocked(); } // 2026-12-26 (Б5): снимок другой компании этого ПК не действует
    }

    // ------------------------------------------------------------------ 2026-12-13 (решение владельца 13.12): 30 дней льготы действующим клиентам «Старта»

    /// <summary>Срок льготы: закрываемые функции действующим клиентам остаются ещё столько дней после первого запуска версии со снимком (последний день — включительно).</summary>
    public const int GraceDays = 30;

    /// <summary>Функции, открытые на срок льготы (одна общая проверка <see cref="GraceOpens"/> вместо условий по окнам): «Ревизия», «Перемещение», «Аналитика склада», «Срок годности», «Архив»,
    /// «Дубли и варианты», «Массовая загрузка», «Сотрудники и доступы», «Проверка цены», «Отложенные чеки» («Отложить»). Остальные платные модули не открываются.</summary>
    public static readonly PaidTool[] GraceTools =
    {
        PaidTool.WhRevision, PaidTool.WhMovements, PaidTool.WhAnalytics, PaidTool.WhExpiry, PaidTool.WhArchive,
        PaidTool.WhDuplicates, PaidTool.WhBulkImport, PaidTool.Employees, PaidTool.PriceCheck, PaidTool.ParkedReceipts,
    };

    /// <summary>Только для тестов: «сегодня» (в бою — системные часы).</summary>
    internal static Func<DateTime>? TodayOverride { get; set; }

    private static DateTime Today => (TodayOverride?.Invoke() ?? DateTime.Now).Date;

    private const string DateFormat = "yyyy-MM-dd";

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text, DateFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.Date : null;

    /// <summary>Поставить дату начала льготы (если её нет — у снимка тестовой сборки это первый запуск этой версии) и обновить «последнюю виденную дату». Новой установке (FreshInstall) льготы нет.
    /// true — снимок изменился, его надо записать. Повторный запуск, переустановка (снимок лежит в Roaming) и перевод часов назад срок не продлевают.</summary>
    private static bool TouchGrace(Snapshot s)
    {
        if (s.FreshInstall)
            return false;
        var today = Today;
        var changed = false;
        if (ParseDate(s.GraceFrom) is null)
        {
            s.GraceFrom = today.ToString(DateFormat, System.Globalization.CultureInfo.InvariantCulture);
            changed = true;
        }
        if (ParseDate(s.LastSeen) is not { } seen || today > seen)
        {
            s.LastSeen = today.ToString(DateFormat, System.Globalization.CultureInfo.InvariantCulture);
            changed = true;
        }
        return changed;
    }

    /// <summary>Последний день льготы (включительно); null — льготы нет (новая установка, снимок не взят или не прочитан).</summary>
    private static DateTime? GraceUntilOf(Snapshot? s) =>
        s is { FreshInstall: false } && ParseDate(s.GraceFrom) is { } from ? from.AddDays(GraceDays) : null;

    /// <summary>Сегодня с поправкой «часы назад»: не раньше последней виденной даты.</summary>
    private static DateTime EffectiveToday(Snapshot s) => ParseDate(s.LastSeen) is { } seen && seen > Today ? seen : Today;

    private static bool GraceActiveOf(Snapshot? s) => GraceUntilOf(s) is { } until && EffectiveToday(s!) <= until;

    /// <summary>Льгота действует сейчас.</summary>
    public static bool GraceActive
    {
        get { lock (Sync) return GraceActiveOf(EffectiveLocked()); }
    }

    /// <summary>Последний день льготы (включительно); null — льготы нет.</summary>
    public static DateTime? GraceUntil
    {
        get { lock (Sync) return GraceUntilOf(EffectiveLocked()); }
    }

    /// <summary>Сколько дней осталось после сегодняшнего (0 — сегодня последний день); null — льготы нет или она закончилась.</summary>
    public static int? GraceDaysLeft
    {
        get
        {
            lock (Sync)
            {
                var s = EffectiveLocked();
                return GraceActiveOf(s) ? (int)(GraceUntilOf(s)!.Value - EffectiveToday(s!)).TotalDays : null;
            }
        }
    }

    /// <summary>Единая проверка льготы: функция из <see cref="GraceTools"/> открыта, пока льгота действует (вызывается из <see cref="PaidTools.IsOpen"/>).</summary>
    public static bool GraceOpens(PaidTool tool) => Array.IndexOf(GraceTools, tool) >= 0 && GraceActive;

    /// <summary>Что из <see cref="GraceTools"/> сейчас закрыто схемой «Старт» и остаётся только благодаря льготе (на «Стандарте», в программе владельца и с купленными модулями — пусто).</summary>
    public static IReadOnlyList<PaidTool> GraceKeptTools() =>
        GraceActive ? GraceTools.Where(t => !PaidTools.IsOpenByScheme(t)).ToList() : new List<PaidTool>();

    /// <summary>Какую плашку «функции ещё работают до …» пора показать: start (после обновления), d7 (осталось не больше 7 дней), d1 (не больше 1 дня); null — нечего показывать или эта уже показана.</summary>
    public static string? NoticeStageDue()
    {
        lock (Sync)
        {
            if (EffectiveLocked() is not { } s || !GraceActiveOf(s) || GraceKeptTools().Count == 0)
                return null;
            var left = GraceDaysLeft ?? 0;
            var stage = left <= 1 ? "d1" : left <= 7 ? "d7" : "start";
            return s.NoticeShown.Contains(stage) ? null : stage;
        }
    }

    /// <summary>Плашку видит только владелец или администратор (кассир ничего подключить не может, и «съедать» плашку ему нельзя).</summary>
    public static string? NoticeStageDueForCurrentUser() => EmployeeAccessGate.CurrentUserIsOwnerOrAdmin() ? NoticeStageDue() : null;

    /// <summary>Отметить плашку показанной (одна и та же стадия второй раз — и в тот же день — не повторяется).</summary>
    public static void MarkNoticeShown(string stage)
    {
        lock (Sync)
        {
            if (EffectiveLocked() is not { } s || ReferenceEquals(s, ForeignSnap) || s.NoticeShown.Contains(stage))
                return;
            s.NoticeShown.Add(stage);
            TryWrite(FilePath(), s);
        }
    }

    public static string NoticeTitle => Tr.T("Функции «Старта» ещё работают", "«Старт» функциялары дагы иштейт", "Start-plan features still work", "Start tarifesi özellikleri hâlâ çalışıyor", "Start tarifi funksiyalari hali ishlaydi");

    /// <summary>Текст плашки: какие функции и до какой даты остаются (без цен).</summary>
    public static string NoticeText()
    {
        var until = GraceUntil ?? Today;
        var left = GraceDaysLeft ?? 0;
        var names = string.Join(", ", GraceKeptTools().Select(PaidTools.Name));
        var date = until.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return Tr.T(
            $"Тариф «Старт» стал минимальным. Эти функции остаются у вас до {date} (осталось дней: {left}): {names}. После этой даты они станут платными — подключить их можно в Маркетплейсе.",
            $"«Старт» тарифи минималдуу болду. Бул функциялар сизде {date} чейин сакталат (калган күн: {left}): {names}. Андан кийин алар акы төлөнүүчү болот — аларды Маркетплейстен туташтырсаңыз болот.",
            $"The Start plan is now minimal. These features stay available until {date} (days left: {left}): {names}. After that they become paid — you can connect them in the Marketplace.",
            $"Start tarifesi artık minimum. Bu özellikler {date} tarihine kadar sizde kalır (kalan gün: {left}): {names}. Sonrasında ücretli olur — Marketplace'ten bağlayabilirsiniz.",
            $"Start tarifi endi minimal. Bu funksiyalar {date} gacha sizda qoladi (qolgan kunlar: {left}): {names}. Shundan keyin ular pullik bo'ladi — ularni Marketpleysda ulash mumkin.");
    }

    public static string NoticeConnectText => Tr.T("В Маркетплейс", "Маркетплейске", "Open Marketplace", "Marketplace'e git", "Marketpleysga");
    public static string NoticeCloseText => Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish");

    // Признаки «было до схемы»: снимок не взят — отвечаем «да» (прежнее правило по живому значению, клиента не обижаем).
    public static bool CustomerDisplay => Current?.CustomerDisplay ?? true;
    public static bool BlindCashCount => Current?.BlindCashCount ?? true;
    public static bool RevisionBlind => Current?.RevisionBlind ?? true;
    public static bool AskCartRemovalReason => Current?.AskCartRemovalReason ?? true;
    public static bool RemovalBadgeApproval => Current?.RemovalBadgeApproval ?? true;
    public static bool LabelPrinter => Current?.LabelPrinter ?? true;

    /// <summary>Раздел меню был скрыт до схемы «Старт»: скрытие продолжает действовать, даже если «Разделы меню» не куплены (С-2). Снимок не взят — «нет» (прежнее поведение).</summary>
    public static bool HiddenKept(string key) =>
        Current is { } s ? s.HiddenSections.Contains(key, StringComparer.OrdinalIgnoreCase) : Unavailable; // 2026-12-13: снимок не прочитан — скрытое не возвращаем кассиру

    /// <summary>Касса стояла до схемы «Старт»: «Выгрузка в 1С» и «Перенос данных» у неё были и не закрываются (С-3). Новая установка и снимок не взят — «нет».</summary>
    public static bool Legacy => Current is { } s ? !s.FreshInstall : Unavailable; // 2026-12-13: снимок не прочитан — «Выгрузка в 1С» и «Перенос данных» не закрываем

    /// <summary>Инструмент был у клиента до схемы и остаётся без покупки (сейчас — «Выгрузка в 1С» и «Перенос данных»).</summary>
    public static bool KeptTool(PaidTool tool) => tool is PaidTool.Export1C or PaidTool.DataTransfer && Legacy;
}
