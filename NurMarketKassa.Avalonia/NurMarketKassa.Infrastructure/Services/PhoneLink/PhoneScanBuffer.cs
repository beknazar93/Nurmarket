using System.Text.Json;
using NurMarketKassa.Core.Application;

namespace NurMarketKassa.Services.PhoneLink;

// 2026-12-04 («накопитель сканов с телефона»: обойти зал с телефоном один раз, оформить за кассой). Пока накопитель ВКЛЮЧЁН, коды с телефона-сканера
// не идут в чек, а складываются сюда (одинаковый код — счётчик +1); потом кассир одним нажатием переносит их в приёмку, инвентаризацию или чек.
// Включение живёт до перезапуска кассы (после перезапуска сканы снова идут в чек, как раньше), а накопленное сохраняется в
// %APPDATA%\NurMarketKassa\data\phone-scan-buffer.json — папка data принадлежит компании (CompanyStoreRegistry).
// 2026-12-04 (живая проверка: накопленное кассой не доходило до «Приёма товара» у владельца — у каждой программы был свой файл, а закупки и склад на этом
// тарифе только у владельца): файл ОДИН на компьютер — кассовый, его читает и программа владельца (телефоны по-прежнему принимает только касса, второго порта нет).
// Две программы не мешают друг другу: запись — «прочитать-изменить-записать» под межпроцессным замком (AtomicFile.Update), переносит накопленное только одна
// программа за раз (TryBeginTransfer), чужая компания записей не видит (PhoneScanItem.Company).

/// <summary>Один накопленный код. <paramref name="Company"/> — ключ компании, при которой он накоплен (касса и владелец могут быть в разных компаниях).</summary>
public sealed record PhoneScanItem(string Code, string Name, int Count, DateTime LastAt, string Company = "");

public sealed class PhoneScanBuffer
{
    public const string FileName = "phone-scan-buffer.json";
    /// <summary>Замок переноса — в корне папки кассы, не в data: открытый файл не должен мешать кассе переносить data при смене компании.</summary>
    public const string TransferLockName = "phone-scan-buffer.lock";
    private static readonly TimeSpan WatchPeriod = TimeSpan.FromSeconds(2);
    /// <summary>Сколько разных кодов и сколько раз один код держим. Сверх — телефону отвечают «накопитель полон».</summary>
    public const int MaxCodes = 2000, MaxCount = 100_000;

    private static PhoneScanBuffer? _default;
    private static readonly object DefaultGate = new();

    /// <summary>Накопитель кассы этого компьютера (общий для кассы и программы владельца).</summary>
    public static PhoneScanBuffer Default
    {
        get
        {
            lock (DefaultGate)
                return _default ??= new PhoneScanBuffer(Path.Combine(AppPaths.KassaRoaming, "data", FileName),
                    () => AppPaths.CompanyKey(CompanyInfoService.KnownCompanyId), Path.Combine(AppPaths.KassaRoaming, TransferLockName));
        }
    }

    /// <summary>Стенд проверки: свой накопитель вместо общего (null — вернуть общий).</summary>
    public static void OverrideForTests(PhoneScanBuffer? buffer)
    {
        lock (DefaultGate)
            _default = buffer;
    }

    private readonly string _path;
    private readonly string _lockPath;
    private readonly Func<string> _company;
    private readonly object _gate = new();
    private List<PhoneScanItem>? _items; // всё из файла (всех компаний), свежие — первыми
    private (long Ticks, long Length) _stamp;
    private bool _collecting;
    private Action? _changed;
    private Timer? _watch;
    private (long, long, string) _seen;

    /// <param name="company">Ключ текущей компании (null — компании не различаются: стенд проверки).</param>
    /// <param name="transferLockPath">Файл замка переноса (null — рядом с файлом накопителя).</param>
    public PhoneScanBuffer(string path, Func<string>? company = null, string? transferLockPath = null)
    {
        _path = path;
        _company = company ?? (() => "");
        _lockPath = transferLockPath ?? path + ".lock";
    }

    /// <summary>Состав или включение изменились. Может прийти из потока сети или таймера (изменения другой программы).</summary>
    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                if (_changed is null)
                    _seen = Seen();
                _changed += value;
                _watch ??= new Timer(_ => CheckExternal(), null, WatchPeriod, WatchPeriod);
            }
        }
        remove
        {
            lock (_gate)
            {
                _changed -= value;
                if (_changed is not null)
                    return;
                _watch?.Dispose();
                _watch = null;
            }
        }
    }

    /// <summary>Накопитель включён: сканы телефона складываются сюда, а не в чек.</summary>
    public bool Collecting
    {
        get
        {
            lock (_gate)
                return _collecting;
        }
        set
        {
            lock (_gate)
            {
                if (_collecting == value)
                    return;
                _collecting = value;
            }
            PosLogger.Log($"PHONELINK: накопитель сканов {(value ? "включён" : "выключен")}.", "PHONELINK");
            Raise();
        }
    }

    /// <summary>Накопленное текущей компании.</summary>
    public IReadOnlyList<PhoneScanItem> Items
    {
        get
        {
            var company = _company();
            lock (_gate)
                return Load().Where(i => Same(i.Company, company)).ToList();
        }
    }

    /// <summary>Всего сканов (с повторами).</summary>
    public int Total => Items.Sum(i => i.Count);

    /// <summary>Положить скан. false — накопитель полон или не записан на диск (телефон повторит).</summary>
    public bool Add(string code, string? name, DateTime? now = null)
    {
        code = (code ?? "").Trim();
        if (code.Length == 0)
            return false;
        var company = _company();
        var added = false;
        if (!Mutate(items =>
            {
                var i = IndexOf(items, code, company);
                if (i >= 0)
                {
                    var old = items[i];
                    if (old.Count >= MaxCount)
                        return false;
                    items.RemoveAt(i);
                    items.Insert(0, old with { Count = old.Count + 1, Name = string.IsNullOrWhiteSpace(name) ? old.Name : name!.Trim(), LastAt = now ?? DateTime.Now });
                }
                else
                {
                    if (items.Count >= MaxCodes)
                        return false;
                    items.Insert(0, new PhoneScanItem(code, name?.Trim() ?? "", 1, now ?? DateTime.Now, company));
                }
                return added = true;
            }) || !added)
            return false;
        Raise();
        return true;
    }

    /// <summary>Убрать перенесённое: у кода вычитается <paramref name="count"/> (сканы, пришедшие во время переноса, остаются). false — файл не записан.</summary>
    public bool Remove(IEnumerable<(string Code, int Count)> moved)
    {
        var list = moved.ToList();
        var company = _company();
        var written = Mutate(items =>
        {
            var any = false;
            foreach (var (code, count) in list)
            {
                var i = IndexOf(items, code, company);
                if (i < 0)
                    continue;
                any = true;
                if (items[i].Count <= count)
                    items.RemoveAt(i);
                else
                    items[i] = items[i] with { Count = items[i].Count - count };
            }
            return any;
        });
        Raise();
        return written;
    }

    /// <summary>Очистить накопленное текущей компании.</summary>
    public bool Clear()
    {
        var company = _company();
        var written = Mutate(items => items.RemoveAll(i => Same(i.Company, company)) > 0);
        Raise();
        return written;
    }

    /// <summary>Право переносить (и убирать) накопленное — одно на компьютер, пока объект не освобождён; программа упала — замок отпускает система.
    /// null — этим сейчас занята другая программа. После получения накопленное перечитывается с диска: уже перенесённое другой программой не вернётся.</summary>
    public IDisposable? TryBeginTransfer()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
            var stream = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            lock (_gate)
                _items = null;
            return stream;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"PHONELINK: накопитель сканов занят другим переносом ({ex.GetType().Name}).", "PHONELINK");
            return null;
        }
    }

    /// <summary>Файл изменила другая программа (или сменилась компания) — перечитать и сообщить подписчикам.</summary>
    public bool CheckExternal()
    {
        try
        {
            var now = Seen();
            lock (_gate)
            {
                if (now == _seen)
                    return false;
                _seen = now;
                _items = null;
            }
            Raise();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PHONELINK: накопитель сканов не перепроверен ({ex.GetType().Name}).", "WARNING"); // поток таймера — исключение уронило бы программу
            return false;
        }
    }

    /// <summary>Сменили компанию: накопитель выключается, накопленное перечитывается.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _items = null;
            _collecting = false;
        }
        Raise();
    }

    private void Raise() => _changed?.Invoke();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static int IndexOf(List<PhoneScanItem> items, string code, string company) =>
        items.FindIndex(x => Same(x.Code, code) && Same(x.Company, company));

    private (long, long) Stamp()
    {
        try
        {
            var file = new FileInfo(_path);
            return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : (0, -1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, -1);
        }
    }

    private (long, long, string) Seen()
    {
        var (ticks, length) = Stamp();
        return (ticks, length, _company());
    }

    private List<PhoneScanItem> Load()
    {
        var stamp = Stamp(); // до чтения: изменённое во время чтения перечитаем в следующий раз
        if (_items is not null && stamp == _stamp)
            return _items;
        try
        {
            var text = AtomicFile.ReadAllText(_path, t => Parse(t) is not null);
            _items = (text is null ? null : Parse(text)) ?? new List<PhoneScanItem>();
            _stamp = stamp;
            return _items;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // файл на миг занят — показываем прежнее, перечитаем в следующий раз
            PosLogger.Log($"PHONELINK: накопитель сканов не прочитан ({ex.GetType().Name}).", "WARNING");
            return _items ?? new List<PhoneScanItem>();
        }
    }

    private static List<PhoneScanItem>? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<List<PhoneScanItem>>(text)?
                .Where(i => i is { Count: > 0 } && !string.IsNullOrWhiteSpace(i.Code))
                .Select(i => i with { Name = i.Name ?? "", Company = i.Company ?? "" }).Take(MaxCodes).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>«Прочитать — изменить — записать» под замком, общим для кассы и владельца: берётся всегда свежий файл. <paramref name="change"/> false — менять нечего.
    /// false — файл не прочитан или не записан.</summary>
    private bool Mutate(Func<List<PhoneScanItem>, bool> change)
    {
        lock (_gate)
        {
            try
            {
                AtomicFile.Update(_path, text =>
                {
                    var items = (text is null ? null : Parse(text)) ?? new List<PhoneScanItem>();
                    return change(items) ? JsonSerializer.Serialize(items) : null;
                }, t => Parse(t) is not null);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"PHONELINK: накопитель сканов не записан ({ex.GetType().Name}).", "WARNING");
                return false;
            }
            finally
            {
                _items = null;
            }
        }
    }
}
