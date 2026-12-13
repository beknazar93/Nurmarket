using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Billing;

/// <summary>2026-11-19 (сервер «оплата подписки ELQR», ответ Умара 19.11, раздел 2): статус счёта на оплату подписки. Окончательные — Paid / Expired / Cancelled / Error.</summary>
public enum BillingStatus { Pending, Processing, Paid, Expired, Cancelled, Error, Unknown }

/// <summary>Тариф из GET users/billing/config/ → plans. Решать по <see cref="Code"/> (start / standard / custom); <see cref="Name"/> — если сервер дал.</summary>
/// 2026-12-10 (ТЗ бэкенда 10.12, скидки за срок): Prices — plans[].prices {"1","3","6","12"} — готовая цена срока СО скидкой, БЕЗ комиссии банка; нет prices (старый сервер) — null.
/// Прежние price_year / year_paid_months («год = 10 месяцев») больше не читаются — сервер отдаёт их только для совместимости. name может быть объектом {ru,ky,en,tr,uz}.
public sealed record BillingPlanOption(string Code, string? Name, decimal PriceMonth, IReadOnlyDictionary<int, decimal>? Prices = null);

/// <summary>GET users/billing/config/: оплата доступна (<see cref="Available"/>), режим test (учебный банк, без денег) или live, комиссия банка, сроки, текущий тариф и дата «подписка до».
/// 2026-12-10: PeriodDiscounts — period_discounts {"3":5,"6":10,"12":20} (проценты), GiftMonths — gift_months {"12":1} (месяцы в подарок).</summary>
public sealed record BillingConfig(bool Available, string Mode, decimal BankFee, IReadOnlyList<int> Months, string? CurrentPlan, string? CurrentPlanName,
    DateTimeOffset? ValidUntil, IReadOnlyList<BillingPlanOption> Plans, int QrTtlSeconds, IReadOnlyDictionary<int, decimal>? PeriodDiscounts = null, IReadOnlyDictionary<int, int>? GiftMonths = null)
{
    /// <summary>2026-12-10: сервер отдал готовые цены сроков (plans[].prices) — выбор 1/3/6/12 мес. со скидкой. Нет — старый сервер: только 1 месяц по цене тарифа, свои расчёты скидок не делаем.</summary>
    public bool HasTermPrices => Plans.Any(p => p.Prices is { Count: > 0 });

    /// <summary>Сроки, которые можно выбрать для тарифа: с ценой от сервера; без prices — только 1 месяц.</summary>
    public IReadOnlyList<int> TermsFor(string? planCode)
    {
        var plan = Plans.FirstOrDefault(p => string.Equals(p.Code, planCode, StringComparison.OrdinalIgnoreCase));
        if (!HasTermPrices || plan?.Prices is not { Count: > 0 } prices)
            return [1];
        var terms = Months.Where(m => prices.ContainsKey(m)).ToList();
        return terms.Count > 0 ? terms : [1];
    }

    /// <summary>Цена срока БЕЗ комиссии банка: prices[срок]; для 1 месяца без prices — price_month. null — цены нет.</summary>
    public decimal? TermPrice(string? planCode, int months)
    {
        var plan = Plans.FirstOrDefault(p => string.Equals(p.Code, planCode, StringComparison.OrdinalIgnoreCase));
        if (plan is null)
            return null;
        if (plan.Prices is { } prices && prices.TryGetValue(months, out var price))
            return price;
        return months == 1 && plan.PriceMonth > 0 ? plan.PriceMonth : null;
    }

    /// <summary>Скидка срока в процентах (0 — нет).</summary>
    public decimal DiscountPercent(int months) => PeriodDiscounts is not null && PeriodDiscounts.TryGetValue(months, out var d) ? d : 0m;

    /// <summary>Месяцы в подарок за срок (0 — нет): у года сейчас 1, продление на 13 месяцев.</summary>
    public int GiftFor(int months) => GiftMonths is not null && GiftMonths.TryGetValue(months, out var g) ? g : 0;

    /// <summary>Учебный банк: кнопка «Учебная оплата (тест)» возможна только здесь (и только владельцу/админу). В боевом режиме её нет вообще.</summary>
    public bool IsTest => string.Equals(Mode, "test", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Строка счёта («Подписка NurCRM, 3 мес.», «Скидка», «Комиссия банка — 30 сом») — показывается как есть.</summary>
public sealed record BillingLine(string Title, decimal Amount);

/// <summary>Счёт на оплату подписки. QR-картинка и ссылка банка — данные платежа: в журнал не пишутся (ToString их не содержит).</summary>
public sealed class BillingInvoice
{
    public string InvoiceId { get; init; } = "";
    public BillingStatus Status { get; init; } = BillingStatus.Unknown;
    public string StatusRaw { get; init; } = "";
    public bool TestMode { get; init; }
    public string? PlanCode { get; init; }
    public string? PlanName { get; init; }
    public int Months { get; init; }
    /// <summary>2026-11-21: "month" | "year" (счёт на год = 12 месяцев по цене 10).</summary>
    public string? Period { get; init; }
    public decimal? PriceMonth { get; init; }
    public decimal? Subtotal { get; init; }
    public decimal? Discount { get; init; }
    /// <summary>2026-12-10: discount_percent счёта (5 / 10 / 20), gift_months (подарок у года) и extend_months (на сколько месяцев продлится подписка: у года 13). null — сервер не прислал.</summary>
    public decimal? DiscountPercent { get; init; }
    public int? GiftMonths { get; init; }
    public int? ExtendMonths { get; init; }
    public decimal? BankFee { get; init; }
    public decimal Amount { get; init; }
    public IReadOnlyList<BillingLine> Lines { get; init; } = [];
    public string? QrImageBase64 { get; init; }
    public string? QrLink { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? PaidAt { get; init; }
    public DateTimeOffset? ValidUntil { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    /// <summary>2026-12-13 (оплата платных модулей по QR): kind счёта — "modules" (оплата модуля), "subscription" или null (старый сервер: подписка). Счета модулей не показываются как продление подписки.</summary>
    public string? Kind { get; init; }
    /// <summary>Коды модулей счёта (modules[]); пусто — не модульный счёт.</summary>
    public IReadOnlyList<string> Modules { get; init; } = [];
    /// <summary>notice сервера — предупреждение, которое показывается ДО оплаты.</summary>
    public string? Notice { get; init; }

    /// <summary>Счёт на оплату модулей (kind == "modules").</summary>
    public bool IsModules => string.Equals(Kind, "modules", StringComparison.OrdinalIgnoreCase);

    public bool IsFinal => Status is BillingStatus.Paid or BillingStatus.Expired or BillingStatus.Cancelled or BillingStatus.Error;

    /// <summary>В журнал — только номер и статус (QR, ссылка, суммы не пишем).</summary>
    /// <summary>Копия счёта со статусом «истёк» — когда срок QR вышел, а сервер ещё не закрыл счёт (окно считает его просроченным у себя).</summary>
    public BillingInvoice AsExpired() => new()
    {
        InvoiceId = InvoiceId, Status = BillingStatus.Expired, StatusRaw = "expired", TestMode = TestMode, PlanCode = PlanCode, PlanName = PlanName, Months = Months, Period = Period,
        PriceMonth = PriceMonth, Subtotal = Subtotal, Discount = Discount, BankFee = BankFee, Amount = Amount, Lines = Lines, ExpiresAt = ExpiresAt, CreatedAt = CreatedAt,
        Kind = Kind, Modules = Modules, Notice = Notice,
    };

    public override string ToString() => $"BillingInvoice {InvoiceId} {StatusRaw}";
}

/// <summary>2026-12-13: расчёт оплаты модуля без счёта (POST invoices/ {kind:"modules", preview:true}): дни до конца оплаченного срока, «действует до», строки, комиссия банка, итог и notice. Всё считает сервер.</summary>
public sealed record BillingModulePreview(int Days, DateTimeOffset? Until, decimal? Subtotal, decimal? BankFee, decimal Amount, IReadOnlyList<BillingLine> Lines, string? Notice);

/// <summary>Разбор ответов сервера (internal — для тестов). Сервер присылает суммы и числом, и строкой «1500.00»; даты — ISO.</summary>
public static class BillingParser
{
    public static readonly int[] DefaultMonths = [1, 3, 6, 12];

    public static BillingStatus ParseStatus(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "pending" or "created" or "new" => BillingStatus.Pending,
        "processing" => BillingStatus.Processing,
        "paid" or "success" => BillingStatus.Paid,
        "expired" => BillingStatus.Expired,
        "cancelled" or "canceled" => BillingStatus.Cancelled,
        "error" or "failed" => BillingStatus.Error,
        _ => BillingStatus.Unknown,
    };

    public static BillingConfig ParseConfig(JsonElement root)
    {
        var months = new List<int>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("months", out var m) && m.ValueKind == JsonValueKind.Array)
            foreach (var x in m.EnumerateArray())
                if (Int(x) is { } n && n > 0 && !months.Contains(n))
                    months.Add(n);
        if (months.Count == 0)
            months.AddRange(DefaultMonths);
        months.Sort();

        var plans = new List<BillingPlanOption>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("plans", out var p) && p.ValueKind == JsonValueKind.Array)
            foreach (var item in p.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
                if (Str(item, "code") is { } code)
                    plans.Add(new BillingPlanOption(code, TariffApi.LocalName(item, "name") ?? TariffApi.LocalName(item, "plan_name"), Dec(item, "price_month") ?? Dec(item, "price") ?? 0m, PriceMap(item, "prices")));

        var discounts = PriceMap(root, "period_discounts");
        var gifts = PriceMap(root, "gift_months")?.ToDictionary(x => x.Key, x => (int)x.Value);

        // current_plan — код строкой или объект {code, name}
        string? currentCode = null, currentName = null;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("current_plan", out var cp))
        {
            if (cp.ValueKind == JsonValueKind.String)
                currentCode = cp.GetString()?.Trim();
            else if (cp.ValueKind == JsonValueKind.Object)
            {
                currentCode = Str(cp, "code");
                currentName = Str(cp, "name");
            }
        }
        currentName ??= Str(root, "current_plan_name");

        return new BillingConfig(
            Available: root.ValueKind == JsonValueKind.Object && root.TryGetProperty("available", out var av) && av.ValueKind == JsonValueKind.True,
            Mode: (Str(root, "mode") ?? "live").ToLowerInvariant(),
            BankFee: Dec(root, "bank_fee") ?? 30m,
            Months: months,
            CurrentPlan: string.IsNullOrWhiteSpace(currentCode) ? null : currentCode,
            CurrentPlanName: currentName,
            ValidUntil: Date(root, "valid_until"),
            Plans: plans,
            QrTtlSeconds: Int(root, "qr_ttl_seconds") ?? 1200,
            PeriodDiscounts: discounts,
            GiftMonths: gifts);
    }

    public static BillingInvoice ParseInvoice(JsonElement root)
    {
        var lines = new List<BillingLine>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array)
            foreach (var item in l.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
            {
                var title = Str(item, "title") ?? Str(item, "name") ?? Str(item, "label");
                if (title is not null)
                    lines.Add(new BillingLine(title, Dec(item, "amount") ?? 0m));
            }

        var statusRaw = Str(root, "status") ?? "";
        return new BillingInvoice
        {
            InvoiceId = Str(root, "invoice_id") ?? Str(root, "id") ?? "",
            Status = ParseStatus(statusRaw),
            StatusRaw = statusRaw,
            TestMode = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("test_mode", out var tm) && tm.ValueKind == JsonValueKind.True,
            PlanCode = Str(root, "plan"),
            PlanName = Str(root, "plan_name"),
            Months = Int(root, "months") ?? 0,
            Period = Str(root, "period"),
            PriceMonth = Dec(root, "price_month"),
            Subtotal = Dec(root, "subtotal"),
            Discount = Dec(root, "discount"),
            DiscountPercent = Dec(root, "discount_percent"),
            GiftMonths = Int(root, "gift_months"),
            ExtendMonths = Int(root, "extend_months"),
            BankFee = Dec(root, "bank_fee"),
            Amount = Dec(root, "amount") ?? 0m,
            Lines = lines,
            QrImageBase64 = Str(root, "qr_image"),
            QrLink = Str(root, "qr_link"),
            ExpiresAt = Date(root, "expires_at"),
            PaidAt = Date(root, "paid_at"),
            ValidUntil = Date(root, "valid_until"),
            Error = Str(root, "error"),
            CreatedAt = Date(root, "created_at"),
            Kind = Str(root, "kind")?.ToLowerInvariant(),
            Modules = ModuleCodes(root),
            Notice = Str(root, "notice"),
        };
    }

    /// <summary>2026-12-13: расчёт оплаты модуля. Строки — как у счёта; поля читаются терпимо (until или valid_until; дни — days).</summary>
    public static BillingModulePreview ParseModulePreview(JsonElement root)
    {
        var lines = new List<BillingLine>();
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array)
            foreach (var item in l.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
            {
                var title = Str(item, "title") ?? Str(item, "name") ?? Str(item, "label");
                if (title is not null)
                    lines.Add(new BillingLine(title, Dec(item, "amount") ?? 0m));
            }
        return new BillingModulePreview(Int(root, "days") ?? 0, Date(root, "until") ?? Date(root, "valid_until"), Dec(root, "subtotal"), Dec(root, "bank_fee"), Dec(root, "amount") ?? 0m, lines, Str(root, "notice"));
    }

    /// <summary>modules[] счёта: строки-коды или объекты {id|code}.</summary>
    private static IReadOnlyList<string> ModuleCodes(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("modules", out var m) || m.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var x in m.EnumerateArray())
        {
            var code = x.ValueKind == JsonValueKind.String ? x.GetString()?.Trim() : x.ValueKind == JsonValueKind.Object ? Str(x, "id") ?? Str(x, "code") : null;
            if (!string.IsNullOrWhiteSpace(code))
                list.Add(code!);
        }
        return list;
    }

    /// <summary>История: массив счетов или страница {results:[…]}.</summary>
    public static IReadOnlyList<BillingInvoice> ParseInvoiceList(JsonElement root)
    {
        var array = root.ValueKind == JsonValueKind.Array ? root
            : root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r
            : default;
        if (array.ValueKind != JsonValueKind.Array)
            return [];
        return array.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(ParseInvoice).ToList();
    }

    /// <summary>Картинка QR из base64 (допускается префикс «data:image/png;base64,»). Не base64 — null.</summary>
    public static byte[]? DecodeQr(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;
        var s = base64.Trim();
        var comma = s.IndexOf(',');
        if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            s = s[(comma + 1)..];
        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static string? Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        var text = v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Объект вида {"1":3600,"3":"10260.00"} (ключ — число месяцев, значение — число или строка) → словарь. Нет объекта или нет ни одной пары — null.</summary>
    internal static Dictionary<int, decimal>? PriceMap(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object)
            return null;
        var map = new Dictionary<int, decimal>();
        foreach (var pair in obj.EnumerateObject())
            if (int.TryParse(pair.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key) && key > 0 && Dec(obj, pair.Name) is { } value)
                map[key] = value;
        return map.Count > 0 ? map : null;
    }

    internal static decimal? Dec(JsonElement e, string name)
    {
        var s = Str(e, name);
        return s is not null && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static int? Int(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? Int(v) : null;

    private static int? Int(JsonElement v) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n
        : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s
        : null;

    /// <summary>Дата или дата-время ISO; без часового пояса — как местное время.</summary>
    internal static DateTimeOffset? Date(JsonElement e, string name)
    {
        var s = Str(e, name);
        return s is not null && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
    }
}
