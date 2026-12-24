using System.Security.Cryptography;

namespace NurMarketKassa.Services.Packages;

/// <summary>2026-12-23 (ТЗ «Докачка модулей», раздел 3.1): открытые ключи подписи пакетов модулей, зашитые в программу.
/// Закрытый ключ — только офлайн у владельца (Documents\NurMarket-keys\modules-signing), его использует tools/release/pack_module.py.
/// Подпись: ECDSA P-256 над SHA-256, формат DER (ASN.1 SEQUENCE{r,s}) в base64; на всякий случай принимается и «сырой» r||s (64 байта).
/// key_id = «nurcrm-mod-» + первые 16 hex от sha256 открытого ключа (SubjectPublicKeyInfo, DER).</summary>
public static class ModuleSigningKeys
{
    /// <summary>Основной ключ (создан 20.12.2026, key_id nurcrm-mod-d03ae056a7fb8356).</summary>
    private const string PrimarySpki = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEhB1l1eAAJimzhpwuJJWE6hfG9tNwgwll7IUcYZLCmXPEnTVNk9fuwqIC/9KIavJzvGtrvMLb8vUWd5mVnKLZmQ==";

    /// <summary>Запасной ключ на случай утечки основного (раздел 3.1 ТЗ): при утечке основного пакеты переподписываются запасным без ожидания нового выпуска.
    /// 2026-12-23 (аудит №7, М-2): создан офлайн, key_id nurcrm-mod-56bf59db4df30fba; закрытая часть — только Documents\NurMarket-keys\modules-signing\reserve.</summary>
    private const string ReserveSpki = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEfKPJxqj82uV0LlaJeVgVDuCTeY4+TR76majsMmzHUMVXGpS/MuQphjZCq0ianQqAhnrx7Ma2ZhMLuClU4YUdhA==";

    private static readonly Lazy<IReadOnlyList<byte[]>> Embedded = new(() =>
        new[] { PrimarySpki, ReserveSpki }.Where(s => s.Length > 0).Select(Convert.FromBase64String).ToArray());

    /// <summary>Ключи, которым доверяет касса (SPKI DER).</summary>
    public static IReadOnlyList<byte[]> Trusted => Embedded.Value;

    public static string KeyId(byte[] spki) => "nurcrm-mod-" + Convert.ToHexString(SHA256.HashData(spki))[..16].ToLowerInvariant();

    // ── 2026-12-24 (аудит №8, п. 4): назначение подписи (domain separation). Подписываются байты «префикс + данные», префикс у манифеста, каталога и списка отзыва
    // свой — подпись одного вида нельзя выдать за другой, даже если форматы когда-нибудь совпадут. tools/release/pack_module.py подписывает так же. ──
    public const string ManifestDomain = "nurcrm-manifest-v1\n";
    public const string CatalogDomain = "nurcrm-catalog-v1\n";
    public const string RevocationDomain = "nurcrm-key-revocation-v1\n";

    /// <summary>2026-12-24: манифесты, подписанные до префикса (образец meat_counter.content 1.0.0, 23.12), принимаются и без него — до переподписи всех пакетов.
    /// Каталог и список отзыва — только с префиксом.
    /// 2026-12-24 (аудит кассы №9, М-2): ВЫКЛЮЧИТЬ (false) в выпуске после 31.01.2027 — к этому сроку образец meat_counter.content переподписать с префиксом
    /// (tools/release/pack_module.py, ключ — только у владельца офлайн). До выключения каждый приём старой подписи пишет WARNING в журнал (один раз на подпись за запуск).</summary>
    // 2026-12-24 (аудит №10, М1): пункт чек-листа выпуска — docs/AI_HANDOFF.md, раздел 4.3, шаг 1а.
    public const bool AcceptLegacyManifest = true;

    /// <summary>2026-12-24 (аудит №9, М-2): дата, после которой флаг <see cref="AcceptLegacyManifest"/> должен быть выключен (проверка в тестах напоминает).</summary>
    public static readonly DateTime LegacyManifestSunsetUtc = new(2027, 1, 31, 0, 0, 0, DateTimeKind.Utc);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> LegacyLogged = new(StringComparer.Ordinal);

    public static byte[] WithDomain(string domain, ReadOnlySpan<byte> data)
    {
        var prefix = System.Text.Encoding.ASCII.GetBytes(domain);
        var all = new byte[prefix.Length + data.Length];
        prefix.CopyTo(all, 0);
        data.CopyTo(all.AsSpan(prefix.Length));
        return all;
    }

    /// <summary>Подпись манифеста: с префиксом назначения; старые (без префикса) — пока <see cref="AcceptLegacyManifest"/>.</summary>
    public static bool VerifyManifest(ReadOnlySpan<byte> manifest, byte[] signature, IReadOnlyList<byte[]> keys)
    {
        if (Verify(WithDomain(ManifestDomain, manifest), signature, keys))
            return true;
        if (!AcceptLegacyManifest || SignerOf(manifest, signature, keys) is not { } signer)
            return false;
        // 2026-12-24 (аудит №9, М-2): старая подпись без префикса принята — видно в журнале, чтобы не забыть переподписать пакет и выключить флаг
        if (LegacyLogged.TryAdd(Convert.ToHexString(SHA256.HashData(signature)), 0))
            PosLogger.Log($"Модули: манифест принят по СТАРОЙ подписи без префикса назначения (ключ {signer}) — пакет нужно переподписать; приём старых подписей выключается после {LegacyManifestSunsetUtc:dd.MM.yyyy}.", "WARNING");
        return true;
    }

    /// <summary>Подпись <paramref name="signature"/> над <paramref name="data"/> верна хотя бы для одного ключа.</summary>
    public static bool Verify(ReadOnlySpan<byte> data, byte[] signature, IReadOnlyList<byte[]> keys) => SignerOf(data, signature, keys) is not null;

    /// <summary>2026-12-24: key_id ключа, которым подписано (null — ни один не подошёл).</summary>
    public static string? SignerOf(ReadOnlySpan<byte> data, byte[] signature, IReadOnlyList<byte[]> keys)
    {
        if (signature.Length is < 8 or > 256)
            return null;
        foreach (var spki in keys)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
                if (ecdsa.KeySize != 256)
                    continue;
                if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                    return KeyId(spki);
                if (signature.Length == 64 && ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    return KeyId(spki);
            }
            catch (CryptographicException)
            {
                // кривой ключ или подпись — просто «не подошло»
            }
        }
        return null;
    }

    /// <summary>Текст подписи (base64 одной строкой; пробелы и переводы строк игнорируются) → байты; не base64 — null.</summary>
    public static byte[]? DecodeSignature(byte[] fileBytes)
    {
        try
        {
            var text = System.Text.Encoding.ASCII.GetString(fileBytes).Trim();
            return text.Length == 0 ? null : Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
