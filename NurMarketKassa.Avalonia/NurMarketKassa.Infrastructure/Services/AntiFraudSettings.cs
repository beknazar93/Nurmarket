using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-11-05 (волна 2-Б, функции 2, 12 и 8 из docs/Отчеты/Поиск решений на GitHub и GitLab — функции магазина): настройки «Подозрительных операций»
// (антифрод), «Права кассира по действиям + PIN старшего» и «Электронного чека через Telegram-бот». Идеи: exception-based reporting, Odoo/OCA pos_user_restriction;
// код свой. Файл ОДИН на компьютер и общий для кассы и программы владельца (%LOCALAPPDATA%\NurMarketKassa\antifraud-settings.json) — владелец задаёт пороги в
// своей программе, касса применяет их сразу. По умолчанию всё выключено: касса ведёт себя как раньше. Денег файл не содержит.

/// <summary>Правила «Подозрительных операций»: что считать подозрительным и какие пороги.</summary>
public sealed class FraudRules
{
    /// <summary>Вести журнал подозрительных операций и считать баллы кассиров.</summary>
    public bool Enabled { get; set; }

    /// <summary>Сообщать владельцу в Telegram о каждом срабатывании (тихие часы — ниже, накопленное уходит утром).</summary>
    public bool Telegram { get; set; } = true;

    public bool Removal { get; set; } = true;
    /// <summary>Строка убрана из чека на сумму не меньше N сом.</summary>
    public double RemovalAmount { get; set; } = 500;

    public bool RemovalMany { get; set; } = true;
    /// <summary>За одну смену убрано из чека строк больше K.</summary>
    public int RemovalPerShift { get; set; } = 10;

    public bool Return { get; set; } = true;
    /// <summary>Возврат на сумму не меньше N сом.</summary>
    public double ReturnAmount { get; set; } = 2000;

    /// <summary>Возврат без чека (по номеру чека не найден) — всегда подозрительный.</summary>
    public bool ReturnNoReceipt { get; set; } = true;

    public bool Discount { get; set; } = true;
    /// <summary>Скидка не меньше X % (на строку или на весь чек).</summary>
    public double DiscountPercent { get; set; } = 20;

    /// <summary>Цена ниже закупки (продажа в убыток).</summary>
    public bool BelowCost { get; set; } = true;

    public bool Shortage { get; set; } = true;
    /// <summary>Недостача при закрытии смены не меньше N сом.</summary>
    public double ShortageAmount { get; set; } = 300;

    /// <summary>Тихие часы для сообщений в Telegram: с этого часа до другого (через полночь тоже).</summary>
    public int QuietFromHour { get; set; } = 22;
    public int QuietToHour { get; set; } = 8;

    // ───── 2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.1 и решения владельца 18.12): правила модуля «ИИ-контроль кассы». Работают только при подключённом модуле (AiCashControlFeature).

    /// <summary>В Telegram сразу уходит только важное (недостача, возврат без чека от порога); остальное — одной утренней сводкой. У новой установки включено (мягкие пороги), у прежних клиентов — нет.</summary>
    public bool InstantCriticalOnly { get; set; }

    /// <summary>Чек отменён после оплаты (закрыт без отправки на сервер) — любой.</summary>
    public bool VoidAfterPay { get; set; } = true;

    /// <summary>Возврат того же чека не позже N минут после продажи.</summary>
    public bool ReturnSoon { get; set; } = true;
    public int ReturnSoonMinutes { get; set; } = 30;

    /// <summary>Возврат наличными по чеку, оплаченному картой/QR.</summary>
    public bool ReturnCashForCard { get; set; } = true;

    /// <summary>Ящик открыт без продажи больше N раз за смену.</summary>
    public bool DrawerNoSale { get; set; } = true;
    public int DrawerPerShift { get; set; } = 3;

    /// <summary>Ручных цен за смену больше N.</summary>
    public bool ManualPriceOften { get; set; } = true;
    public int ManualPricePerShift { get; set; } = 5;

    /// <summary>Скидки/бонусы одному клиенту больше N раз за неделю у одного кассира.</summary>
    public bool SameClientDiscount { get; set; } = true;
    public int SameClientPerWeek { get; set; } = 3;

    /// <summary>Продажа вне рабочего времени магазина: с часа WorkFromHour до WorkToHour (через полночь тоже). По умолчанию выключено — часы работы магазина касса не знает.</summary>
    public bool OffHoursSale { get; set; }
    public int WorkFromHour { get; set; } = 8;
    public int WorkToHour { get; set; } = 22;

    /// <summary>Наличные не сошлись (расхождение не меньше CashMismatchAmount) N смен подряд — тревога.</summary>
    public bool CashMismatch { get; set; } = true;
    public double CashMismatchAmount { get; set; } = 300;
    public int CashMismatchSeries { get; set; } = 3;
}

/// <summary>Действия кассира, которые можно закрыть PIN-кодом владельца/старшего.</summary>
public enum GuardAction
{
    Discount,
    Return,
    ManualPrice,
    RemovalAfterRing,
    OpenDrawer,
    ShiftShortage,
    /// <summary>2026-12-25 (модуль «Касса Плюс»): обход запрета продажи по часам PIN-ом владельца/администратора (запись в журнал; в правилах «PIN старшего» не участвует).</summary>
    SaleRestriction,
}

/// <summary>Правила «спросить PIN старшего». Выключено = как раньше (никаких вопросов).</summary>
public sealed class ActionGuardRules
{
    public bool Enabled { get; set; }

    public bool Discount { get; set; } = true;
    /// <summary>Скидка выше X % — спросить PIN.</summary>
    public double DiscountPercent { get; set; } = 10;

    public bool Return { get; set; } = true;
    /// <summary>Возврат на сумму от N сом — спросить PIN (0 — любой возврат).</summary>
    public double ReturnAmount { get; set; }

    public bool ManualPrice { get; set; }

    public bool RemovalAfterRing { get; set; }
    /// <summary>Удаление строки после пробития на сумму от N сом — спросить PIN.</summary>
    public double RemovalAmount { get; set; } = 500;

    public bool OpenDrawer { get; set; }

    /// <summary>2026-12-18 (ТЗ «ИИ-контроль кассы», п. 3.4.3): кассиры, которым PIN старшего нужен на возврат, удаление после пробития и скидку — точечно, даже когда общая защита выключена.
    /// Владелец включает кнопкой «Включить PIN этому кассиру» в окне «Контроль кассы» (имя как у кассира в журнале).</summary>
    public List<string> PinCashiers { get; set; } = new();

    public bool ShiftShortage { get; set; } = true;
    /// <summary>Закрытие смены с недостачей от N сом — спросить PIN.</summary>
    public double ShortageAmount { get; set; } = 300;
}

/// <summary>Электронный чек через Telegram-бот магазина.</summary>
public sealed class TelegramReceiptRules
{
    /// <summary>Касса сама шлёт чек клиенту, который привязал телефон к боту (кнопка Start + «Подтвердить номер»).</summary>
    public bool Enabled { get; set; }
    /// <summary>Шлёт ли касса баланс бонусов вместе с чеком.</summary>
    public bool Bonus { get; set; } = true;
    /// <summary>QR «Чеки и бонусы в Telegram» на экране покупателя.</summary>
    public bool QrOnCustomerDisplay { get; set; } = true;
    /// <summary>Две строки со ссылкой на бота в конце печатного чека (по умолчанию выключено: бумага как раньше).</summary>
    public bool LinkOnPaper { get; set; }
}

public sealed class AntiFraudData
{
    public FraudRules Fraud { get; set; } = new();
    public ActionGuardRules Guard { get; set; } = new();
    public TelegramReceiptRules Receipts { get; set; } = new();

    public void Normalize()
    {
        Fraud ??= new();
        Guard ??= new();
        Receipts ??= new();
        var f = Fraud;
        f.RemovalAmount = Clean(f.RemovalAmount, 500);
        f.ReturnAmount = Clean(f.ReturnAmount, 2000);
        f.ShortageAmount = Clean(f.ShortageAmount, 300);
        f.DiscountPercent = Math.Clamp(double.IsFinite(f.DiscountPercent) ? f.DiscountPercent : 20, 0, 100);
        f.RemovalPerShift = Math.Clamp(f.RemovalPerShift, 1, 1000);
        f.QuietFromHour = Math.Clamp(f.QuietFromHour, 0, 23);
        f.QuietToHour = Math.Clamp(f.QuietToHour, 0, 23);
        f.ReturnSoonMinutes = Math.Clamp(f.ReturnSoonMinutes, 1, 24 * 60);
        f.DrawerPerShift = Math.Clamp(f.DrawerPerShift, 1, 1000);
        f.ManualPricePerShift = Math.Clamp(f.ManualPricePerShift, 1, 1000);
        f.SameClientPerWeek = Math.Clamp(f.SameClientPerWeek, 1, 1000);
        f.WorkFromHour = Math.Clamp(f.WorkFromHour, 0, 23);
        f.WorkToHour = Math.Clamp(f.WorkToHour, 0, 23);
        f.CashMismatchAmount = Clean(f.CashMismatchAmount, 300);
        f.CashMismatchSeries = Math.Clamp(f.CashMismatchSeries, 2, 30);
        var g = Guard;
        g.DiscountPercent = Math.Clamp(double.IsFinite(g.DiscountPercent) ? g.DiscountPercent : 10, 0, 100);
        g.ReturnAmount = Clean(g.ReturnAmount, 0);
        g.RemovalAmount = Clean(g.RemovalAmount, 500);
        g.ShortageAmount = Clean(g.ShortageAmount, 300);
        g.PinCashiers = (g.PinCashiers ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>2026-12-18 (решение владельца 18.12: «включать сразу с мягкими порогами»): настройки новой установки — журнал и Telegram включены, пороги мягкие, сообщение сразу только про важное
    /// (недостача, возврат без чека от порога), остальное — утренней сводкой. PIN-блокировки не включаются. Существующим клиентам не применяется (см. <see cref="AntiFraudSettingsStore.SeedForFreshInstall"/>).</summary>
    public static AntiFraudData SoftDefaults()
    {
        var d = new AntiFraudData();
        var f = d.Fraud;
        f.Enabled = true;
        f.Telegram = true;
        f.InstantCriticalOnly = true;
        f.RemovalAmount = 1000;
        f.RemovalPerShift = 15;
        f.ReturnAmount = 3000;
        f.DiscountPercent = 30;
        f.ShortageAmount = 500;
        f.CashMismatchAmount = 500;
        d.Normalize();
        return d;
    }

    private static double Clean(double value, double fallback) => double.IsFinite(value) ? Math.Max(0, value) : fallback;
}

/// <summary>Хранилище настроек: один файл на компьютер, общий для кассы и владельца. Перечитывается, если другая программа его изменила.</summary>
public static class AntiFraudSettingsStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static AntiFraudData? _current;
    private static DateTime _readStamp;
    // 2026-11-06 (аудит №5, Л5-10): последнее чтение файла не удалось (занят антивирусом, нет доступа). Прежние настройки НЕ сбрасываются на «всё выключено»,
    // файл не переименовывается и поверх него ничего не пишется, пока он не прочитается.
    private static bool _readFailed;

    /// <summary>Только для тестов: другая папка вместо %LOCALAPPDATA%\NurMarketKassa.</summary>
    public static string? DataDirOverride { get; set; }

    public static event Action? Changed;

    internal static string Folder => DataDirOverride ?? AppPaths.KassaLocal;

    private static string FilePath => Path.Combine(Folder, "antifraud-settings.json");

    public static AntiFraudData Current
    {
        get
        {
            lock (Gate)
            {
                var stamp = StampOf(FilePath);
                if (_current is null || stamp != _readStamp || _readFailed)
                {
                    var fresh = Read();
                    if (!_readFailed || _current is null)
                        _current = fresh; // сбой чтения и есть прежние настройки — остаются они (Л5-10)
                    if (!_readFailed)
                        _readStamp = stamp;
                }
                return _current;
            }
        }
    }

    public static void Update(Action<AntiFraudData> change)
    {
        var switchedOff = new List<string>(); // 2026-11-06: В3 — какие защиты этим изменением выключены (пишется в журнал антифрода после записи файла)
        lock (Gate)
        {
            var data = Current;
            if (_readFailed)
            {
                // 2026-11-06 (Л5-10): файл не прочитан — записать «изменённые умолчания» поверх настоящих правил защиты нельзя.
                PosLogger.Log("Антифрод: файл настроек сейчас не читается — изменение не записано, повторите позже.", "WARNING");
                return;
            }
            var guardWas = data.Guard.Enabled;
            var fraudWas = data.Fraud.Enabled;
            change(data);
            data.Normalize();
            if (guardWas && !data.Guard.Enabled)
                switchedOff.Add(FraudMonitor.ProtectionGuard);
            if (fraudWas && !data.Fraud.Enabled)
                switchedOff.Add(FraudMonitor.ProtectionFraud);
            try
            {
                Directory.CreateDirectory(Folder);
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(data, Json));
                _readStamp = StampOf(FilePath);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Антифрод: настройки не записаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        }
        foreach (var protection in switchedOff)
            FraudMonitor.OnProtectionOff(protection);
        try { Changed?.Invoke(); } catch { /* подписчик окна — не повод ломать запись */ }
    }

    /// <summary>2026-12-18 (решение владельца 18.12): новая установка — файла настроек антифрода нет и программа запущена впервые (нет user-settings.json) — записывает мягкие пороги с включённым контролем.
    /// Обновление прежнего клиента (настройки программы уже были) и любой существующий файл антифрода не трогаются: «обновление не трогает настройки клиентов». true — записано.
    /// <paramref name="freshInstall"/> — <c>!UserPreferences.SettingsFileExistedAtLoad</c>; <paramref name="settingsUnread"/> — файл настроек не прочитался (тогда не угадываем).</summary>
    public static bool SeedForFreshInstall(bool freshInstall, bool settingsUnread)
    {
        try
        {
            if (!freshInstall || settingsUnread || File.Exists(FilePath))
                return false;
            // Программа владельца ставится на ПК с уже работающей кассой — у такого клиента настроек антифрода не было, и включать ему контроль нельзя.
            if (AppMode.IsOwner && File.Exists(Path.Combine(AppPaths.Roaming, "NurMarketKassa", "user-settings.json")))
                return false;
            lock (Gate)
            {
                if (File.Exists(FilePath))
                    return false;
                Directory.CreateDirectory(Folder);
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(AntiFraudData.SoftDefaults(), Json));
                _current = null;
                _readStamp = default;
            }
            PosLogger.Log("Антифрод: новая установка — контроль включён с мягкими порогами (удаление от 1000 сом, возврат от 3000, скидка от 30 %, недостача от 500), PIN не включён.", "INFO");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: мягкие пороги новой установки не записаны ({ex.GetType().Name}).", "WARNING");
            return false;
        }
    }

    /// <summary>Тесты: сбросить кеш.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _current = null;
            _readStamp = default;
        }
    }

    private static DateTime StampOf(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default; }
        catch (Exception) { return default; }
    }

    private static AntiFraudData Read()
    {
        _readFailed = false;
        try
        {
            if (File.Exists(FilePath))
            {
                var r = AtomicFile.TryRead(FilePath, attempts: 2, pauseMs: 50);
                if (r.Status == AtomicFile.ReadStatus.Unreadable)
                {
                    // 2026-11-06 (аудит №5, Л5-10): файл занят/недоступен — это не «правил нет». Берём прежние настройки; если их нет — копию .bak (прошлая запись);
                    // и только если нет ничего — безопасный режим (PIN старшего включён), а не «всё выключено».
                    _readFailed = true;
                    if (_current is not null)
                        return _current;
                    PosLogger.Log("Антифрод: файл настроек занят и не прочитан — взяты прежние правила (копия .bak) или безопасный режим.", "WARNING");
                    if (r.Text is { } bakText && JsonSerializer.Deserialize<AntiFraudData>(bakText, Json) is { } fromBak)
                    {
                        fromBak.Normalize();
                        return fromBak;
                    }
                    return SafeDefaults();
                }
                var data = JsonSerializer.Deserialize<AntiFraudData>(r.Text ?? "{}", Json) ?? new AntiFraudData();
                data.Normalize();
                return data;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: файл настроек не прочитан ({ex.GetType().Name}) — взяты умолчания (всё выключено).", "WARNING");
        }
        var fresh = new AntiFraudData();
        fresh.Normalize();
        return fresh;
    }

    /// <summary>2026-11-06 (аудит №5, Л5-10): настройки при сбое чтения, когда прежних нет вовсе: PIN старшего включён (скидка, возврат, недостача по умолчанию).</summary>
    internal static AntiFraudData SafeDefaults()
    {
        var safe = new AntiFraudData();
        safe.Guard.Enabled = true;
        safe.Normalize();
        return safe;
    }
}
