using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services.Packages;

/// <summary>2026-12-24 (аудит №8, п. 4, безопасность модулей): доверие к ключам подписи и к запасному каталогу — без выпуска кассы.
/// (1) Отзыв ключа: в каталоге (сервера или запасном) может прийти <c>key_revocation: {payload, sig}</c>. payload — JSON
/// <c>{"seq": N, "revoked_key_ids": ["nurcrm-mod-…"]}</c> (base64), sig — подпись «nurcrm-key-revocation-v1\n» + payload ДРУГИМ, не отзываемым ключом.
/// Правила: подписавший ключ не может быть в списке (себя не отзывает); список не может отозвать все зашитые ключи (оба ключа одним сообщением — нельзя);
/// номер seq только растёт, а новый список содержит все прежде отозванные (отзыв не отменяется). Отозванный ключ больше не проверяет ни пакеты, ни каталоги,
/// ни новые списки отзыва; установленные пакеты с его подписью при следующей проверке уходят в карантин.
/// (2) Запасной каталог: номер <c>seq</c> не меньше последнего принятого (старый подписанный каталог не подложить повторно) и срок <c>expires_at</c> не прошёл.
/// Состояние — файл <c>trust-state.json</c> в папке модулей (через AppPaths); при чтении список отзыва проверяется подписью заново.
/// 2026-12-24 (аудит кассы №11, п. 4, М-1): ключи упорядочены (первый — основной, дальше — запасные). Ключ может отозвать только ключ НИЖЕ себя:
/// основной отзывает запасной, а запасной основной — нет (украденный запасной ключ не «выключит» основной навсегда). Основной ключ отзывается только
/// зашитым списком <see cref="BuiltInRevokedKeyIds"/> в новой версии программы.
/// 2026-12-24 (аудит кассы №11, п. 4, М-3): копия состояния — в папке данных кассы (Roaming\NurMarketKassa\module-trust, через AppPaths), а не только рядом с модулями:
/// удаление trust-state.json (или всей папки модулей) не возвращает доверие отозванному ключу и не снимает планку seq — при чтении берётся лучшее из двух файлов.</summary>
public sealed class ModuleKeyTrust
{
    private static readonly Dictionary<string, ModuleKeyTrust> ByRoot = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Состояние доверия для папки модулей (одно на папку в процессе).</summary>
    public static ModuleKeyTrust ForRoot(string root)
    {
        var full = Path.GetFullPath(root);
        lock (ByRoot)
        {
            if (!ByRoot.TryGetValue(full, out var t))
                ByRoot[full] = t = new ModuleKeyTrust(full);
            return t;
        }
    }

    // 2026-12-24 (аудит кассы №9, М-3): удаление trust-state.json возвращало отозванный ключ и разрешало старый подписанный запасной каталог. Нижняя планка теперь
    // зашита в программу (обновляется с каждым выпуском): отозванные key_id и минимальный номер seq запасного каталога. trust-state.json планку только поднимает.
    /// <summary>Отозванные ключи, зашитые в программу (key_id). При отзыве ключа — добавить сюда в ближайшем выпуске.</summary>
    public static readonly string[] BuiltInRevokedKeyIds = [];

    /// <summary>Минимальный номер seq запасного каталога, зашитый в программу: при выпуске — поднять до номера последнего подписанного каталога (tools/release/pack_module.py).</summary>
    // 2026-12-24 (аудит №10, М2): пункт чек-листа выпуска — docs/AI_HANDOFF.md, раздел 4.3, шаг 1а.
    public const long BuiltInMinCatalogSeq = 0;

    /// <summary>Для проверок — подменяется у своей папки; в работе — зашитые значения.</summary>
    internal IReadOnlyCollection<string> RevokedBuiltIn { get; set; } = BuiltInRevokedKeyIds;
    internal long MinCatalogSeqBuiltIn { get; set; } = BuiltInMinCatalogSeq;

    /// <summary>Самый большой срок, на который запасной каталог может быть выпущен вперёд (защита от «вечного» каталога).</summary>
    public static readonly TimeSpan MaxCatalogLifetime = TimeSpan.FromDays(400);

    private readonly object _lock = new();
    private readonly string _path;
    private bool _loaded;
    private long _catalogSeq;
    private string? _revPayload;
    private string? _revSig;
    // проверенный список отзыва для набора ключей (ключ кэша — key_id через запятую)
    private string? _verifiedFor;
    private HashSet<string> _revoked = new(StringComparer.Ordinal);
    private long _revSeq;

    internal Func<DateTime> NowUtc { get; set; } = () => DateTime.UtcNow;

    // 2026-12-24 (аудит кассы №11, п. 4): все прочитанные из файлов списки отзыва (каждый проверяется подписью); первый — лучший проверенный.
    private readonly List<(string Payload, string Sig)> _revCandidates = new();
    private readonly string _mirrorPath;
    private bool _heal; // файлы состояния расходятся — переписать оба после проверки

    private ModuleKeyTrust(string root)
    {
        _path = Path.Combine(root, "trust-state.json");
        _mirrorPath = MirrorPathFor(root);
    }

    /// <summary>2026-12-24 (аудит кассы №11, п. 4): папка копий состояния доверия (вне папки модулей); для проверок — подменяется.</summary>
    internal static Func<string> MirrorDir { get; set; } = () => Path.Combine(AppPaths.KassaRoaming, MirrorFolderName);

    /// <summary>Имя папки копий (в реестре хранилищ — данные этого ПК).</summary>
    public const string MirrorFolderName = "module-trust";

    private static string MirrorPathFor(string root) =>
        Path.Combine(MirrorDir(), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16].ToLowerInvariant() + ".json");

    internal string MirrorPathForTests => _mirrorPath;

    /// <summary>Зашитые/переданные ключи без отозванных.</summary>
    public IReadOnlyList<byte[]> Filter(IReadOnlyList<byte[]> keys)
    {
        var revoked = RevokedFor(keys);
        return revoked.Count == 0 ? keys : keys.Where(k => !revoked.Contains(ModuleSigningKeys.KeyId(k))).ToArray();
    }

    /// <summary>key_id, отозванные для этого набора ключей (список отзыва проверен подписью) и зашитые в программу (2026-12-24, М-3).</summary>
    public IReadOnlySet<string> RevokedFor(IReadOnlyList<byte[]> keys)
    {
        var signed = SignedRevokedFor(keys);
        if (RevokedBuiltIn.Count == 0)
            return signed;
        var all = new HashSet<string>(signed, StringComparer.Ordinal);
        all.UnionWith(RevokedBuiltIn);
        return all;
    }

    /// <summary>Только принятый подписанный список (без зашитых) — с ним сверяется новый список отзыва (отзыв не отменяется).</summary>
    private HashSet<string> SignedRevokedFor(IReadOnlyList<byte[]> keys)
    {
        var ids = string.Join(",", keys.Select(ModuleSigningKeys.KeyId));
        lock (_lock)
        {
            Load();
            if (_verifiedFor == ids)
                return _revoked;
            _verifiedFor = ids;
            _revoked = new HashSet<string>(StringComparer.Ordinal);
            _revSeq = 0;
            // 2026-12-24 (аудит кассы №11, п. 4): из всех прочитанных списков (основной файл и копия) берётся проверенный подписью с наибольшим номером
            // 2026-12-24 (аудит кассы №12, п. 4): список с диска принимается по тем же правилам, что из каталога (TryAcceptRevocation): подписавший ключ
            // не отозван ни зашитым списком, ни уже принятым списком меньшего номера, и новый список содержит все прежде отозванные. Раньше подходил любой
            // ключ набора — список, подписанный уже отозванным ключом, подложенный в файл с бо́льшим номером, «отменял» отзыв.
            var free = keys.Where(k => !RevokedBuiltIn.Contains(ModuleSigningKeys.KeyId(k))).ToArray();
            var order = new List<(int Index, long Seq)>();
            for (var i = 0; i < _revCandidates.Count; i++)
                if (Check(_revCandidates[i].Payload, _revCandidates[i].Sig, keys, free, out _, out var seq, out _))
                    order.Add((i, seq));
            var best = -1;
            foreach (var (i, _) in order.OrderBy(o => o.Seq))
            {
                var signers = free.Where(k => !_revoked.Contains(ModuleSigningKeys.KeyId(k))).ToArray();
                if (Check(_revCandidates[i].Payload, _revCandidates[i].Sig, keys, signers, out var list, out var seq, out _) && seq > _revSeq
                    && _revoked.All(list.Contains))
                {
                    _revoked = list;
                    _revSeq = seq;
                    best = i;
                }
            }
            if (best > 0)
            {
                var b = _revCandidates[best];
                _revCandidates.RemoveAt(best);
                _revCandidates.Insert(0, b);
            }
            (_revPayload, _revSig) = _revCandidates.Count > 0 ? _revCandidates[0] : (null, null);
            if (_heal)
            {
                _heal = false;
                Save();
            }
            return _revoked;
        }
    }

    /// <summary>Принять список отзыва из каталога. true — принят новый (вызывающий перепроверяет установленные пакеты); false — нет, тот же или отказ (причина в журнале).</summary>
    public bool TryAcceptRevocation(JsonElement catalogRoot, IReadOnlyList<byte[]> keys)
    {
        if (catalogRoot.ValueKind != JsonValueKind.Object || !catalogRoot.TryGetProperty("key_revocation", out var rev) || rev.ValueKind != JsonValueKind.Object)
            return false;
        var payload = ModuleManifest.Str(rev, "payload");
        var sig = ModuleManifest.Str(rev, "sig");
        if (payload is null || sig is null || payload.Length > 16 * 1024 || sig.Length > 1024)
            return false;
        lock (_lock)
        {
            var current = SignedRevokedFor(keys);
            var currentSeq = _revSeq;
            if (payload == _revPayload && sig == _revSig)
                return false; // тот же список
            // подписать новый список может только ещё не отозванный ключ (2026-12-24, М-3: и не отозванный зашитым списком)
            var signers = keys.Where(k => !current.Contains(ModuleSigningKeys.KeyId(k)) && !RevokedBuiltIn.Contains(ModuleSigningKeys.KeyId(k))).ToArray();
            if (!Check(payload, sig, keys, signers, out var list, out var seq, out var why))
            {
                PosLogger.Log($"Модули: список отзыва ключей не принят ({why}).", "WARNING");
                return false;
            }
            if (seq <= currentSeq)
            {
                PosLogger.Log($"Модули: список отзыва ключей не принят (номер {seq} не новее {currentSeq}).", "WARNING");
                return false;
            }
            if (!current.All(list.Contains))
            {
                PosLogger.Log("Модули: список отзыва ключей не принят (в нём нет прежде отозванного ключа — отзыв не отменяется).", "WARNING");
                return false;
            }
            _revPayload = payload;
            _revSig = sig;
            _revCandidates.Clear();
            _revCandidates.Add((payload, sig));
            _revoked = list;
            _revSeq = seq;
            _verifiedFor = string.Join(",", keys.Select(ModuleSigningKeys.KeyId));
            Save();
            PosLogger.Log($"Модули: принят список отзыва ключей №{seq}: {string.Join(", ", list)}.", "WARNING");
            return true;
        }
    }

    /// <summary>Запасной каталог (подпись уже проверена): номер не меньше последнего принятого и срок не прошёл. true — принять (номер запомнен).</summary>
    public bool AcceptFallbackCatalog(JsonElement root, out string why)
    {
        why = "";
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("seq", out var s) || !s.TryGetInt64(out var seq) || seq < 1)
        {
            why = "нет номера seq";
            return false;
        }
        if (ModuleManifest.Str(root, "expires_at") is not { } exp
            || !DateTimeOffset.TryParse(exp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires))
        {
            why = "нет срока expires_at";
            return false;
        }
        var now = NowUtc();
        if (expires.UtcDateTime <= now)
        {
            why = $"срок вышел {expires.UtcDateTime:yyyy-MM-dd HH:mm} UTC";
            return false;
        }
        if (expires.UtcDateTime > now + MaxCatalogLifetime)
        {
            why = "срок слишком далёкий";
            return false;
        }
        lock (_lock)
        {
            Load();
            // 2026-12-24 (М-3): планка — не ниже зашитой в программу (удаление trust-state.json её не снимает)
            var floor = Math.Max(_catalogSeq, MinCatalogSeqBuiltIn);
            if (seq < floor)
            {
                why = $"номер {seq} старше принятого {floor} (повторная подкладка)";
                return false;
            }
            if (seq > _catalogSeq)
            {
                _catalogSeq = seq;
                Save();
            }
        }
        return true;
    }

    internal long CatalogSeqForTests
    {
        get
        {
            lock (_lock)
            {
                Load();
                return _catalogSeq;
            }
        }
    }

    private static bool Check(string payloadB64, string sigB64, IReadOnlyList<byte[]> all, IReadOnlyList<byte[]> signers,
        out HashSet<string> list, out long seq, out string why)
    {
        list = new HashSet<string>(StringComparer.Ordinal);
        seq = 0;
        why = "";
        byte[] payload, sig;
        try
        {
            payload = Convert.FromBase64String(payloadB64);
            sig = Convert.FromBase64String(sigB64);
        }
        catch (FormatException)
        {
            why = "не base64";
            return false;
        }
        var signer = ModuleSigningKeys.SignerOf(ModuleSigningKeys.WithDomain(ModuleSigningKeys.RevocationDomain, payload), sig, signers);
        if (signer is null)
        {
            why = "подпись не сошлась или ключ уже отозван";
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 8 });
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("seq", out var s) || !s.TryGetInt64(out seq) || seq < 1
                || !r.TryGetProperty("revoked_key_ids", out var ids) || ids.ValueKind != JsonValueKind.Array)
            {
                why = "неверный формат";
                return false;
            }
            foreach (var x in ids.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 and < 80 } id)
                    list.Add(id);
        }
        catch (JsonException)
        {
            why = "неверный JSON";
            return false;
        }
        if (list.Contains(signer))
        {
            why = "ключ отзывает сам себя";
            return false;
        }
        var allIds = all.Select(ModuleSigningKeys.KeyId).ToList();
        if (allIds.Count > 0 && allIds.All(list.Contains))
        {
            why = "отзываются все ключи сразу";
            return false;
        }
        // 2026-12-24 (аудит кассы №11, п. 4, М-1): ключ отзывает только ключи ниже себя по порядку (основной — первый). Запасной не отзывает основной.
        var signerRank = allIds.IndexOf(signer);
        if (signerRank > 0 && list.Any(id => allIds.IndexOf(id) is >= 0 and var r && r < signerRank))
        {
            why = "запасной ключ не может отозвать основной (только новой версией программы)";
            return false;
        }
        return true;
    }

    private void Load()
    {
        if (_loaded)
            return;
        _loaded = true;
        // 2026-12-24 (аудит кассы №11, п. 4, М-3): читаются оба файла (рядом с модулями и копия в папке данных); номер — наибольший, списки отзыва — все (проверка подписью позже).
        var main = ReadState(_path);
        var mirror = ReadState(_mirrorPath);
        _catalogSeq = Math.Max(main.Seq, mirror.Seq);
        foreach (var c in main.Revocations.Concat(mirror.Revocations))
            if (!_revCandidates.Contains(c))
                _revCandidates.Add(c);
        (_revPayload, _revSig) = _revCandidates.Count > 0 ? _revCandidates[0] : (null, null);
        _heal = main.Seq != mirror.Seq || !main.Revocations.SequenceEqual(mirror.Revocations);
        if (_heal && _revCandidates.Count == 0)
        {
            _heal = false;
            Save(); // списков отзыва нет — восстановить оба файла сразу (номер каталога)
        }
    }

    private static (long Seq, List<(string Payload, string Sig)> Revocations) ReadState(string path)
    {
        var revs = new List<(string, string)>();
        try
        {
            var text = AtomicFile.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return (0, revs);
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            var seq = r.TryGetProperty("catalog_seq", out var cs) && cs.TryGetInt64(out var n) ? n : 0;
            if (ModuleManifest.Str(r, "revocation_payload") is { } p && ModuleManifest.Str(r, "revocation_sig") is { } sg)
                revs.Add((p, sg));
            if (r.TryGetProperty("revocations", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var x in arr.EnumerateArray().Take(8))
                    if (x.ValueKind == JsonValueKind.Object && ModuleManifest.Str(x, "payload") is { Length: <= 16 * 1024 } xp && ModuleManifest.Str(x, "sig") is { Length: <= 1024 } xs
                        && !revs.Contains((xp, xs)))
                        revs.Add((xp, xs));
            return (seq, revs);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PosLogger.Log($"Модули: состояние доверия ключей не прочитано ({ex.Message}).", "WARNING");
            return (0, revs);
        }
    }

    private void Save()
    {
        var text = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["v"] = 2, ["catalog_seq"] = _catalogSeq, ["revocation_payload"] = _revPayload, ["revocation_sig"] = _revSig,
            // 2026-12-24 (аудит кассы №11, п. 4): все известные списки (лучший проверенный — первым), чтобы ни один не потерялся до проверки подписью
            ["revocations"] = _revCandidates.Take(8).Select(c => new Dictionary<string, string> { ["payload"] = c.Payload, ["sig"] = c.Sig }).ToArray(),
            ["saved_at"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        });
        foreach (var path in new[] { _path, _mirrorPath })
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicFile.WriteAllText(path, text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PosLogger.Log($"Модули: состояние доверия ключей не записано ({ex.Message}).", "WARNING");
            }
    }

    /// <summary>Байты для подписи списка отзыва (для инструмента и тестов).</summary>
    public static byte[] RevocationSigningBytes(string payloadB64) =>
        ModuleSigningKeys.WithDomain(ModuleSigningKeys.RevocationDomain, Convert.FromBase64String(payloadB64));

    internal static string EncodePayload(long seq, IEnumerable<string> ids) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { seq, revoked_key_ids = ids.ToArray() })));
}
