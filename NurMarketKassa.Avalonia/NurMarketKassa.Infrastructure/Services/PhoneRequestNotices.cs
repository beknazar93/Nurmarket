using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (задача бэкенда: «укажите номер телефона»): напоминания type=phone_request из /api/main/notifications/ и сохранение номера в профиль.
/// Показываются только владельцу и администратору; «прочитано» (is_read) не учитывается — напоминание убирают лишь кнопки «Сделано» и «Убрать» (DELETE).
/// Обычный колокольчик программы владельца серверные уведомления не читает (он про сроки и остатки), поэтому этот тип ему не мешает.</summary>
public static class PhoneRequestNotices
{
    public const string Type = "phone_request";

    public sealed record Notice(string Id, string Title, string Message);

    public static string PhoneError => Tr.T(
        "Проверьте номер: от 9 до 15 цифр; можно +, пробелы, скобки и дефисы.",
        "Номерди текшериңиз: 9дан 15ке чейин цифра; +, боштук, кашаа жана дефис болот.",
        "Check the number: 9 to 15 digits; +, spaces, brackets and hyphens are allowed.",
        "Numarayı kontrol edin: 9–15 rakam; +, boşluk, parantez ve tire kullanılabilir.",
        "Raqamni tekshiring: 9 tadan 15 tagacha raqam; +, bo'shliq, qavs va chiziqcha mumkin.");

    /// <summary>Номер 9–15 цифр (допустимы + в начале, пробелы, скобки, дефисы) в виде «+996…»: «0700 123 456» и «700123456» — местные номера Кыргызстана.</summary>
    public static bool TryNormalize(string? text, out string phone)
    {
        phone = "";
        var s = (text ?? "").Trim();
        var digits = new StringBuilder();
        var plus = false;
        foreach (var c in s)
        {
            if (c is >= '0' and <= '9')
                digits.Append(c);
            else if (c == '+' && !plus && digits.Length == 0)
                plus = true;
            else if (!(char.IsWhiteSpace(c) || c is '(' or ')' or '-'))
                return false;
        }
        var d = digits.ToString();
        if (d.Length is < 9 or > 15)
            return false;
        if (!plus)
        {
            if (d.StartsWith("00", StringComparison.Ordinal))
                d = d[2..];
            else if (d.Length == 10 && d[0] == '0')
                d = "996" + d[1..];
            else if (d.Length == 9)
                d = "996" + d;
        }
        if (d.Length is < 9 or > 15)
            return false;
        phone = "+" + d;
        return true;
    }

    /// <summary>Только владелец и администратор, вошедшие в NurCRM (в автономном режиме сервера нет).</summary>
    public static bool RoleAllows(JsonElement userPayload, bool autonomousSession) =>
        !autonomousSession && userPayload.ValueKind == JsonValueKind.Object && PermissionService.IsOwnerOrAdmin(userPayload);

    /// <summary>results[] (или сам массив); записи другого типа отбрасываются — фильтр type= в схеме сервера не описан.</summary>
    public static IReadOnlyList<Notice> Parse(JsonElement body)
    {
        var rows = body;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("results", out var results))
            rows = results;
        var list = new List<Notice>();
        if (rows.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !string.Equals(Text(row, "type"), Type, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Text(row, "id") is { Length: > 0 } id)
                list.Add(new Notice(id, Text(row, "title"), Text(row, "message")));
        }
        return list;

        static string Text(JsonElement row, string key) =>
            !row.TryGetProperty(key, out var v) ? ""
            : v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim()
            : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";
    }

    /// <summary>Список напоминаний; null — узнать не удалось (нет связи, сервер не ответил): молча, ничего не меняем.</summary>
    public static async Task<IReadOnlyList<Notice>?> LoadAsync(NurMarketApiClient api, CancellationToken ct = default)
    {
        try
        {
            var body = await api.RequestAsync(HttpMethod.Get, "api/main/notifications/", null,
                new Dictionary<string, string> { ["type"] = Type, ["limit"] = "10" }, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return Parse(body);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Напоминание о телефоне не проверено: {ex.GetType().Name}", "DEBUG");
            return null;
        }
    }

    /// <summary>PATCH профиля; ошибка — исключение (напоминание остаётся).</summary>
    public static Task SavePhoneAsync(NurMarketApiClient api, string phone, CancellationToken ct = default) =>
        api.RequestAsync(HttpMethod.Patch, "api/users/profile/", new Dictionary<string, object> { ["phone_number"] = phone }, null, ct, TimeSpan.FromSeconds(20));

    /// <summary>Удаляет все напоминания списка; false — хотя бы одно удалить не удалось. 404 — уже убрано (например, на сайте).</summary>
    public static async Task<bool> DeleteAsync(NurMarketApiClient api, IEnumerable<Notice> notices, CancellationToken ct = default)
    {
        var ok = true;
        foreach (var id in notices.Select(n => n.Id).Distinct(StringComparer.Ordinal).ToList())
        {
            try
            {
                await api.RequestAsync(HttpMethod.Delete, $"api/main/notifications/{Uri.EscapeDataString(id)}/", null, null, ct, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
            }
            catch (ApiException ex) when (ex.StatusCode == 404)
            {
                // уже нет
            }
            catch (Exception ex)
            {
                ok = false;
                PosLogger.Log($"Напоминание о телефоне не убрано: {ex.GetType().Name}", "WARNING");
            }
        }
        return ok;
    }
}
