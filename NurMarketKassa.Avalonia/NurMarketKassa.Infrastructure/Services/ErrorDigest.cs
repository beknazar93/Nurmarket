using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-16 (аудит 16.12, п. 2.3): суточная сводка обычных ошибок. На сервер по-прежнему уходят только критические сбои и «PAY failed» (ErrorReportService),
/// а все остальные ошибки и предупреждения журнала (уровень Error/Warning) считаются здесь по категории и короткой подписи — «Смена не открыта ×14, сумма другая ×6» — и раз в сутки
/// уходят ОДНИМ отчётом уровня info. Так поддержка видит, что массово ломается у клиентов, а письма по каждой подсказке кассиру не приходят.
/// Счётчики лежат в файле рядом с очередью отчётов (переживают перезапуск), после успешной отправки обнуляются. Подпись — без персональных данных:
/// без чисел (суммы, телефоны, номера), без текста в кавычках и скобках (имена, товары), без адресов; не длиннее 60 знаков.
/// </summary>
public sealed class ErrorDigest
{
    /// <summary>Не чаще одной сводки за это время (и столько же копим первую).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>После неудачной отправки — повтор не раньше чем через час (чтобы не стучаться каждые 5 минут).</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    private const int MaxKeys = 100;
    private const int MaxSignature = 60;
    private const int TopInReport = 10;
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);

    private static readonly Regex Quoted = new(@"«[^»]*»|""[^""]*""|'[^']*'|\([^)]*\)|\[[^\]]*\]|\{[^}]*\}", RegexOptions.Compiled);
    private static readonly Regex UrlOrEmail = new(@"https?://\S+|\S+@\S+", RegexOptions.Compiled);
    private static readonly Regex HasDigit = new(@"\S*\d\S*", RegexOptions.Compiled);
    private static readonly Regex LongHex = new(@"\b[0-9a-fA-F]{16,}\b", RegexOptions.Compiled);
    private static readonly Regex TagPrefix = new(@"^\s*PAY (failed( result)?|quick)\s*:\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SentenceEnd = new(@"[.!?…]\s|\s[—–]\s|:\s", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforePunct = new(@"\s+([,;:.])", RegexOptions.Compiled);

    private sealed class State
    {
        public DateTimeOffset? PeriodStart { get; set; }
        public DateTimeOffset? LastSentAt { get; set; }
        public DateTimeOffset? LastAttemptAt { get; set; }
        public Dictionary<string, int> Counts { get; set; } = new();
    }

    /// <summary>Готовая к отправке сводка.</summary>
    public sealed record Report(string ClientReportId, string Message, int Total, DateTimeOffset FirstAt, DateTimeOffset LastAt);

    private readonly string _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _sync = new();
    private State? _state;
    private bool _dirty;
    private DateTimeOffset _lastSaved = DateTimeOffset.MinValue;

    public ErrorDigest(string path, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    private static ErrorDigest? _default;

    /// <summary>Сводка этой программы: файл — рядом с очередью отчётов (AppPaths).</summary>
    public static ErrorDigest Default => _default ??= new ErrorDigest(Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "error-digest.json"));

    /// <summary>Учесть строку журнала. Считаются Error и Warning; «PAY failed» (в журнале идёт как Information) — тоже. Critical уходят отдельными отчётами и сюда не попадают.</summary>
    public bool Record(LogLevel level, string category, string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.StartsWith("Отчёты об ошибках", StringComparison.Ordinal))
            return false; // сами отчёты об отправке не считаем — иначе при сбое сервера получится петля
        var payFailed = message.Contains("PAY failed", StringComparison.OrdinalIgnoreCase);
        if (level != LogLevel.Error && level != LogLevel.Warning && !payFailed)
            return false;

        var key = MapKey(category, message, payFailed);
        var now = _now();
        lock (_sync)
        {
            var state = Load();
            state.PeriodStart ??= now;
            if (!state.Counts.ContainsKey(key) && state.Counts.Count >= MaxKeys)
                key = "other|прочие";
            state.Counts[key] = state.Counts.GetValueOrDefault(key) + 1;
            _dirty = true;
            if (now - _lastSaved >= SaveEvery)
                SaveLocked(now);
        }
        return true;
    }

    /// <summary>Сохранить счётчики, если они менялись (вызывает таймер отправки).</summary>
    public void SaveIfDirty()
    {
        lock (_sync)
        {
            if (_dirty)
                SaveLocked(_now());
        }
    }

    /// <summary>Сводка, которую пора отправить: прошло ≥ 24 ч с первой записи периода и с прошлой отправки, ошибки есть, после неудачи прошёл час. Иначе null.</summary>
    public Report? TakeDue(string version)
    {
        var now = _now();
        lock (_sync)
        {
            var state = Load();
            if (state.Counts.Count == 0 || state.PeriodStart is not { } start)
                return null;
            if (now - start < Interval)
                return null;
            if (state.LastSentAt is { } sent && now - sent < Interval)
                return null;
            if (state.LastAttemptAt is { } attempt && now - attempt < RetryAfterFailure)
                return null;
            state.LastAttemptAt = now;
            SaveLocked(now);
            var total = state.Counts.Values.Sum();
            return new Report(Guid.NewGuid().ToString(), BuildMessage(state.Counts, version), total, start, now);
        }
    }

    /// <summary>Сервер принял сводку: счётчики обнуляются, следующий период начнётся с первой новой ошибки.</summary>
    public void MarkSent()
    {
        var now = _now();
        lock (_sync)
        {
            var state = Load();
            state.Counts.Clear();
            state.PeriodStart = null;
            state.LastSentAt = now;
            state.LastAttemptAt = null;
            SaveLocked(now);
        }
    }

    /// <summary>Сколько ошибок накоплено (для тестов и диагностики).</summary>
    public int TotalCount
    {
        get { lock (_sync) return Load().Counts.Values.Sum(); }
    }

    /// <summary>Счётчик по ключу «категория|подпись» (для тестов).</summary>
    public int CountOf(string category, string signature)
    {
        lock (_sync) return Load().Counts.GetValueOrDefault(category + "|" + signature);
    }

    /// <summary>Текст сводки: «Сводка ошибок за сутки (версия 1.18.8, всего 20): payment: Смена не открыта ×14; payment: Сумма другая ×6».</summary>
    internal static string BuildMessage(IReadOnlyDictionary<string, int> counts, string version)
    {
        var ordered = counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        var total = ordered.Sum(p => p.Value);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"Сводка ошибок за сутки (версия {version}, всего {total}): ");
        sb.Append(string.Join("; ", ordered.Take(TopInReport).Select(p =>
        {
            var at = p.Key.IndexOf('|');
            return $"{p.Key[..at]}: {p.Key[(at + 1)..]} ×{p.Value}";
        })));
        if (ordered.Count > TopInReport)
        {
            var rest = ordered.Skip(TopInReport).ToList();
            sb.Append(CultureInfo.InvariantCulture, $"; и ещё {rest.Count} видов ({rest.Sum(p => p.Value)} раз)");
        }
        return sb.ToString();
    }

    /// <summary>Ключ «категория|подпись»: категория как у отчётов об ошибках, подпись — см. <see cref="Signature"/>.</summary>
    internal static string MapKey(string category, string message, bool payFailed) =>
        ErrorReportService.MapCategoryForDigest(category, message, payFailed) + "|" + Signature(message);

    /// <summary>Короткая подпись ошибки без персональных данных: первая строка, без «PAY failed:», без текста в кавычках и скобках, без адресов и слов с цифрами, первое предложение, до 60 знаков.</summary>
    public static string Signature(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "(без текста)";
        var line = message.Replace("\r", "", StringComparison.Ordinal).Split('\n')[0];
        line = TagPrefix.Replace(line, "");
        line = Quoted.Replace(line, " ");
        line = UrlOrEmail.Replace(line, " ");
        line = HasDigit.Replace(line, " ");
        line = LongHex.Replace(line, " ");
        line = SpaceBeforePunct.Replace(Spaces.Replace(line, " ").Trim(), "$1");
        var end = SentenceEnd.Match(line);
        if (end.Success && end.Index >= 8)
            line = line[..end.Index];
        line = line.Trim(' ', ':', '-', '—', ',', ';', '.');
        if (line.Length == 0)
            return "(без текста)";
        if (line.Length > MaxSignature)
        {
            var cut = line.LastIndexOf(' ', MaxSignature - 1);
            line = line[..(cut >= 20 ? cut : MaxSignature)].TrimEnd(' ', ':', '-', '—', ',', ';', '.');
        }
        return line;
    }

    private State Load()
    {
        if (_state is not null)
            return _state;
        try
        {
            if (File.Exists(_path))
                _state = JsonSerializer.Deserialize<State>(File.ReadAllText(_path));
        }
        catch
        {
            // испорченный файл — начинаем заново
        }
        return _state ??= new State();
    }

    private void SaveLocked(DateTimeOffset now)
    {
        _lastSaved = now;
        _dirty = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_state ?? new State()));
        }
        catch
        {
            // не сохранилось — счётчики остаются в памяти
        }
    }
}
