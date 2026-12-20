using System.Net;
using System.Text.Json;
using Rongta.Scales;

namespace Rongta.Editor;

/// <summary>Что касса может дать редактору. Всё необязательно.</summary>
public sealed class RongtaEditorOptions
{
    /// <summary>Где лежат копии весов, свои макеты и адрес.</summary>
    /// <remarks>2026-12-19: в кассе папку ВСЕГДА задаёт вызывающий (AppPaths.KassaLocal\rongta), поэтому значение по умолчанию — рядом с программой, а не Environment.GetFolderPath
    /// (правило кассы: пути данных — только через AppPaths; подмена APPDATA в тестах .NET не видит).</remarks>
    public string DataFolder { get; init; } = Path.Combine(AppContext.BaseDirectory, "RongtaEditor");

    /// <summary>Товары из кассы. Если задано, на странице «Товары» есть кнопка «Взять из кассы».</summary>
    public Func<CancellationToken, Task<IReadOnlyList<RongtaItem>>>? LoadCatalog { get; init; }

    /// <summary>Показывать учебные весы в списке.</summary>
    public bool ShowSimulators { get; init; }
}

public sealed record BackupFile(string Path, DateTime Taken, int Goods);

/// <summary>Одна связь с весами на весь редактор. Экрана не знает. Сам здоровается заново, если весы выключали.</summary>
public sealed class ScaleHub : IAsyncDisposable
{
    private const int KeepBackups = 30;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RongtaV2Session? _session;

    public ScaleHub(RongtaEditorOptions options)
    {
        Options = options;
        Directory.CreateDirectory(CopiesFolder);
        Directory.CreateDirectory(LabelsFolder);
        LabelLang.Choice = LabelLang.Normalize(File.Exists(LabelLanguageFile) ? File.ReadAllText(LabelLanguageFile) : null); // 2026-12-19: язык надписей этикетки хранится рядом с макетами
    }

    public RongtaEditorOptions Options { get; }
    public RongtaDevice? Device { get; private set; }
    public bool Online { get; private set; }
    public IReadOnlyList<RongtaItem> Goods { get; private set; } = Array.Empty<RongtaItem>();
    public int[] Keys { get; private set; } = new int[RongtaV2Session.KeyCount];
    public byte[]? Settings { get; private set; }
    public RongtaLabel? Label { get; private set; }

    /// <summary>Другие весы или свежие данные. Приходит из любого потока.</summary>
    public event Action? Loaded;
    public event Action? OnlineChanged;

    public bool Can(RongtaCan what) => Device?.Can.HasFlag(what) == true;

    // ---------- связь ----------

    public async Task ConnectAsync(IPEndPoint address, CancellationToken ct = default)
    {
        var d = await RongtaDetector.ProbeAsync(address, TimeSpan.FromMilliseconds(900), ct).ConfigureAwait(false);
        if (d is null)
        {
            if (Device is null || Device.Address.Equals(address))
                SetOnline(false);
            throw new RongtaOfflineException(address.Address.ToString());
        }
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await CloseAsync().ConfigureAwait(false);
            Device = d;
            (Goods, Keys, Settings, Label) = (Array.Empty<RongtaItem>(), new int[RongtaV2Session.KeyCount], null, null);
        }
        finally
        {
            _gate.Release();
        }
        await ReloadAsync(ct).ConfigureAwait(false);
        if (!IPAddress.IsLoopback(address.Address))
            await File.WriteAllTextAsync(AddressFile, address.Address.ToString(), ct).ConfigureAwait(false);
    }

    /// <summary>Прочитать всё с весов.</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        if (Device?.Generation == RongtaGeneration.V2)
            await UseAsync(async s =>
            {
                Goods = await s.ReadGoodsAsync(ct).ConfigureAwait(false);
                Keys = await s.ReadKeysAsync(ct).ConfigureAwait(false);
                Settings = await s.ReadSettingsAsync(ct).ConfigureAwait(false);
                Label = await s.ReadLabelAsync(0, ct).ConfigureAwait(false);
                return 0;
            }, ct).ConfigureAwait(false);
        else if (Device?.Generation == RongtaGeneration.V1)
        {
            await using var s = await RongtaV1Session.OpenAsync(Device.Address, ct).ConfigureAwait(false);
            Goods = await s.ReadGoodsAsync(ct).ConfigureAwait(false);
        }
        SetOnline(true);
        Loaded?.Invoke();
    }

    /// <summary>Обрыв посреди работы: здороваемся заново и повторяем один раз. Все операции можно безопасно повторять.</summary>
    private async Task<T> UseAsync<T>(Func<RongtaV2Session, Task<T>> work, CancellationToken ct)
    {
        if (Device is not { Generation: RongtaGeneration.V2 } device)
            throw new RongtaException(Device is null ? "Сначала выберите весы." : "Эти весы такое не умеют.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var again = false; ; again = true)
                try
                {
                    _session ??= await RongtaV2Session.OpenAsync(device.Address, ct).ConfigureAwait(false);
                    var r = await work(_session).ConfigureAwait(false);
                    SetOnline(true);
                    return r;
                }
                catch (RongtaOfflineException)
                {
                    await CloseAsync().ConfigureAwait(false);
                    if (!again)
                        continue;
                    SetOnline(false);
                    throw;
                }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CloseAsync()
    {
        if (_session is { } s)
        {
            _session = null;
            await s.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void SetOnline(bool on)
    {
        if (Online == on)
            return;
        Online = on;
        OnlineChanged?.Invoke();
    }

    // ---------- работа ----------

    public Task<RongtaWeight> WeightAsync(CancellationToken ct = default) => UseAsync(s => s.ReadWeightAsync(ct), ct);

    // 2026-12-19, ЗАПРЕТ ВЛАДЕЛЬЦА «на весах ничего не стирать»: SendGoodsAsync (он очищал весь список перед записью) убран. Новых товаров на весы касса не добавляет:
    // безопасной дозаписи без очистки у весов не проверено. Остались цены, кнопки, настройки и этикетка — каждая запись после автоматической копии.

    /// <summary>Цены и кнопки одной записью (одна копия). Товары на весах не очищаются и не добавляются. Любой из двух наборов можно не давать (null).</summary>
    public Task SendChangesAsync(IReadOnlyDictionary<int, decimal>? prices, int[]? keys, CancellationToken ct = default) => WithCopyAsync(async s =>
    {
        if (prices is { Count: > 0 })
            await s.WritePricesAsync(prices, ct).ConfigureAwait(false);
        if (keys is not null)
            await s.WriteKeysAsync(keys, ct).ConfigureAwait(false);
        Goods = await s.ReadGoodsAsync(ct).ConfigureAwait(false);
        if (keys is not null)
            Keys = await s.ReadKeysAsync(ct).ConfigureAwait(false);
    }, ct);

    public Task SendPricesAsync(IReadOnlyDictionary<int, decimal> prices, CancellationToken ct = default) => WithCopyAsync(async s =>
    {
        await s.WritePricesAsync(prices, ct).ConfigureAwait(false);
        Goods = await s.ReadGoodsAsync(ct).ConfigureAwait(false);
    }, ct);

    public Task SendSettingsAsync(IReadOnlyDictionary<int, int> changes, CancellationToken ct = default) => WithCopyAsync(async s =>
        Settings = await s.WriteSettingsAsync(changes, ct).ConfigureAwait(false), ct);

    public Task SendLabelAsync(RongtaLabel label, IProgress<double>? progress, CancellationToken ct = default) => WithCopyAsync(async s =>
    {
        await s.WriteLabelAsync(label, 0, progress, ct).ConfigureAwait(false);
        Label = label;
    }, ct);

    public async Task RestoreFromCopyAsync(BackupFile file, CancellationToken ct = default)
    {
        var copy = JsonSerializer.Deserialize<RongtaBackup>(await File.ReadAllTextAsync(file.Path, ct).ConfigureAwait(false)) ?? throw new RongtaException("Копия повреждена.");
        // 2026-12-19: вернуть цены, кнопки, настройки и этикетку; товары на весах не очищаются (полный возврат закрыт).
        await WithCopyAsync(s => s.RestoreSafeAsync(copy, ct), ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
    }

    public Task BackupAsync(CancellationToken ct = default) => WithCopyAsync(_ => Task.CompletedTask, ct);

    /// <summary>Перед каждой записью сохраняем весы целиком.</summary>
    private async Task WithCopyAsync(Func<RongtaV2Session, Task> work, CancellationToken ct)
    {
        var saved = false;
        await UseAsync(async s =>
        {
            if (!saved)
            {
                var copy = await s.BackupAsync(ct).ConfigureAwait(false);
                var goods = copy.Goods.Sum(b => (b[0] is 0 or 0xFF ? 0 : 1) + (b[124] is 0 or 0xFF ? 0 : 1));
                await File.WriteAllTextAsync(Path.Combine(CopiesFolder, $"{copy.Taken:yyyy-MM-dd_HH-mm-ss-fff}_{goods}.json"), JsonSerializer.Serialize(copy), ct).ConfigureAwait(false);
                saved = true; // при повторе после обрыва на весах уже полузаписанное, его не копируем
                foreach (var old in Directory.GetFiles(CopiesFolder, "*.json").OrderDescending().Skip(KeepBackups))
                    File.Delete(old);
            }
            await work(s).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    // ---------- файлы ----------

    private string CopiesFolder => Path.Combine(Options.DataFolder, "copies");
    private string LabelsFolder => Path.Combine(Options.DataFolder, "labels");
    private string AddressFile => Path.Combine(Options.DataFolder, "address.txt");

    private string LabelLanguageFile => Path.Combine(Options.DataFolder, "label-language.txt");

    /// <summary>2026-12-19: язык надписей, которые печатаются на этикетке: «auto» (как в кассе) или ru, ky, en, tr, uz.</summary>
    public string LabelLanguage
    {
        get => LabelLang.Choice;
        set
        {
            LabelLang.Choice = LabelLang.Normalize(value);
            File.WriteAllText(LabelLanguageFile, LabelLang.Choice);
        }
    }

    public string? LastAddress => File.Exists(AddressFile) ? File.ReadAllText(AddressFile).Trim() : null;

    public IReadOnlyList<BackupFile> Backups() => Directory.GetFiles(CopiesFolder, "*.json").OrderDescending().Select(p =>
    {
        var n = Path.GetFileNameWithoutExtension(p).Split('_');
        return n.Length == 3 && DateTime.TryParseExact(n[0] + "_" + n[1], "yyyy-MM-dd_HH-mm-ss-fff", null, System.Globalization.DateTimeStyles.None, out var t) && int.TryParse(n[2], out var g)
            ? new BackupFile(p, t, g) : null;
    }).OfType<BackupFile>().ToList();

    /// <summary>Удалённое лежит рядом под другим именем, чтобы можно было вернуть.</summary>
    public static void Hide(string path) => File.Move(path, path + ".deleted", true);
    public static void Unhide(string path) => File.Move(path + ".deleted", path, true);

    public IReadOnlyList<(string Path, string Name)> Labels() =>
        Directory.GetFiles(LabelsFolder, "*.json").Order().Select(p => (p, Path.GetFileNameWithoutExtension(p))).ToList();

    public void SaveLabel(string name, LabelProject project)
    {
        var safe = string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '-' : c)).Trim('.', ' ');
        if (safe.Length == 0)
            throw new RongtaException("Напишите название макета.");
        File.WriteAllText(Path.Combine(LabelsFolder, safe + ".json"), project.ToJson());
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
