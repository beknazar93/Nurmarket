using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-12-07: раздел новых прав в окне «Доступы» сотрудника. Группы и названия — из каталога сервера (GET users/permissions/catalog/), значения — поля can_* сотрудника:
/// «Как раньше» (null — берётся из старого права), «Разрешено» (true), «Запрещено» (false). Уходят только изменённые поля, тем же PATCH users/employees/{id}/.</summary>
public sealed class EmployeeFuncRightsSection
{
    /// <summary>Права, которые касса уже проверяет перед действием; у остальных в списке честно написано, что касса их пока не проверяет.</summary>
    internal static readonly HashSet<string> CheckedByKassa = new(StringComparer.Ordinal)
    {
        FuncRights.StoreCheck, FuncRights.MergeDuplicates, FuncRights.PurchaseOrders, FuncRights.QuickReceipt, FuncRights.Consignment, FuncRights.TransferStock,
        FuncRights.EditLabelTemplates, FuncRights.ExportReports, FuncRights.DebtReminders, FuncRights.ViewTimesheet, FuncRights.EditTimesheet, FuncRights.UseAi,
        FuncRights.ManageSite, FuncRights.ManageOnlineOrders, FuncRights.ManageTgBot, FuncRights.UsePhoneScanner, FuncRights.UsePriceCheck,
    };

    private readonly List<(string Code, bool? Initial, ComboBox Box)> _rows = new();

    public Control View { get; private set; } = new StackPanel();

    public event Action? Changed;

    /// <summary>Только изменённые права: код → true / false / null («как раньше»).</summary>
    public IReadOnlyDictionary<string, object?> Changes =>
        _rows.Where(r => ValueOf(r.Box) != r.Initial).ToDictionary(r => r.Code, r => (object?)ValueOf(r.Box), StringComparer.Ordinal);

    private static bool? ValueOf(ComboBox box) => box.SelectedIndex switch { 1 => true, 2 => false, _ => null };

    private static int IndexOf(bool? value) => value switch { true => 1, false => 2, _ => 0 };

    /// <summary>Сервер прислал у сотрудника хотя бы одно из новых прав.</summary>
    public static bool HasNewRights(IReadOnlyDictionary<string, bool?> canFlags) => canFlags.Keys.Any(k => FuncRights.Find(k) is not null);

    /// <summary>null — показывать нечего.</summary>
    public static EmployeeFuncRightsSection? Create(FuncRightsCatalog catalog, IReadOnlyDictionary<string, bool?> canFlags)
    {
        var section = new EmployeeFuncRightsSection();
        var root = new StackPanel { Name = "FuncRightsSection", Spacing = 14 };
        root.Children.Add(new ThemedText("NurFontSubtitle")
        {
            Text = Tr.T("Права по модулям", "Модулдар боюнча укуктар", "Permissions by module", "Modüllere göre yetkiler", "Modullar bo'yicha huquqlar"),
            FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        root.Children.Add(Muted(Tr.T(
            "«Как раньше» — берётся из общего права, ничего не меняется. «Запрещено» закрывает действие этому сотруднику. На владельца и администратора эти права не действуют.",
            "«Мурдагыдай» — жалпы укуктан алынат, эч нерсе өзгөрбөйт. «Тыюу салынган» бул кызматкерге аракетти жабат. Ээсине жана администраторго бул укуктар таасир этпейт.",
            "“As before” — taken from the general permission, nothing changes. “Forbidden” closes the action for this employee. These permissions do not apply to the owner and administrators.",
            "«Eskisi gibi» — genel yetkiden alınır, hiçbir şey değişmez. «Yasak» bu personel için işlemi kapatır. Bu yetkiler sahibi ve yöneticiyi etkilemez.",
            "«Avvalgidek» — umumiy huquqdan olinadi, hech narsa o'zgarmaydi. «Taqiqlangan» bu xodim uchun amalni yopadi. Bu huquqlar egasi va administratorga ta'sir qilmaydi.")));

        foreach (var group in catalog.Groups)
        {
            // Только новые права (у старых — галочки выше) и только те поля, что сервер прислал у сотрудника.
            var rights = group.Rights.Where(r => canFlags.ContainsKey(r.Code) && (FuncRights.Find(r.Code) is not null || r.LegacyFrom is not null)
                                                 && section._rows.All(x => x.Code != r.Code)).ToList();
            if (rights.Count == 0)
                continue;
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = group.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var right in rights)
                panel.Children.Add(section.Row(catalog, right, canFlags[right.Code]));
            root.Children.Add(panel);
        }

        if (section._rows.Count == 0)
            return null;
        section.View = root;
        return section;
    }

    private Control Row(FuncRightsCatalog catalog, CatalogRight right, bool? value)
    {
        var name = right.Name;
        var box = new ComboBox
        {
            Name = "FuncRight_" + right.Code,
            ItemsSource = new[]
            {
                Tr.T("Как раньше", "Мурдагыдай", "As before", "Eskisi gibi", "Avvalgidek"),
                Tr.T("Разрешено", "Уруксат", "Allowed", "İzinli", "Ruxsat"),
                Tr.T("Запрещено", "Тыюу салынган", "Forbidden", "Yasak", "Taqiqlangan"),
            },
            SelectedIndex = IndexOf(value),
            MinWidth = 190, MinHeight = 44,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) => Changed?.Invoke();
        _rows.Add((right.Code, value, box));

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
        if (right.LegacyFrom is { } legacy && catalog.Find(legacy) is { } old)
            text.Children.Add(Muted(Tr.T($"Как раньше: по праву «{old.Name}»", $"Мурдагыдай: «{old.Name}» укугу боюнча", $"As before: by the “{old.Name}” permission",
                $"Eskisi gibi: «{old.Name}» yetkisine göre", $"Avvalgidek: «{old.Name}» huquqi bo'yicha")));
        if (!CheckedByKassa.Contains(right.Code))
            text.Children.Add(Muted(Tr.T("Касса это право пока не проверяет.", "Касса бул укукту азырынча текшербейт.", "The till does not check this permission yet.",
                "Kasa bu yetkiyi henüz denetlemiyor.", "Kassa bu huquqni hali tekshirmaydi.")));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(text);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        return grid;
    }

    private static TextBlock Muted(string text)
    {
        var block = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("BrushTextMuted"));
        return block;
    }
}
