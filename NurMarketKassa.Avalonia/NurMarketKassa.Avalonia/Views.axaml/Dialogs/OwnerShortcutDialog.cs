using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (этап 3 «касса и программа владельца вместе»): вопрос или сообщение о программе владельца с двумя кнопками.
/// Результат ShowDialog: true — главная кнопка, false — вторая, null — окно закрыли (Esc, крестик) без выбора.</summary>
public sealed class OwnerShortcutDialog : Window
{
    public OwnerShortcutDialog(string title, string text, string primaryText, string secondaryText)
    {
        Title = title;
        Width = 600; // помещается на 1024×768 и 1366×768
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var body = new TextBlock { Name = "OwnerShortcutText", Text = text, FontSize = 15, TextWrapping = TextWrapping.Wrap };
        var secondary = new Button { Name = "OwnerShortcutSecondary", Content = secondaryText, MinHeight = 44, Margin = new Thickness(8, 4, 0, 0) };
        secondary.Classes.Add("modal-cancel");
        secondary.Click += (_, _) => Close((bool?)false);
        var primary = new Button { Name = "OwnerShortcutPrimary", Content = primaryText, MinHeight = 44, Margin = new Thickness(8, 4, 0, 0) };
        primary.Classes.Add("modal-primary");
        primary.Click += (_, _) => Close((bool?)true);

        var shell = new ModalShell
        {
            Margin = new Thickness(16), Title = title,
            Footer = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { secondary, primary } },
            Content = body,
        };
        Content = shell;
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape)
                return;
            e.Handled = true;
            Close((bool?)null);
        };
        Opened += (_, _) => this.FitToKassaScreen();
    }
}
