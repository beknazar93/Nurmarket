using System.Text.Json;

namespace NurMarketKassa.Models.Pos;

/// <summary>
/// 2026-12-17 (сфера «Аптека», код pharmacy): карточка лекарства. Хранится на сервере в свободных атрибутах товара (<c>attributes</c>, как у «Автозапчастей»: ключ — латиница до 32 знаков,
/// значение — строка до 64 или число; до 30 атрибутов), колонок в pos_local.db нет (схему не меняем). Ключи: <c>inn</c> (МНН — действующее вещество), <c>drug_form</c> (форма: таблетки, капсулы…),
/// <c>drug_dose</c> (дозировка: «500 мг»), <c>drug_maker</c> (производитель), <c>rx_required</c> (1 — только по рецепту, 0 — без рецепта, числом). Чужие атрибуты кассой не трогаются:
/// перед записью свежий список читается с сервера и склеивается (<see cref="AutoPartAttrWire.Merge"/> с признаком аптеки).
/// </summary>
public sealed class PharmacyInfo
{
    public const string KeyInn = "inn";
    public const string KeyForm = "drug_form";
    public const string KeyDose = "drug_dose";
    public const string KeyMaker = "drug_maker";
    public const string KeyRx = "rx_required";
    public const int MaxValueLength = 64;

    /// <summary>МНН — международное непатентованное название (действующее вещество).</summary>
    public string Inn { get; set; } = "";
    public string Form { get; set; } = "";
    public string Dose { get; set; } = "";
    public string Maker { get; set; } = "";
    /// <summary>true — отпуск по рецепту; false — явная отметка «без рецепта»; null — сервер значения не хранит.</summary>
    public bool? Rx { get; set; }

    public bool IsEmpty => Inn.Length == 0 && Form.Length == 0 && Dose.Length == 0 && Maker.Length == 0 && Rx is null;

    public bool RxRequired => Rx == true;

    /// <summary>Ключи карточки лекарства, которыми владеет окно товара (остальные атрибуты сервера не трогаются).</summary>
    public static bool IsOwnedKey(string key) => key is KeyInn or KeyForm or KeyDose or KeyMaker or KeyRx;

    /// <summary>Мелкая строка плитки: «парацетамол · 500 мг · таблетки».</summary>
    public string Line => string.Join(" · ", new[] { Inn, Dose, Form }.Where(x => x.Length > 0));

    /// <summary>МНН совпадает с запросом (регистр не важен; запрос — начало слова или часть названия, от 2 знаков).</summary>
    public bool MatchesInn(string query)
    {
        var q = (query ?? "").Trim();
        return q.Length >= 2 && Inn.Length > 0 && Inn.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>Разобрать карточку из ответа сервера (products/list, products/{id}); null — у товара нет данных лекарства.</summary>
    public static PharmacyInfo? Parse(JsonElement product)
    {
        if (product.ValueKind != JsonValueKind.Object || !product.TryGetProperty("attributes", out var attrs) || attrs.ValueKind != JsonValueKind.Array)
            return null;
        var info = new PharmacyInfo();
        foreach (var a in attrs.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("key", out var kEl) || kEl.ValueKind != JsonValueKind.String)
                continue;
            var key = kEl.GetString()?.Trim() ?? "";
            if (!IsOwnedKey(key))
                continue;
            var value = ReadValue(a).Trim();
            switch (key)
            {
                case KeyInn: info.Inn = value; break;
                case KeyForm: info.Form = value; break;
                case KeyDose: info.Dose = value; break;
                case KeyMaker: info.Maker = value; break;
                case KeyRx:
                    info.Rx = value.ToLowerInvariant() switch { "1" or "true" => true, "0" or "false" => false, _ => null };
                    break;
            }
        }
        return info.IsEmpty ? null : info;
    }

    private static string ReadValue(JsonElement attr)
    {
        if (!attr.TryGetProperty("value", out var v))
            return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => "",
        };
    }

    /// <summary>Свои атрибуты для записи на сервер (пустые поля не пишутся; значение до 64 знаков). <c>rx_required</c> уходит числом 1/0 — только если отметка задана.</summary>
    public List<AutoPartAttr> BuildAttributes()
    {
        var result = new List<AutoPartAttr>();
        string Cut(string v) => v.Length <= MaxValueLength ? v : v[..MaxValueLength];
        void Add(string key, string value)
        {
            var text = (value ?? "").Trim();
            if (text.Length > 0)
                result.Add(new AutoPartAttr { Key = key, Value = Cut(text) });
        }
        Add(KeyInn, Inn);
        Add(KeyForm, Form);
        Add(KeyDose, Dose);
        Add(KeyMaker, Maker);
        if (Rx is { } rx)
            result.Add(new AutoPartAttr { Key = KeyRx, Value = rx ? "1" : "0", IsNumber = true });
        return result;
    }

    public PharmacyInfo Clone() => new() { Inn = Inn, Form = Form, Dose = Dose, Maker = Maker, Rx = Rx };
}

/// <summary>
/// 2026-12-17: мост между плиткой каталога (Core) и данными лекарств (Infrastructure, <c>PharmacyMetaStore</c>), как <see cref="AutoPartHub"/>. Вне сферы «Аптека» <see cref="Active"/> = false
/// и плитка выглядит как раньше.
/// </summary>
public static class PharmacyHub
{
    public static Func<string, PharmacyInfo?>? Lookup { get; set; }
    public static Func<bool>? IsActive { get; set; }
    /// <summary>Короткая подпись значка «по рецепту» (на языке кассы).</summary>
    public static Func<string>? RxBadge { get; set; }

    public static bool Active => IsActive?.Invoke() ?? false;

    /// <summary>Данные лекарства по id товара — только в сфере «Аптека».</summary>
    public static PharmacyInfo? Of(string? productId) =>
        string.IsNullOrEmpty(productId) || !Active ? null : Lookup?.Invoke(productId);
}
