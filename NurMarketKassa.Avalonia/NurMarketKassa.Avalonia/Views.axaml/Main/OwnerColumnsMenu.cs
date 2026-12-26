using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-25 (сравнение с UMAG, волна 2, п. 2): общая кнопка «Колонки ▾» для таблиц программы владельца — вынесена из реестра «Приходов» (волна 1),
/// чтобы «Склад» и следующие таблицы брали тот же механизм, а не копию. Галочки по колонкам, которые можно прятать, и «Показать все»; выбор хранится в
/// <see cref="OwnerColumnPrefs"/> (owner-columns.json через AppPaths) по постоянному ключу колонки — смена языка выбор не сбрасывает.</summary>
public static class OwnerColumnsMenu
{
    public static string Text => Tr.T("Колонки ▾", "Мамычалар ▾", "Columns ▾", "Sütunlar ▾", "Ustunlar ▾");

    /// <param name="host">Окно/вид, к которому привязан стиль кнопки.</param>
    /// <param name="name">Имя кнопки (для проверок).</param>
    /// <param name="automationName">Имя для диктора на текущем языке.</param>
    /// <param name="tableKey">Ключ таблицы в owner-columns.json (может зависеть от вида таблицы).</param>
    /// <param name="columns">Колонки, которые можно прятать: постоянный ключ и надпись.</param>
    /// <param name="apply">Перестроить таблицу после изменения выбора.</param>
    /// <param name="isShown">Видна ли колонка на самом деле (окно может прятать её само, например узкая таблица) — так галочка не врёт.</param>
    /// <param name="unavailable">2026-12-26 (аудит владельца, «Колонки ▾» на «Складе»): почему колонку сейчас нельзя показать (не помещается в узком окне) —
    /// пункт недоступен, причина в надписи и подсказке; null — доступна.</param>
    public static Button Create(Control host, string name, string automationName, Func<string> tableKey,
        Func<IEnumerable<(string Key, string Title)>> columns, Action apply, Func<string, bool>? isShown = null, Func<string, string?>? unavailable = null)
    {
        var button = UiKit.Ghost(host, Text);
        button.Name = name;
        OwnerSizing.ControlHeight(button, exact: true); // 2026-12-25 (волна 2, п. 4): было Height = 44 числом
        button.VerticalAlignment = VerticalAlignment.Top;
        Avalonia.Automation.AutomationProperties.SetName(button, automationName);
        var panel = new StackPanel { Spacing = 2, MinWidth = 220 };
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft, Content = new ScrollViewer { MaxHeight = 420, Content = panel } };
        flyout.Opening += (_, _) =>
        {
            panel.Children.Clear();
            var table = tableKey();
            var keys = new List<string>();
            foreach (var (key, title) in columns())
            {
                keys.Add(key);
                var shown = isShown?.Invoke(key) ?? !OwnerColumnPrefs.IsHidden(table, key);
                var box = new CheckBox { Content = title, Tag = key, IsChecked = shown, MinHeight = 40 }; // галочка в списке — плотнее кнопки
                if (unavailable?.Invoke(key) is { Length: > 0 } reason)
                {
                    // 2026-12-26: галочка стоит, а колонки нет — непонятно; пункт серый, причина рядом и в подсказке.
                    box.Content = title + " — " + reason;
                    box.IsEnabled = false;
                    ToolTip.SetTip(box, reason);
                    ToolTip.SetShowOnDisabled(box, true);
                }
                box.IsCheckedChanged += (_, _) =>
                {
                    // 2026-12-26: явное включение главнее автоскрытия окна (раньше «Код» в узком «Складе» не включался ничем)
                    OwnerColumnPrefs.SetHidden(table, key, box.IsChecked != true);
                    OwnerColumnPrefs.SetForcedShown(table, key, box.IsChecked == true);
                    apply();
                };
                panel.Children.Add(box);
            }
            var all = UiKit.Ghost(host, Tr.T("Показать все", "Баарын көрсөтүү", "Show all", "Tümünü göster", "Hammasini ko'rsatish"));
            OwnerSizing.ControlHeight(all, exact: true);
            all.Margin = new Thickness(0, 6, 0, 0);
            all.Click += (_, _) =>
            {
                OwnerColumnPrefs.Reset(table);
                foreach (var key in keys)
                    OwnerColumnPrefs.SetForcedShown(table, key, true); // 2026-12-26: «все» — и те, что окно прятало само
                foreach (var box in panel.Children.OfType<CheckBox>())
                    box.IsChecked = true;
                apply();
            };
            panel.Children.Add(all);
        };
        button.Flyout = flyout;
        return button;
    }

    /// <summary>2026-12-26 (аудит владельца): причина «колонка не помещается» для пункта «Колонки ▾».</summary>
    public static string NoRoomText => Tr.T("не помещается в узком окне", "тар терезеге батпайт", "doesn't fit in a narrow window",
        "dar pencereye sığmıyor", "tor oynaga sig'maydi");

    /// <summary>Колонку таблицы (DataGrid) владелец спрятал в «Колонки ▾». Ключ колонки — её SortMemberPath (постоянный, не надпись).</summary>
    public static bool IsHidden(string table, DataGridColumn column) =>
        column.SortMemberPath is { Length: > 0 } key && OwnerColumnPrefs.IsHidden(table, key);
}
