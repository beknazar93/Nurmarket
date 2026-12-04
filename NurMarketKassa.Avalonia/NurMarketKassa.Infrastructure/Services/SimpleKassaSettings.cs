namespace NurMarketKassa.Services;

// 2026-12-04 (отзывы клиентов, образец — касса на моноблоке с крупными кнопками): «Простая касса» — облегчённый вид с рядом главных
// кнопок, остальное в «Ещё». Здесь только настройки и правила набора кнопок (без интерфейса), чтобы их проверяли обычные тесты.

/// <summary>Настройки «Простой кассы» на этом компьютере. null в UserPreferences — режим ни разу не включали: обычная касса и файл настроек не меняются.</summary>
public sealed class SimpleKassaSettings
{
    public bool Enabled { get; set; }

    /// <summary>Подписи горячих клавиш на кнопках (в том числе на сенсоре). По умолчанию выключены.</summary>
    public bool ShowKeys { get; set; }

    /// <summary>Главные кнопки по порядку; null — набор по умолчанию (<see cref="SimpleKassaRules.DefaultButtons"/>).</summary>
    public List<string>? Buttons { get; set; }

    /// <summary>Свои клавиши кнопок: «действие → сочетание», пустая строка — клавиша снята; нет записи — по умолчанию.</summary>
    public Dictionary<string, string>? Keys { get; set; }

    /// <summary>«Моя панель» — свои кнопки товаров и действий, как кнопки на весах.</summary>
    public List<SimpleKassaPanelItem>? Panel { get; set; }

    public SimpleKassaSettings Clone() => new()
    {
        Enabled = Enabled,
        ShowKeys = ShowKeys,
        Buttons = Buttons?.ToList(),
        Keys = Keys is null ? null : new Dictionary<string, string>(Keys),
        Panel = Panel?.Select(x => new SimpleKassaPanelItem { Kind = x.Kind, Id = x.Id, Title = x.Title }).ToList(),
    };
}

/// <summary>Кнопка «Моей панели»: товар (Id — код товара, Title — название на момент добавления) или действие кассы (Id — код действия).</summary>
public sealed class SimpleKassaPanelItem
{
    public const string ProductKind = "product";
    public const string ActionKind = "action";

    public string Kind { get; set; } = ActionKind;
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
}

/// <summary>Место кнопки в сетке главных кнопок.</summary>
public readonly record struct SimpleKassaCell(string Id, int Row, int Column, int Span);

public static class SimpleKassaRules
{
    public const string Quick = "quick";
    public const string Quantity = "qty";
    public const string Plus = "plus";
    public const string Edit = "edit";
    public const string Defer = "defer";
    public const string More = "more";
    public const string Minus = "minus";
    public const string Universal = "universal";
    public const string Delete = "delete";
    public const string Pay = "pay";

    public const string Discount = "discount";
    public const string Wholesale = "wholesale";
    public const string NewReceipt = "newreceipt";
    public const string ClearReceipt = "clear";
    public const string DeferredList = "deferred";
    public const string Restore = "restore";
    public const string PayDebt = "paydebt";
    public const string Return = "return";
    public const string History = "history";
    public const string LastReceipt = "lastreceipt";
    public const string WriteOff = "writeoff";
    public const string Cash = "cash";

    public const int Columns = 4;
    public const int MaxButtons = 15; // с широкой «Оплатой» — не больше 4 рядов по 4
    public const int MaxPanelItems = 24;

    /// <summary>Все действия, которые можно поставить в главный ряд или на «Мою панель».</summary>
    public static IReadOnlyList<string> AllActions { get; } =
    [
        Quick, Quantity, Plus, Edit, Defer, More, Minus, Universal, Delete, Pay,
        Discount, Wholesale, NewReceipt, ClearReceipt, DeferredList, Restore, PayDebt, Return, History, LastReceipt, WriteOff, Cash,
    ];

    /// <summary>Набор по образцу: [пусто][Быстрые товары][Количество][+] / [Изменить][Отложка][Доп. функции][−] / [Универсальный][Удалить][Оплата ×2].</summary>
    public static IReadOnlyList<string> DefaultButtons { get; } = [Quick, Quantity, Plus, Edit, Defer, More, Minus, Universal, Delete, Pay];

    private static readonly Dictionary<string, string> DefaultKeys = new()
    {
        [Quick] = "F2", [Quantity] = "F3", [Edit] = "F4", [Defer] = "F6", [Universal] = "F7", [More] = "F8",
    };

    public static bool IsKnown(string? id) => id is not null && AllActions.Contains(id);

    /// <summary>Только известные действия без повторов; «Оплата» и «Доп. функции» есть всегда — без них из режима не выйти и чек не провести.</summary>
    public static List<string> NormalizeButtons(IEnumerable<string>? saved)
    {
        var list = (saved ?? DefaultButtons).Where(IsKnown).Distinct().ToList();
        if (list.Count == 0)
            return DefaultButtons.ToList();
        // сначала освобождаем место под обязательные кнопки
        var need = (list.Contains(Pay) ? 0 : 1) + (list.Contains(More) ? 0 : 1);
        for (var i = list.Count - 1; i >= 0 && list.Count + need > MaxButtons; i--)
            if (list[i] is not (Pay or More))
                list.RemoveAt(i);
        if (!list.Contains(Pay))
            list.Add(Pay);
        if (!list.Contains(More))
            list.Insert(list.IndexOf(Pay), More);
        return list;
    }

    /// <summary>Раскладка по сетке в <see cref="Columns"/> колонки: «Оплата» занимает две. Если она последняя — пустые места
    /// уходят в начало, чтобы нижний ряд был полным и «Оплата» стояла в правом нижнем углу (как на образце).</summary>
    public static IReadOnlyList<SimpleKassaCell> Arrange(IReadOnlyList<string> buttons)
    {
        var offset = 0;
        if (buttons.Count > 0 && buttons[^1] == Pay)
            offset = (Columns - (buttons.Count + 1) % Columns) % Columns;
        var cells = new List<SimpleKassaCell>(buttons.Count);
        var position = offset;
        foreach (var id in buttons)
        {
            var span = id == Pay ? 2 : 1;
            if (position % Columns + span > Columns)
                position += Columns - position % Columns;
            cells.Add(new SimpleKassaCell(id, position / Columns, position % Columns, span));
            position += span;
        }
        return cells;
    }

    /// <summary>Сочетание кнопки: своё (пустая строка — снято) или по умолчанию. Клавиша по умолчанию, которую кассир отдал другой кнопке, не действует.</summary>
    public static string KeyFor(SimpleKassaSettings? settings, string id)
    {
        if (settings?.Keys is { } keys)
        {
            if (keys.TryGetValue(id, out var own))
                return own?.Trim() ?? "";
            if (DefaultKeys.TryGetValue(id, out var fallback) && keys.Any(x => string.Equals(x.Value, fallback, StringComparison.OrdinalIgnoreCase)))
                return "";
        }
        return DefaultKeys.GetValueOrDefault(id, "");
    }

    /// <summary>«Моя панель»: известные действия и товары с кодом, без повторов, не больше <see cref="MaxPanelItems"/>.</summary>
    public static List<SimpleKassaPanelItem> NormalizePanel(IEnumerable<SimpleKassaPanelItem>? saved) =>
        (saved ?? [])
        .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Id)
                    && (x.Kind == SimpleKassaPanelItem.ProductKind || (x.Kind == SimpleKassaPanelItem.ActionKind && IsKnown(x.Id))))
        .DistinctBy(x => x.Kind + ":" + x.Id)
        .Take(MaxPanelItems)
        .ToList();
}
