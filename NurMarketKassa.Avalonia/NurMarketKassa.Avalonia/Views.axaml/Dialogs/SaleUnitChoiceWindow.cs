using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-17 (сфера «Аптека»): окно «Чем продать» — таблетка / блистер / упаковка (единицы продажи sale_units товара, база — таблетка). Кассир выбирает строку цифрой 1–9, стрелками + Enter или нажатием;
/// первая строка (таблетка) выбрана заранее, поэтому Enter ведёт себя как обычное добавление. Окно собрано в коде, цвета и шрифты — из темы (ThemedText), ширина 672 (как карточка товара).
/// Result — выбранный вариант; null — отмена (товар не добавляется).
/// </summary>
public sealed class SaleUnitChoiceWindow : Window
{
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single, MaxHeight = 360 };
    private readonly IReadOnlyList<PharmacySaleUnits.Choice> _choices;

    public PharmacySaleUnits.Choice? Result { get; private set; }

    public SaleUnitChoiceWindow(string productTitle, IReadOnlyList<PharmacySaleUnits.Choice> choices)
    {
        _choices = choices;
        Title = Tr.T("Чем продать", "Эмне менен сатуу", "Sell by", "Neyle satılsın", "Nima bilan sotish");
        SectionCards.AsModal(this, 672);

        _list.ItemsSource = choices.Select((c, i) => (Choice: c, Number: i + 1)).ToList();
        _list.ItemTemplate = new FuncDataTemplate<(PharmacySaleUnits.Choice Choice, int Number)>((row, _) => BuildRow(row));
        _list.SelectedIndex = 0;
        _list.DoubleTapped += (_, _) => Pick(_list.SelectedIndex);
        _list.Tapped += (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>() is not null) // нажатие на строку, не на пустое место списка
                Pick(_list.SelectedIndex);
        };
        _list.KeyDown += OnKeyDown;
        KeyDown += OnKeyDown;

        var cancel = SectionCards.Cancel(Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.Click += (_, _) => Close();
        var pick = SectionCards.Primary(Tr.T("Добавить в чек", "Чекке кошуу", "Add to receipt", "Fişe ekle", "Chekka qo'shish"), isDefault: false);
        pick.Click += (_, _) => Pick(_list.SelectedIndex);
        var hint = Tr.T("Цифра 1–9 — выбрать сразу, Enter — добавить выбранное.", "1–9 цифрасы — дароо тандоо, Enter — тандалганды кошуу.",
            "Press 1–9 to choose at once, Enter adds the selected one.", "1–9 tuşu hemen seçer, Enter seçileni ekler.", "1–9 raqami — darrov tanlash, Enter — tanlanganini qo'shish.");
        Content = SectionCards.Shell(productTitle, hint, _list, SectionCards.Buttons(cancel, pick));
        Opened += (_, _) => _list.Focus();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var digit = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (digit >= 0 && digit < _choices.Count)
        {
            e.Handled = true;
            Pick(digit);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Pick(_list.SelectedIndex);
        }
    }

    private void Pick(int index)
    {
        if (Result is not null || index < 0 || index >= _choices.Count)
            return;
        Result = _choices[index];
        Close(true);
    }

    private Control BuildRow((PharmacySaleUnits.Choice Choice, int Number) row)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 56, Margin = new Thickness(4, 2) };
        var number = new ThemedText("NurFontSubtitle") { Text = row.Number.ToString(CultureInfo.InvariantCulture), FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 32 };
        number.Bind(TextBlock.ForegroundProperty, number.GetResourceObservable("BrushTextSoft"));
        grid.Children.Add(number);

        var label = new ThemedText("NurFontSubtitle") { Text = row.Choice.Label, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        var price = new ThemedText("NurFontSubtitle")
        {
            Text = row.Choice.Price.ToString("N2", CultureInfo.GetCultureInfo("ru-RU")) + " " + Tr.T("сом", "сом", "som", "som", "so'm"),
            FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 120, TextAlignment = TextAlignment.Right,
        };
        price.Bind(TextBlock.ForegroundProperty, price.GetResourceObservable("BrushCatalogPrice"));
        Grid.SetColumn(price, 2);
        grid.Children.Add(price);
        return grid;
    }
}
