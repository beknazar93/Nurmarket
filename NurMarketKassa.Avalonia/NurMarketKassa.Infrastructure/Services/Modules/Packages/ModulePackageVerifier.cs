using System.IO.Compression;
using System.Security.Cryptography;

namespace NurMarketKassa.Services.Packages;

public enum ModuleVerifyStatus
{
    Ok, NotFound, TooLarge, NotZip, TooManyFiles, UnsafePath, ZipBomb, NoManifest, NoSignature, BadSignature, BadManifest,
    ExtraFile, MissingFile, SizeMismatch, HashMismatch, IoError,
}

public sealed record ModuleVerifyResult(ModuleVerifyStatus Status, ModuleManifest? Manifest = null, string Error = "")
{
    public bool Ok => Status == ModuleVerifyStatus.Ok;
}

/// <summary>2026-12-23 (ТЗ «Докачка модулей», раздел 3.1, этап 0): проверка пакета модуля ДО распаковки и до разбора манифеста.
/// Порядок: размер zip ≤ 20 МБ → оглавление zip (число файлов, безопасные имена, заявленные размеры и степень сжатия — защита от zip-бомбы) →
/// подпись manifest.sig над байтами manifest.json (ключи, зашитые в программу) → разбор манифеста → набор файлов zip РОВНО равен списку манифеста
/// (лишний или недостающий — отказ) → sha256 и размер каждого файла (чтение с пределом, заявленному размеру не верим).
/// С <c>extractTo</c> файлы при той же проверке пишутся в папку (staging); при любой ошибке вызывающий её удаляет.</summary>
public static class ModulePackageVerifier
{
    public static ModuleVerifyResult VerifyFile(string zipPath, IReadOnlyList<byte[]>? keys = null, string? extractTo = null)
    {
        try
        {
            var info = new FileInfo(zipPath);
            if (!info.Exists)
                return new(ModuleVerifyStatus.NotFound);
            if (info.Length > ModulePackageFormat.MaxPackageBytes)
                return new(ModuleVerifyStatus.TooLarge, Error: $"{info.Length} байт");
            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Verify(fs, keys ?? ModuleSigningKeys.Trusted, extractTo);
        }
        catch (IOException ex)
        {
            return new(ModuleVerifyStatus.IoError, Error: ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new(ModuleVerifyStatus.IoError, Error: ex.Message);
        }
    }

    public static ModuleVerifyResult Verify(Stream zipStream, IReadOnlyList<byte[]> keys, string? extractTo = null)
    {
        if (zipStream.CanSeek && zipStream.Length > ModulePackageFormat.MaxPackageBytes)
            return new(ModuleVerifyStatus.TooLarge);
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            return new(ModuleVerifyStatus.NotZip, Error: ex.Message);
        }
        using (zip)
        {
            // ── 1. Оглавление: имена, повторы, размеры (ничего не распаковываем) ──
            if (zip.Entries.Count > ModulePackageFormat.MaxFiles + 2)
                return new(ModuleVerifyStatus.TooManyFiles);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            long declaredTotal = 0;
            foreach (var e in zip.Entries)
            {
                var name = e.FullName;
                if (name.EndsWith('/') && e.Length == 0)
                    continue; // запись-папка
                var isService = name is ModulePackageFormat.ManifestName or ModulePackageFormat.SignatureName;
                if (!isService && !ModulePackageFormat.IsSafeRelativePath(name))
                    return new(ModuleVerifyStatus.UnsafePath, Error: name);
                if (!entries.TryAdd(name, e))
                    return new(ModuleVerifyStatus.UnsafePath, Error: "повтор " + name);
                if (e.Length < 0 || e.Length > ModulePackageFormat.MaxFileBytes)
                    return new(ModuleVerifyStatus.ZipBomb, Error: name);
                declaredTotal += e.Length;
                if (declaredTotal > ModulePackageFormat.MaxUnpackedBytes)
                    return new(ModuleVerifyStatus.ZipBomb, Error: "распакованный размер");
                if (e.Length > 1024 * 1024 && e.Length > (long)ModulePackageFormat.MaxCompressionRatio * Math.Max(1, e.CompressedLength))
                    return new(ModuleVerifyStatus.ZipBomb, Error: name);
            }

            // ── 2. Подпись манифеста — до его разбора ──
            if (!entries.TryGetValue(ModulePackageFormat.ManifestName, out var manifestEntry))
                return new(ModuleVerifyStatus.NoManifest);
            if (!entries.TryGetValue(ModulePackageFormat.SignatureName, out var sigEntry))
                return new(ModuleVerifyStatus.NoSignature);
            var manifestBytes = ReadCapped(manifestEntry, ModulePackageFormat.MaxManifestBytes);
            if (manifestBytes is null)
                return new(ModuleVerifyStatus.ZipBomb, Error: ModulePackageFormat.ManifestName);
            var sigBytes = ReadCapped(sigEntry, ModulePackageFormat.MaxSignatureBytes);
            var signature = sigBytes is null ? null : ModuleSigningKeys.DecodeSignature(sigBytes);
            if (signature is null)
                return new(ModuleVerifyStatus.NoSignature, Error: "manifest.sig не base64");
            if (!ModuleSigningKeys.VerifyManifest(manifestBytes, signature, keys)) // 2026-12-24 (аудит №8, п. 4): с префиксом назначения
                return new(ModuleVerifyStatus.BadSignature);

            // ── 3. Манифест (подписан — теперь можно разбирать) ──
            var manifest = ModuleManifest.Parse(manifestBytes, out var err);
            if (manifest is null)
                return new(ModuleVerifyStatus.BadManifest, Error: err);
            var listed = manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var name in entries.Keys)
                if (name is not (ModulePackageFormat.ManifestName or ModulePackageFormat.SignatureName) && !listed.ContainsKey(name))
                    return new(ModuleVerifyStatus.ExtraFile, manifest, name);

            // ── 4. Каждый файл: размер и sha256 (и запись в staging, если нужно) ──
            if (extractTo is not null)
                Directory.CreateDirectory(extractTo);
            foreach (var file in manifest.Files)
            {
                if (!entries.TryGetValue(file.Path, out var entry))
                    return new(ModuleVerifyStatus.MissingFile, manifest, file.Path);
                if (entry.Length != file.Size)
                    return new(ModuleVerifyStatus.SizeMismatch, manifest, file.Path);
                var (hash, size) = HashEntry(entry, file.Size, extractTo is null ? null : TargetPath(extractTo, file.Path));
                if (size != file.Size)
                    return new(ModuleVerifyStatus.SizeMismatch, manifest, file.Path);
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    return new(ModuleVerifyStatus.HashMismatch, manifest, file.Path);
            }
            if (extractTo is not null)
            {
                File.WriteAllBytes(Path.Combine(extractTo, ModulePackageFormat.ManifestName), manifestBytes);
                File.WriteAllBytes(Path.Combine(extractTo, ModulePackageFormat.SignatureName), sigBytes!);
            }
            return new(ModuleVerifyStatus.Ok, manifest);
        }
    }

    // 2026-12-23 (аудит №7, п. 8): кэш проверенных подписей установленных пакетов (только успешные проверки).
    private static readonly Dictionary<string, ModuleManifest> SignatureCache = new(StringComparer.Ordinal);

    /// <summary>Проверка уже установленной папки: подпись манифеста и размеры файлов (быстро; содержимое читаемых файлов сверяется по sha256 при чтении — <see cref="ReadVerified"/>).</summary>
    public static ModuleVerifyResult VerifyInstalled(string dir, IReadOnlyList<byte[]>? keys = null)
    {
        try
        {
            var mPath = Path.Combine(dir, ModulePackageFormat.ManifestName);
            var sPath = Path.Combine(dir, ModulePackageFormat.SignatureName);
            if (!File.Exists(mPath))
                return new(ModuleVerifyStatus.NoManifest);
            if (!File.Exists(sPath))
                return new(ModuleVerifyStatus.NoSignature);
            if (new FileInfo(mPath).Length > ModulePackageFormat.MaxManifestBytes || new FileInfo(sPath).Length > ModulePackageFormat.MaxSignatureBytes)
                return new(ModuleVerifyStatus.ZipBomb);
            // 2026-12-23 (аудит №7, п. 8): подпись (ECDSA) и разбор манифеста — один раз на (путь, размер, время изменения) манифеста и подписи и набор ключей;
            // наличие и размеры файлов пакета проверяются каждый раз (это дёшево).
            var trusted = keys ?? ModuleSigningKeys.Trusted;
            var mInfo = new FileInfo(mPath);
            var sInfo = new FileInfo(sPath);
            var cacheKey = string.Join("|", Path.GetFullPath(dir), mInfo.Length, mInfo.LastWriteTimeUtc.Ticks, sInfo.Length, sInfo.LastWriteTimeUtc.Ticks,
                string.Join(",", trusted.Select(ModuleSigningKeys.KeyId)));
            ModuleManifest? manifest;
            lock (SignatureCache)
                SignatureCache.TryGetValue(cacheKey, out manifest);
            if (manifest is null)
            {
                var manifestBytes = File.ReadAllBytes(mPath);
                var signature = ModuleSigningKeys.DecodeSignature(File.ReadAllBytes(sPath));
                if (signature is null || !ModuleSigningKeys.VerifyManifest(manifestBytes, signature, trusted))
                    return new(ModuleVerifyStatus.BadSignature);
                manifest = ModuleManifest.Parse(manifestBytes, out var err);
                if (manifest is null)
                    return new(ModuleVerifyStatus.BadManifest, Error: err);
                lock (SignatureCache)
                {
                    if (SignatureCache.Count > 64)
                        SignatureCache.Clear();
                    SignatureCache[cacheKey] = manifest;
                }
            }
            foreach (var f in manifest.Files)
            {
                var fi = new FileInfo(TargetPath(dir, f.Path));
                if (!fi.Exists)
                    return new(ModuleVerifyStatus.MissingFile, manifest, f.Path);
                if (fi.Length != f.Size)
                    return new(ModuleVerifyStatus.SizeMismatch, manifest, f.Path);
            }
            return new(ModuleVerifyStatus.Ok, manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(ModuleVerifyStatus.IoError, Error: ex.Message);
        }
    }

    /// <summary>Прочитать файл установленного пакета, сверив его sha256 с подписанным манифестом; не совпало или нет в манифесте — null.</summary>
    public static byte[]? ReadVerified(string dir, ModuleManifest manifest, string relativePath)
    {
        var f = manifest.Files.FirstOrDefault(x => string.Equals(x.Path, relativePath, StringComparison.OrdinalIgnoreCase));
        if (f is null)
            return null;
        var path = TargetPath(dir, f.Path);
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length != f.Size)
            return null;
        // 2026-12-24 (аудит №8, п. 4): проверенные байты — в кэше по (путь, размер, время изменения, sha256 манифеста): повторное открытие картинки не читает
        // файл до 32 МБ и не считает sha256 заново. Файл изменился (размер/время) — ключ другой, проверка заново.
        var key = string.Join("|", path, fi.Length, fi.LastWriteTimeUtc.Ticks, f.Sha256);
        lock (VerifiedBytes)
            if (VerifiedBytes.TryGetValue(key, out var cached))
                return cached;
        var bytes = File.ReadAllBytes(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), f.Sha256, StringComparison.OrdinalIgnoreCase))
            return null;
        lock (VerifiedBytes)
        {
            if (_verifiedBytesTotal + bytes.Length > VerifiedBytesMax)
            {
                VerifiedBytes.Clear();
                _verifiedBytesTotal = 0;
            }
            if (bytes.Length <= VerifiedBytesMax && VerifiedBytes.TryAdd(key, bytes))
                _verifiedBytesTotal += bytes.Length;
        }
        Interlocked.Increment(ref VerifiedHashesForTests);
        return bytes;
    }

    // 2026-12-24 (аудит №8, п. 4): кэш проверенных файлов пакетов (только сошедшиеся по sha256); предел памяти — 48 МБ, при переполнении очищается целиком.
    private static readonly Dictionary<string, byte[]> VerifiedBytes = new(StringComparer.OrdinalIgnoreCase);
    private static long _verifiedBytesTotal;
    private const long VerifiedBytesMax = 48L * 1024 * 1024;

    /// <summary>Сколько раз файл пакета читался с диска и сверялся по sha256 (только для тестов).</summary>
    internal static int VerifiedHashesForTests;

    /// <summary>Полный путь файла внутри папки; выход за её пределы — исключение (вторая линия защиты после IsSafeRelativePath).</summary>
    public static string TargetPath(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var baseDir = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            throw new IOException("путь вне папки пакета: " + relative);
        return full;
    }

    private static byte[]? ReadCapped(ZipArchiveEntry entry, long max)
    {
        if (entry.Length > max)
            return null;
        using var s = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + n > max)
                return null;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>sha256 и настоящий размер записи zip; читаем не больше заявленного + 1 байт (лживый заголовок не раздует диск и память).</summary>
    private static (string Hash, long Size) HashEntry(ZipArchiveEntry entry, long expected, string? writeTo)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var s = entry.Open();
        FileStream? output = null;
        try
        {
            if (writeTo is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(writeTo)!);
                output = new FileStream(writeTo, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            var buf = new byte[64 * 1024];
            long total = 0;
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                if (total > expected)
                    return ("", total);
                hasher.AppendData(buf, 0, n);
                output?.Write(buf, 0, n);
            }
            return (Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant(), total);
        }
        finally
        {
            output?.Dispose();
        }
    }
}
