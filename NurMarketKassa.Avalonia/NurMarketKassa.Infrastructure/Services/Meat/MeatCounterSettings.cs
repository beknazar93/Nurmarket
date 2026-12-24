using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М2/М3/М4): настройки модуля. Хранятся файлом <c>meat-settings.{компания}.json</c> рядом с данными кассы (AppPaths), схему базы не трогаем.</summary>
public sealed class MeatCounterSettingsData
{
    /// <summary>Кнопки суммы в окне «Взвесить» («По сумме»), сом. По умолчанию 100 / 300 / 500 / 1000 / 2000.</summary>
    public List<decimal> AmountPresets { get; set; } = new(MeatCounterSettings.DefaultAmountPresets);

    /// <summary>Быстрые веса, кг (для окна настроек владельца; окно «Взвесить» в режиме «По весу» остаётся со своими кнопками 0,1 / 0,5 / 1 / 2 / 5).</summary>
    public List<decimal> WeightPresets { get; set; } = new(MeatCounterSettings.DefaultWeightPresets);

    /// <summary>Категории, которые владелец отметил «мясными» (отчёт «Мясо»). Пусто — владелец ещё не выбрал: ничего не угадываем.</summary>
    public List<string> MeatCategories { get; set; } = new();

    /// <summary>Полоса «Окупаемость» над каталогом скрыта для всей компании (2026-12-20: переключатель в настройках модуля у владельца, а не кнопка кассира).</summary>
    public bool PaybackHidden { get; set; }

    /// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 1): свои виды туш владельца («Другое» со своим текстом) — создаются один раз, потом выбираются из списка в окне «Новая туша».
    /// Хранятся локально у владельца (сервер вида туши не знает — он кладётся в начало title).</summary>
    public List<string> CarcassKinds { get; set; } = new();
}

/// <summary>
/// 2026-12-20: чтение и запись настроек модуля «Мясной отдел». Публичный API простой и стабильный: <see cref="Current"/> (копия для чтения), <see cref="Update"/>, <see cref="AmountPresets"/>,
/// <see cref="PaybackHidden"/>, событие <see cref="Changed"/>. Без модуля пресеты суммы не показываются (<see cref="MeatCounterFeature.IsAvailable"/> проверяет вызывающий — см. <see cref="ActiveAmountPresets"/>).
/// </summary>
public static class MeatCounterSettings
{
    public const int MaxPresets = 6;
    public const decimal MaxAmountPreset = 100_000m;
    public const decimal MaxWeightPreset = 1_000m;

    public static readonly decimal[] DefaultAmountPresets = { 100m, 300m, 500m, 1000m, 2000m };
    public static readonly decimal[] DefaultWeightPresets = { 0.1m, 0.5m, 1m, 2m, 5m };

    private static readonly object Gate = new();
    private static MeatCounterSettingsData? _cache;
    private static string? _cacheCompany;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>Только для тестов: код компании вместо реального (null — из CompanyInfoService).</summary>
    public static string? CompanyIdOverride { get; set; }

    /// <summary>Только для тестов: папка вместо AppPaths.KassaRoaming.</summary>
    public static string? DirOverride { get; set; }

    /// <summary>Настройки изменились (записаны) — полосы и окна могут перерисоваться.</summary>
    public static event Action? Changed;

    internal static string CurrentCompany()
    {
        var raw = CompanyIdOverride ?? CompanyInfoService.LastCompany?.Id ?? "";
        var chars = raw.Trim().Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
        return chars.Length == 0 ? "default" : new string(chars);
    }

    internal static string CompanyFile(string prefix) =>
        Path.Combine(DirOverride ?? AppPaths.KassaRoaming, $"{prefix}.{CurrentCompany()}.json");

    public static string FilePath => CompanyFile("meat-settings");

    /// <summary>Копия текущих настроек (изменения копии на файл не влияют — для записи есть <see cref="Update"/>).</summary>
    public static MeatCounterSettingsData Current
    {
        get
        {
            lock (Gate)
                return Clone(Ensure());
        }
    }

    /// <summary>Кнопки суммы для окна «Взвесить»: пусто, если модуль выключен (тогда окно — как раньше).</summary>
    public static IReadOnlyList<decimal> ActiveAmountPresets => MeatCounterFeature.IsAvailable ? AmountPresets : Array.Empty<decimal>();

    public static IReadOnlyList<decimal> AmountPresets
    {
        get
        {
            lock (Gate)
                return Ensure().AmountPresets.ToArray();
        }
    }

    /// <summary>2026-12-20: полоса «Окупаемость» скрыта для всей компании (постоянно). Переключает владелец в настройках модуля; кнопка «✕» у кассира прячет полосу только до перезапуска кассы и сюда не пишет.
    /// Запись — файл настроек + событие <see cref="Changed"/> (полосы перерисуются); при сбое записи значение не меняется (причину даёт <see cref="SetPaybackHidden"/>).</summary>
    public static bool PaybackHidden
    {
        get
        {
            lock (Gate)
                return Ensure().PaybackHidden;
        }
        set
        {
            if (PaybackHidden != value)
                SetPaybackHidden(value);
        }
    }

    /// <summary>Изменить и записать настройки. null — записано, иначе причина отказа на языке интерфейса.</summary>
    public static string? Update(Action<MeatCounterSettingsData> change)
    {
        MeatCounterSettingsData next;
        lock (Gate)
        {
            next = Clone(Ensure());
            change(next);
            Normalize(next);
            try
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, JsonSerializer.Serialize(next, Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PosLogger.Log($"Мясной отдел: настройки не записаны ({ex.Message}).", "WARNING");
                return Tr.T("Не удалось записать настройки. Повторите.", "Жөндөөлөрдү жазуу мүмкүн болгон жок. Кайра аракет кылыңыз.", "Could not save the settings. Try again.", "Ayarlar kaydedilemedi. Tekrar deneyin.", "Sozlamalarni saqlab bo'lmadi. Qayta urinib ko'ring.");
            }
            _cache = next;
            _cacheCompany = CurrentCompany();
        }
        Changed?.Invoke();
        return null;
    }

    public static string? SetPaybackHidden(bool hidden) => Update(d => d.PaybackHidden = hidden);

    public const int MaxCarcassKinds = 30;

    /// <summary>2026-12-22: свои виды туш (по алфавиту).</summary>
    public static IReadOnlyList<string> CarcassKinds
    {
        get
        {
            lock (Gate)
                return Ensure().CarcassKinds.ToArray();
        }
    }

    /// <summary>2026-12-22: запомнить свой вид туши (пусто, повтор или совпадение со встроенным видом — ничего не пишется). null — записано или не нужно, иначе причина.</summary>
    public static string? RememberCarcassKind(string? text)
    {
        var t = NurMarketKassa.Services.CarcassKinds.CleanName(text);
        if (t.Length == 0 || CarcassKinds.Contains(t, StringComparer.CurrentCultureIgnoreCase)
            || NurMarketKassa.Services.CarcassKinds.Codes.Any(c => string.Equals(CarcassTexts.KindLabel(c), t, StringComparison.CurrentCultureIgnoreCase)))
            return null;
        return Update(d => d.CarcassKinds.Add(t));
    }

    /// <summary>Разбор строки владельца «100 300 500, 1000; 2000»: числа через пробел/запятую/точку с запятой. Лишнее и нули отбрасываются, повторы убираются, не больше <see cref="MaxPresets"/>, по возрастанию.
    /// Дробная часть — только если <paramref name="allowFraction"/> (веса: «0,5»); тогда разделитель значений — пробел или «;».</summary>
    public static List<decimal> ParsePresets(string? text, bool allowFraction, decimal max)
    {
        var parts = (text ?? "").Split(allowFraction ? new[] { ' ', ';', '\t', '\n' } : new[] { ' ', ';', ',', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<decimal>();
        foreach (var part in parts)
            if (decimal.TryParse(part.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                result.Add(value);
        return NormalizeList(result, allowFraction, max);
    }

    internal static List<decimal> NormalizeList(IEnumerable<decimal>? values, bool allowFraction, decimal max)
    {
        var list = new List<decimal>();
        foreach (var raw in values ?? Array.Empty<decimal>())
        {
            var v = allowFraction ? Math.Round(raw, 3, MidpointRounding.AwayFromZero) : Math.Round(raw, 0, MidpointRounding.AwayFromZero);
            if (v > 0m && v <= max && !list.Contains(v))
                list.Add(v);
        }
        list.Sort();
        if (list.Count > MaxPresets)
            list.RemoveRange(MaxPresets, list.Count - MaxPresets);
        return list;
    }

    /// <summary>Сбросить кеш в памяти (тесты, смена компании).</summary>
    public static void ResetForTests()
    {
        lock (Gate)
        {
            _cache = null;
            _cacheCompany = null;
        }
        CompanyIdOverride = null;
        DirOverride = null;
        Changed = null;
    }

    private static MeatCounterSettingsData Ensure()
    {
        var company = CurrentCompany();
        if (_cache is not null && _cacheCompany == company)
            return _cache;
        _cache = Read();
        _cacheCompany = company;
        return _cache;
    }

    private static MeatCounterSettingsData Read()
    {
        try
        {
            var text = AtomicFile.ReadAllText(FilePath, t => Parse(t) is not null);
            if (text is not null && Parse(text) is { } data)
                return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Мясной отдел: настройки не прочитаны ({ex.Message}) — значения по умолчанию.", "WARNING");
        }
        return new MeatCounterSettingsData();
    }

    internal static MeatCounterSettingsData? Parse(string text)
    {
        try
        {
            var data = JsonSerializer.Deserialize<MeatCounterSettingsData>(text, Json);
            if (data is null)
                return null;
            Normalize(data);
            return data;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Normalize(MeatCounterSettingsData d)
    {
        d.AmountPresets = NormalizeList(d.AmountPresets, false, MaxAmountPreset);
        if (d.AmountPresets.Count == 0)
            d.AmountPresets = new List<decimal>(DefaultAmountPresets);
        d.WeightPresets = NormalizeList(d.WeightPresets, true, MaxWeightPreset);
        if (d.WeightPresets.Count == 0)
            d.WeightPresets = new List<decimal>(DefaultWeightPresets);
        d.MeatCategories = (d.MeatCategories ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToList();
        d.CarcassKinds = (d.CarcassKinds ?? new List<string>()).Select(NurMarketKassa.Services.CarcassKinds.CleanName).Where(c => c.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase).Take(MaxCarcassKinds).ToList();
    }

    private static MeatCounterSettingsData Clone(MeatCounterSettingsData d) => new()
    {
        AmountPresets = new List<decimal>(d.AmountPresets),
        WeightPresets = new List<decimal>(d.WeightPresets),
        MeatCategories = new List<string>(d.MeatCategories),
        PaybackHidden = d.PaybackHidden,
        CarcassKinds = new List<string>(d.CarcassKinds),
    };
}
