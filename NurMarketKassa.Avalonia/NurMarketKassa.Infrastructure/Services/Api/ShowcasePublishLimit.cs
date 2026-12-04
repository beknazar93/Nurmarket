using System;
using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

/// <summary>2026-12-04 (ответ бэкенда): витрину можно публиковать ограниченное число раз в календарный месяц.
/// Сервер отдаёт publish_limit {limit, used, left, resets_on} в GET main/showcase/design/ и в отказе 429 на publish/.</summary>
public sealed record ShowcasePublishLimit(int Limit, int Used, int Left, DateTime? ResetsOn)
{
    /// <summary>Ищет publish_limit в ответе (в корне или внутри data). Нет поля (старый сервер) — null.</summary>
    public static ShowcasePublishLimit? Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        if (!root.TryGetProperty("publish_limit", out var p))
            return root.TryGetProperty("data", out var data) ? Parse(data) : null;
        if (p.ValueKind != JsonValueKind.Object || Number(p, "limit") is not { } limit || limit <= 0)
            return null;
        var used = Number(p, "used");
        var left = Number(p, "left") ?? (used is { } u ? limit - u : null);
        if (left is not { } rest)
            return null;
        // 2026-12-04 (проверка сфер): суперпользователю сервер шлёт остаток больше самого лимита (999 из 3) — ограничения нет, не показываем.
        if (rest > limit)
            return null;
        rest = Math.Max(0, rest);
        DateTime? resets = p.TryGetProperty("resets_on", out var r) && r.ValueKind == JsonValueKind.String
            && DateTime.TryParse(r.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                ? at.Date
                : null;
        return new ShowcasePublishLimit(limit, used ?? limit - rest, rest, resets);
    }

    /// <summary>Остаток после удачной публикации, если сервер не прислал новое значение.</summary>
    public ShowcasePublishLimit AfterPublish() => this with { Used = Used + 1, Left = Math.Max(0, Left - 1) };

    private static int? Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}
