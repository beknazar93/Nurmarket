using System.Collections.Generic;
// 2026-12-23 (ответ бэкенда #0019a): токен подтверждения PIN владельца/админа (users/auth/pin/verify/) для повтора продажи в минус.
// Сервер пока проверяет X-Confirm-Token только у accept_late, но для allow_negative_stock его надо слать (пригодится, когда проверку включат).
// Токен не одноразовый (5 мин) и привязан к вошедшему пользователю — касса держит его только на один повтор чека и забывает сразу после него
// и при смене кассира. PIN и токен в журнал не пишутся.
namespace NurMarketKassa.Services;

public static class OwnerPinConfirm
{
    private static readonly object Gate = new();
    private static string? _token;
    private static string? _userId;
    private static DateTime _atUtc;

    /// <summary>Срок, после которого токен не используется (сервер: expires_in = 300 с; запас 30 с).</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(270);

    public static void Set(string? token)
    {
        lock (Gate)
        {
            _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
            _userId = PosApp.CurrentUserId;
            _atUtc = DateTime.UtcNow;
        }
    }

    public static void Clear()
    {
        lock (Gate)
            _token = null;
    }

    // 2026-12-23 (аудит №7, Д-2): токен для одного чека очереди («Некорректные чеки» → «Провести в минус по PIN»). Досылка идёт из SyncService,
    // а не из окна, поэтому общий Current для неё не годится: токен привязан к ключу чека (Idempotency-Key), живёт те же 270 с и забывается
    // сразу после попытки досылки этого чека (SyncService) или при смене кассира. В базу не пишется.
    private static readonly Dictionary<string, (string Token, string? UserId, DateTime AtUtc)> ByKey = new(StringComparer.Ordinal);

    public static void SetForKey(string? idempotencyKey, string? token)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return;
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(token))
                ByKey.Remove(idempotencyKey.Trim());
            else
                ByKey[idempotencyKey.Trim()] = (token.Trim(), PosApp.CurrentUserId, DateTime.UtcNow);
        }
    }

    public static void ClearForKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return;
        lock (Gate)
            ByKey.Remove(idempotencyKey.Trim());
    }

    /// <summary>Токен этого чека: тот же вошедший пользователь и не старше <see cref="Lifetime"/>; иначе null (и забывается).</summary>
    public static string? ForKey(string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return null;
        lock (Gate)
        {
            var key = idempotencyKey.Trim();
            if (!ByKey.TryGetValue(key, out var item))
                return null;
            if (!string.Equals(item.UserId, PosApp.CurrentUserId, StringComparison.Ordinal) || DateTime.UtcNow - item.AtUtc > Lifetime)
            {
                ByKey.Remove(key);
                return null;
            }
            return item.Token;
        }
    }

    /// <summary>Токен для заголовка X-Confirm-Token: только для того же вошедшего пользователя и не старше <see cref="Lifetime"/>; иначе null (и забывается).</summary>
    public static string? Current
    {
        get
        {
            lock (Gate)
            {
                if (_token is null)
                    return null;
                if (!string.Equals(_userId, PosApp.CurrentUserId, StringComparison.Ordinal) || DateTime.UtcNow - _atUtc > Lifetime)
                {
                    _token = null; // сменился кассир или срок вышел
                    return null;
                }
                return _token;
            }
        }
    }
}
