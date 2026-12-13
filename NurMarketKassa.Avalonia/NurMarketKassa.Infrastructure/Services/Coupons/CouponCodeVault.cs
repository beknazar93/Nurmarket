using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: коды выданных купонов — ТОЛЬКО на этом компьютере и только зашифрованно (<see cref="PortableSecret"/>: DPAPI на Windows, AES-GCM на Linux/Android,
/// как сохранённые входы по QR-бейджу). В общих настройках компании кода нет — там один хэш, поэтому «напечатать ещё раз» работает на том ПК, где купон выдан.
/// Нет записи (купон выдан на другом ПК, файл повреждён) — окно предложит выдать такой же купон заново. Код в журнал не пишется.</summary>
public sealed class CouponCodeVault
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NurMarketKassa:CouponCodeVault:v1");
    private const int MaxEntries = 600;

    private readonly string _path;
    private readonly object _gate = new();

    public CouponCodeVault(string path) => _path = path;

    private static CouponCodeVault? _default;

    public static CouponCodeVault Default => _default ??= new CouponCodeVault(Path.Combine(AppPaths.KassaLocal, "coupon-codes.dat"));

    public void Save(string couponId, string code)
    {
        if (string.IsNullOrWhiteSpace(couponId) || string.IsNullOrWhiteSpace(code))
            return;
        lock (_gate)
        {
            var all = Read();
            all[couponId.Trim()] = code.Trim().ToUpperInvariant();
            while (all.Count > MaxEntries)
                all.Remove(all.Keys.First());
            Write(all);
        }
    }

    public string? TryGet(string couponId)
    {
        lock (_gate)
            return Read().TryGetValue(couponId.Trim(), out var code) ? code : null;
    }

    /// <summary>Оставить коды только живых купонов (реестр почищен при выдаче).</summary>
    public void Prune(IReadOnlyCollection<string> liveCouponIds)
    {
        lock (_gate)
        {
            var all = Read();
            if (all.Keys.ToList().Where(id => !liveCouponIds.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList() is { Count: > 0 } dead)
            {
                foreach (var id in dead)
                    all.Remove(id);
                Write(all);
            }
        }
    }

    private Dictionary<string, string> Read()
    {
        try
        {
            if (!File.Exists(_path))
                return new(StringComparer.OrdinalIgnoreCase);
            var data = File.ReadAllBytes(_path);
            var plain = PortableSecret.Unprotect(data, Entropy);
            try
            {
                return JsonSerializer.Deserialize<Dictionary<string, string>>(plain) is { } map
                    ? new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase)
                    : new(StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException)
        {
            PosLogger.Log($"Коды купонов этого ПК не прочитаны ({ex.GetType().Name}) — «напечатать ещё раз» для них недоступно.", "WARNING");
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Write(Dictionary<string, string> all)
    {
        try
        {
            if (all.Count == 0)
            {
                if (File.Exists(_path))
                    File.Delete(_path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var plain = JsonSerializer.SerializeToUtf8Bytes(all);
            byte[] secret = [];
            try
            {
                secret = PortableSecret.Protect(plain, Entropy);
                var tmp = _path + ".tmp";
                File.WriteAllBytes(tmp, secret);
                File.Move(tmp, _path, overwrite: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                if (secret.Length > 0)
                    CryptographicOperations.ZeroMemory(secret);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            PosLogger.Log($"Коды купонов этого ПК не записаны ({ex.GetType().Name}).", "WARNING");
        }
    }
}
