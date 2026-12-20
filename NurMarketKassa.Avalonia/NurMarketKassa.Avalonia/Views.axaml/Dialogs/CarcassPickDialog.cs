using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>
/// 2026-12-19 («Учёт мяса по тушам», ответ Умара 18–19.12): выбор туши, с которой списать товар строки чека. Первый пункт — «Авто (FIFO)» (сервер сам берёт самую старую тушу), ниже —
/// открытые туши этого товара: номер, дата поступления, остаток веса. Нажатие на пункт сразу закрывает окно (<see cref="Picked"/>: null — «Авто»). Пункты по 52 px (сенсорный экран),
/// окно 512 px, список прокручивается — помещается на 1024×600. Полей ввода нет. Деньги не затрагивает: выбор туши цену и сумму строки не меняет.
/// </summary>
public sealed class CarcassPickDialog : Window
{
    /// <summary>Выбранная туша; null — «Авто (FIFO)» (после закрытия с результатом true).</summary>
    public ServerCarcass? Picked { get; private set; }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public CarcassPickDialog(string productTitle, IReadOnlyList<ServerCarcass> carcasses, string? currentCarcassId)
    {
        Title = T("Туша", "Союш", "Carcass", "Karkas", "Tusha");
        Width = 512;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var hint = new ThemedText("NurFontCaption")
        {
            Text = T("Списать с выбранной туши; если на ней не хватит — остаток спишется по FIFO.", "Тандалган союштан чыгарылат; жетишпесе — калганы FIFO боюнча чыгарылат.",
                "Written off from the chosen carcass; if it is not enough, the rest goes by FIFO.", "Seçilen karkastan düşülür; yetmezse kalanı FIFO ile düşülür.", "Tanlangan tushadan chiqariladi; yetmasa — qolgani FIFO bo'yicha."),
            TextWrapping = TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));

        var list = new StackPanel { Spacing = 8 };
        list.Children.Add(Row(T("Авто (FIFO)", "Авто (FIFO)", "Auto (FIFO)", "Otomatik (FIFO)", "Avto (FIFO)"), string.IsNullOrWhiteSpace(currentCarcassId), null));
        foreach (var c in carcasses)
            list.Children.Add(Row(Describe(c), string.Equals(c.Id, currentCarcassId, StringComparison.OrdinalIgnoreCase), c));

        var cancel = new Button { Content = T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), IsCancel = true, MinHeight = 44 };
        cancel.Classes.Add("modal-cancel");
        cancel.Click += (_, _) => Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel } };

        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = Title, Subtitle = productTitle, Footer = buttons,
            Content = new StackPanel
            {
                Spacing = 8,
                Children = { hint, new ScrollViewer { MaxHeight = 320, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = list } },
            },
        };
    }

    /// <summary>«№ 12 · 15.12.2026 · остаток 84,5 кг».</summary>
    public static string Describe(ServerCarcass c)
    {
        var parts = new List<string> { T($"№ {c.Number}", $"№ {c.Number}", $"No. {c.Number}", $"No. {c.Number}", $"№ {c.Number}") };
        if (c.Date is { } date)
            parts.Add(date.ToString("dd.MM.yyyy"));
        if (c.RemainingKg is { } kg)
            parts.Add(T("остаток", "калдык", "left", "kalan", "qoldiq") + " " + MoneyText.Weight(kg, "0.###") + " " + T("кг", "кг", "kg", "kg", "kg"));
        return string.Join(" · ", parts);
    }

    private Button Row(string text, bool current, ServerCarcass? carcass)
    {
        var button = new Button
        {
            Height = 52, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center,
            FontWeight = current ? FontWeight.Bold : FontWeight.SemiBold, // 2026-12-19: размер — токен темы у текста (храповик FontSize)
            Content = new ThemedText("NurFontSubtitle") { Text = (current ? "✓ " : "") + text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
        };
        button.Classes.Add(current ? "modal-primary" : "modal-cancel");
        button.Click += (_, _) =>
        {
            Picked = carcass;
            Close(true);
        };
        return button;
    }
}
