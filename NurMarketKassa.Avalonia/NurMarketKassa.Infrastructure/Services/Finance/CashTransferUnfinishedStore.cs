using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Finance;

/// <summary>
/// 2026-12-28 (аудит денег/остатков, п. 3): незавершённый перевод денег (запрос ушёл, ответа сервера нет) хранится в файле, а не только в памяти окна.
/// Раньше после падения/перезапуска кассы «повтор» уходил с новым Idempotency-Key — сервер мог провести перевод второй раз.
/// Файл: <c>%APPDATA%\NurMarketKassa\cash_transfer_unfinished.json</c> (через AppPaths; база не трогается). Хранится: сумма, счета, смены, комментарий, ключ, пользователь, аккаунт, время.
/// Очищается ответом сервера (успех или явный отказ). Срок жизни — <see cref="Ttl"/>: позже повтор тем же ключом уже ничего не гарантирует,
/// запись выбрасывается с отметкой в журнале (кассир проверяет «Историю переводов»). Чужой пользователь или другой аккаунт запись не берёт.
/// </summary>
public static class CashTransferUnfinishedStore
{
    /// <summary>Сколько живёт незавершённый перевод.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private static readonly object Gate = new();

    /// <summary>Только для тестов: другой путь файла (null — обычный).</summary>
    internal static string? PathOverride { get; set; }

    /// <summary>Только для тестов: «сейчас» (null — DateTime.UtcNow).</summary>
    internal static Func<DateTime>? NowOverride { get; set; }

    private static DateTime UtcNow => NowOverride?.Invoke() ?? DateTime.UtcNow;

    private static string FilePath => PathOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "cash_transfer_unfinished.json");

    private static string Account() => ServerCapabilities.AccountKey();

    /// <summary>Запомнить перевод перед отправкой (тот же ключ — перезапись). Ошибка записи — в журнал, отправку не останавливаем.</summary>
    public static void Save(string key, CashTransferRequest request, string? userId)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        var dto = new Dto
        {
            Key = key,
            UserId = userId ?? "",
            Account = Account(),
            SavedAtUtc = UtcNow,
            FromCashbox = request.FromCashbox,
            ToCashbox = request.ToCashbox,
            Amount = request.Amount,
            Comment = request.Comment,
            FromShift = request.FromShift,
            ToShift = request.ToShift,
            AllowNegative = request.AllowNegative,
        };
        try
        {
            lock (Gate)
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(dto));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Перевод денег: незавершённый перевод не сохранён в файл ({ex.GetType().Name}) — после перезапуска его повтор пойдёт новым ключом.", "WARNING");
        }
    }

    /// <summary>Незавершённый перевод этого пользователя и аккаунта (ключ и запрос); нет, чужой или просрочен — null (просроченный удаляется).</summary>
    public static (string Key, CashTransferRequest Request)? TryLoad(string? userId)
    {
        Dto? dto;
        lock (Gate)
        {
            try
            {
                var text = AtomicFile.ReadAllText(FilePath);
                dto = string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<Dto>(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
        if (dto is null || string.IsNullOrWhiteSpace(dto.Key) || string.IsNullOrWhiteSpace(dto.FromCashbox) || string.IsNullOrWhiteSpace(dto.ToCashbox) || dto.Amount <= 0m)
            return null;
        if (UtcNow - dto.SavedAtUtc > Ttl)
        {
            PosLogger.Log($"Перевод денег: незавершённый перевод {dto.Amount:0.00} от {dto.SavedAtUtc:u} старше {Ttl.TotalHours:0} ч — забыт; проверьте «Историю переводов».", "WARNING");
            Clear(dto.Key);
            return null;
        }
        if (!string.Equals(dto.UserId, userId ?? "", StringComparison.Ordinal) || !string.Equals(dto.Account, Account(), StringComparison.Ordinal))
            return null;
        return (dto.Key, new CashTransferRequest(dto.FromCashbox!, dto.ToCashbox!, dto.Amount, dto.Comment, dto.FromShift, dto.ToShift, dto.AllowNegative));
    }

    /// <summary>Сервер ответил (успех или отказ) — забыть перевод с этим ключом. Ключ не совпал (в файле уже другой перевод) — не трогаем.</summary>
    public static void Clear(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                var text = AtomicFile.ReadAllText(path);
                if (text is not null)
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<Dto>(text) is { Key: { } k } && !string.Equals(k, key, StringComparison.Ordinal))
                            return;
                    }
                    catch (JsonException)
                    {
                        // испорченный файл — удаляем
                    }
                }
                if (File.Exists(path))
                    File.Delete(path);
                if (File.Exists(path + ".bak"))
                    File.Delete(path + ".bak");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Перевод денег: отметка незавершённого перевода не удалена ({ex.GetType().Name}).", "WARNING");
        }
    }

    private sealed class Dto
    {
        [JsonPropertyName("key")] public string? Key { get; set; }
        [JsonPropertyName("user")] public string? UserId { get; set; }
        [JsonPropertyName("account")] public string? Account { get; set; }
        [JsonPropertyName("saved_at_utc")] public DateTime SavedAtUtc { get; set; }
        [JsonPropertyName("from_cashbox")] public string? FromCashbox { get; set; }
        [JsonPropertyName("to_cashbox")] public string? ToCashbox { get; set; }
        [JsonPropertyName("amount")] public decimal Amount { get; set; }
        [JsonPropertyName("comment")] public string? Comment { get; set; }
        [JsonPropertyName("from_shift")] public string? FromShift { get; set; }
        [JsonPropertyName("to_shift")] public string? ToShift { get; set; }
        [JsonPropertyName("allow_negative")] public bool AllowNegative { get; set; }
    }
}
