using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public enum PosAlertKind
{
    Info,
    Warning,
    Error,
    Success,
}

public partial class PosAlertDialog : Window
{
    private string _title = "";
    private string _message = "";

    public PosAlertDialog() => InitializeComponent();

    /// <param name="onMessageClick">2026-12-17 (жалоба владельца: «нажатие на сообщение сразу ведёт к оплате тарифа»): нажатие на сам текст сообщения закрывает окно и выполняет действие (оплата тарифа); null — текст обычный.</param>
    public PosAlertDialog(string title, string message, PosAlertKind kind = PosAlertKind.Info, string? buttonText = null, bool info = false, bool support = false, Action? onMessageClick = null)
    {
        InitializeComponent();
        if (onMessageClick is not null)
        {
            MessageText.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            MessageText.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                Close(true);
                Avalonia.Threading.Dispatcher.UIThread.Post(onMessageClick);
            };
        }
        Title = title;
        Shell.Title = title; // 2026-10-16: заголовок — в шапке оболочки ModalShell
        MessageText.Text = message;
        _title = title;
        _message = message;

        // Этап 3 бэклога "Доработки": "в любом случае и в любых обстоятельствах ошибки
        // должны иметь 2 кнопки" — Закрыть / Отложить ошибку. Применяется единообразно ко
        // ВСЕМ Warning/Error алертам, т.к. PosAlertDialog — единственное итоговое окно, через
        // которое проходят все ~100 мест показа ошибок в приложении (см. PosDialogs/PosMessageBox/
        // IUserPrompts — все они в итоге открывают именно это окно), так что кнопка "Отложить
        // ошибку" появляется сразу везде без правки каждого места по отдельности.
        var isErrorOrWarning = kind is PosAlertKind.Error or PosAlertKind.Warning;
        OkButton.Content = isErrorOrWarning ? Tr.T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish") : buttonText ?? Tr.T("Понятно", "Түшүнүктүү", "Got it", "Anladım", "Tushunarli");
        // 2026-10-23: info — предупреждение-напоминание (смена 23 ч), не ошибка: «Отложить ошибку» не нужна.
        DeferButton.IsVisible = isErrorOrWarning && !info;
        // 2026-11-13 (Л-9): «Написать в поддержку» — только в окне ошибки (не в предупреждении и не в подсказке).
        SupportButton.Content = Tr.T("Написать в поддержку", "Колдоого жазуу", "Contact support", "Destek ile iletişim", "Yordamga yozish");
        // 2026-12-12: support — кнопка поддержки и в обычном окне (оплата модуля: не ошибка, но «Написать в поддержку» нужна).
        SupportButton.IsVisible = (kind == PosAlertKind.Error && !info) || support;

        // 2026-10-16: красная главная кнопка — класс danger оболочки (тот же #DC2626, но с наведением).
        if (kind == PosAlertKind.Error)
            OkButton.Classes.Add("danger");
    }

    public static void Show(Window? owner, string title, string message, PosAlertKind kind = PosAlertKind.Info, string? buttonText = null, bool info = false, bool support = false, Action? onMessageClick = null)
    {
        var dlg = new PosAlertDialog(title, message, kind, buttonText, info, support, onMessageClick);
        PosDialogHost.Show(dlg, owner);
    }

    public static Task ShowAsync(Window? owner, string title, string message, PosAlertKind kind = PosAlertKind.Info, string? buttonText = null, bool info = false, Action? onMessageClick = null)
    {
        var dlg = new PosAlertDialog(title, message, kind, buttonText, info, false, onMessageClick);
        return PosDialogHost.ShowAsync(dlg, owner);
    }

    /// <summary>2026-11-13 (Л-9): обращение в поддержку с текстом этой ошибки (заголовок и сообщение) в описании.</summary>
    private async void SupportButton_Click(object? sender, RoutedEventArgs e) =>
        await SupportRequestWindow.ShowAsync(Owner as Window, "окно ошибки", $"{_title}: {_message}").ConfigureAwait(true);

    private void OkButton_Click(object? sender, RoutedEventArgs e) => Close(true);

    /// <summary>
    /// "Отложить ошибку": по спецификации кассир продолжает работу как будто ничего не было —
    /// закрывается точно так же, как обычная кнопка "Закрыть" (ни один существующий вызывающий
    /// код не различает эти два исхода), но сначала пишет запись в лог с меткой [Отложено
    /// кассиром], которую подхватывает новый экран "Логи и ошибки" (LogsAndErrorsWindow).
    /// </summary>
    private void DeferButton_Click(object? sender, RoutedEventArgs e)
    {
        PosLogger.Log($"[Отложено кассиром] {_title}: {_message}", "ERROR");
        Close(true);
    }
}
