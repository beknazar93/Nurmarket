using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», исполнители A и B): настройки модуля — СВОЙ набор, отдельный файл procurement-settings.json в %LOCALAPPDATA%\NurMarketKassa
// (общий для кассы и программы владельца, как shop-automation.json). Прежние настройки «Рекомендуемого заказа» и ShopAutomationData не меняются
// (правило «обновление не трогает настройки»): срок поставки, мин. сумма, упаковка и мин. партия по-прежнему берутся из ShopAutomationData,
// а новые поля — «заказываю раз в X дней», срок годности товара, сезонные коэффициенты и пороги цен — только здесь. Денег и секретов файл не содержит.

/// <summary>Ручной сезонный коэффициент на даты: категория (пусто — все товары), с месяца/дня по месяц/день (включительно, можно через Новый год), множитель 0,1…5.</summary>
public sealed class SeasonRule
{
    public string Category { get; set; } = "";
    public int FromMonth { get; set; } = 1;
    public int FromDay { get; set; } = 1;
    public int ToMonth { get; set; } = 12;
    public int ToDay { get; set; } = 31;
    public double Factor { get; set; } = 1;
    public string Note { get; set; } = "";

    public bool Applies(DateTime date, string? category)
    {
        if (Category.Trim().Length > 0 && !string.Equals(Category.Trim(), (category ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        var from = FromMonth * 100 + FromDay;
        var to = ToMonth * 100 + ToDay;
        var d = date.Month * 100 + date.Day;
        return from <= to ? d >= from && d <= to : d >= from || d <= to; // «25.12 — 10.01»
    }
}

public sealed class ProcurementSettings
{
    // ---- расчёт потребности (ТЗ п. 2)
    /// <summary>Период продаж для скорости, дней: 14 / 28 / 56 (по умолчанию 28).</summary>
    public int PeriodDays { get; set; } = 28;
    /// <summary>Интервал заказа у поставщика, если для него не задан свой («заказываю раз в 7 дней»).</summary>
    public int DefaultOrderEveryDays { get; set; } = 7;
    /// <summary>Страховой запас, дней (до умножения на множитель класса ABC×XYZ; без класса — как есть).</summary>
    public double SafetyDays { get; set; } = 2;
    /// <summary>Утренний автоматический сбор черновиков (включает владелец).</summary>
    public bool MorningCollect { get; set; }
    /// <summary>Поставщик → «заказываю раз в X дней» (1…90).</summary>
    public Dictionary<string, int> SupplierOrderEveryDays { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Товар → срок годности, дней (1…3650). Нет записи — берутся партии склада или оценка по категории.</summary>
    public Dictionary<string, int> ProductShelfLifeDays { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SeasonRule> SeasonRules { get; set; } = new();

    // ---- закупочные цены (ТЗ п. 3)
    /// <summary>Порог роста закупочной цены, % (3…50; по умолчанию 10) и минимальная прибавка в сомах (по умолчанию 5).</summary>
    public double RisePercent { get; set; } = 10;
    public double RiseMinSum { get; set; } = 5;
    /// <summary>«Ползучий» рост: не меньше стольких повышений за CreepDays дней и всего не меньше CreepPercent %.</summary>
    public int CreepCount { get; set; } = 3;
    public double CreepPercent { get; set; } = 15;
    public int CreepDays { get; set; } = 90;
    /// <summary>Перенос к другому поставщику: экономия не меньше % и не меньше суммы (оба условия).</summary>
    public double MovePercent { get; set; } = 3;
    public double MoveMinSum { get; set; } = 100;
    /// <summary>Цена из прихода годна для сравнения столько дней; цена, вписанная вручную (ответ на «Спросить цены»), — ManualPriceDays.</summary>
    public int PriceFreshDays { get; set; } = 60;
    public int ManualPriceDays { get; set; } = 30;
    /// <summary>Какой запас по сроку поставки допустим при переносе: срок другого поставщика ≤ срок текущего + это число дней.</summary>
    public int MoveLeadSlackDays { get; set; } = 2;

    public ProcurementSettings Clone() => JsonSerializer.Deserialize<ProcurementSettings>(JsonSerializer.Serialize(this)) ?? new ProcurementSettings();

    /// <summary>Приводит значения к допустимым (после чтения файла и перед записью).</summary>
    public void Normalize()
    {
        PeriodDays = PeriodDays is 14 or 28 or 56 ? PeriodDays : 28;
        DefaultOrderEveryDays = Math.Clamp(DefaultOrderEveryDays, 1, 90);
        SafetyDays = Math.Clamp(Fin(SafetyDays, 2), 0, 30);
        SupplierOrderEveryDays = new Dictionary<string, int>((SupplierOrderEveryDays ?? new()).Where(p => p.Key.Length > 0)
            .ToDictionary(p => p.Key, p => Math.Clamp(p.Value, 1, 90)), StringComparer.OrdinalIgnoreCase);
        ProductShelfLifeDays = new Dictionary<string, int>((ProductShelfLifeDays ?? new()).Where(p => p.Key.Length > 0 && p.Value > 0)
            .ToDictionary(p => p.Key, p => Math.Clamp(p.Value, 1, 3650)), StringComparer.OrdinalIgnoreCase);
        SeasonRules = (SeasonRules ?? new()).Where(r => r is not null).ToList();
        foreach (var r in SeasonRules)
        {
            r.FromMonth = Math.Clamp(r.FromMonth, 1, 12);
            r.ToMonth = Math.Clamp(r.ToMonth, 1, 12);
            r.FromDay = Math.Clamp(r.FromDay, 1, 31);
            r.ToDay = Math.Clamp(r.ToDay, 1, 31);
            r.Factor = Math.Clamp(Fin(r.Factor, 1), 0.1, 5);
            r.Category ??= "";
        }
        RisePercent = Math.Clamp(Fin(RisePercent, 10), 3, 50);
        RiseMinSum = Math.Max(0, Fin(RiseMinSum, 5));
        CreepCount = Math.Clamp(CreepCount, 2, 10);
        CreepPercent = Math.Clamp(Fin(CreepPercent, 15), 3, 100);
        CreepDays = Math.Clamp(CreepDays, 30, 180);
        MovePercent = Math.Clamp(Fin(MovePercent, 3), 0, 50);
        MoveMinSum = Math.Max(0, Fin(MoveMinSum, 100));
        PriceFreshDays = Math.Clamp(PriceFreshDays, 7, 180);
        ManualPriceDays = Math.Clamp(ManualPriceDays, 1, 180);
        MoveLeadSlackDays = Math.Clamp(MoveLeadSlackDays, 0, 30);
    }

    private static double Fin(double v, double fallback) => double.IsFinite(v) ? v : fallback;

    /// <summary>«Заказываю раз в X дней» для поставщика (нет своего — общий).</summary>
    public int OrderEveryOf(string? supplierId) =>
        !string.IsNullOrEmpty(supplierId) && SupplierOrderEveryDays.TryGetValue(supplierId, out var c) && c > 0 ? c : DefaultOrderEveryDays;
}

/// <summary>Файл procurement-settings.json. Не читается — умолчания; испорченный откладывается рядом (.bad-…). Запись атомарная. Только этот ПК.</summary>
public static class ProcurementSettingsStore
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Стенд/тесты: своя папка вместо %LOCALAPPDATA%\NurMarketKassa.</summary>
    public static string? DataDirOverride { get; set; }

    private static string Dir => DataDirOverride ?? AppPaths.KassaLocal;
    private static string FilePath => Path.Combine(Dir, "procurement-settings.json");

    public static ProcurementSettings Load()
    {
        lock (Gate)
        {
            try
            {
                if (AtomicFile.ReadAllText(FilePath) is { } text && JsonSerializer.Deserialize<ProcurementSettings>(text) is { } s)
                {
                    s.Normalize();
                    return s;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-закупщик: настройки не прочитаны ({ex.Message}) — взяты умолчания.", "WARNING");
            }
            var fresh = new ProcurementSettings();
            fresh.Normalize();
            return fresh;
        }
    }

    public static void Save(ProcurementSettings settings)
    {
        lock (Gate)
        {
            try
            {
                settings.Normalize();
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-закупщик: настройки не записаны ({ex.Message}).", "WARNING");
            }
        }
    }
}
