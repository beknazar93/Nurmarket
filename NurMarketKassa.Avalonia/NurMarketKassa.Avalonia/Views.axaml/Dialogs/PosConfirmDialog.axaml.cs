using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public enum PosConfirmAccent
{
    Primary,
    Danger,
}

public partial class PosConfirmDialog : Window
{
    /// <summary>2026-10-22 (модалки, пакет 0): кнопка подтверждения по умолчанию — глагол «Продолжить» (стандарт
    /// модалки: «Да/Нет/ОК» запрещены). Свои глаголы («Удалить чек», «Закрыть смену») передаёт вызывающий.</summary>
    public static string DefaultConfirmText => Tr.T("Продолжить", "Улантуу", "Continue", "Devam et", "Davom etish");

    /// <summary>2026-10-22 (модалки, пакет 0): отказ по умолчанию — «Отмена» (Esc и ✕ нажимают её).</summary>
    public static string DefaultCancelText => Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish");

    // 2026-10-27, аудит В-9/С-18: подтверждение, открытое посреди сканирования («сумма или вес?» по весовой этикетке,
    // «Удалить чек», «Закрыть смену и потерять чек?»), принимало Enter сканера как главную кнопку (и «сумма/вес» запоминалось
    // навсегда). Enter сканера окно теперь не получает; Enter кассира, клик и касание работают как раньше.
    private readonly ScannerEnterGuard _scanGuard;

    public PosConfirmDialog()
    {
        InitializeComponent();
        _scanGuard = ScannerEnterGuard.Attach(this);
        // 2026-10-22 (модалки, пакет 0): и у окна из DI (без параметров) — «Продолжить» / «Отмена», а не «Да» / «Нет».
        CancelButton.Content = DefaultCancelText;
        ConfirmButton.Content = DefaultConfirmText;
    }

    public PosConfirmDialog(
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        PosConfirmAccent accent = PosConfirmAccent.Primary,
        bool enterCancels = false)
    {
        InitializeComponent();
        _scanGuard = ScannerEnterGuard.Attach(this);
        Title = title;
        Shell.Title = title; // 2026-10-16: заголовок — в шапке оболочки ModalShell
        MessageText.Text = message;
        // 2026-10-22 (модалки, пакет 0): умолчания — «Продолжить» / «Отмена» вместо «Да» / «Нет».
        CancelButton.Content = string.IsNullOrWhiteSpace(cancelText) ? DefaultCancelText : cancelText;
        ConfirmButton.Content = string.IsNullOrWhiteSpace(confirmText) ? DefaultConfirmText : confirmText;
        Avalonia.Automation.AutomationProperties.SetName(CancelButton, CancelButton.Content as string);
        Avalonia.Automation.AutomationProperties.SetName(ConfirmButton, ConfirmButton.Content as string);

        // 2026-10-16: опасное действие — красная главная кнопка (класс danger оболочки, тот же #DC2626).
        if (accent == PosConfirmAccent.Danger)
            ConfirmButton.Classes.Add("danger");

        // 2026-11-06 (аудит №5, Н16): окно «Товар просрочен» и ему подобные — Enter с клавиатуры = безопасная кнопка («Убрать»), а не «Продать всё равно».
        // Подтвердить можно мышью, касанием или Tab + Пробел/Enter на самой кнопке.
        if (enterCancels)
        {
            ConfirmButton.IsDefault = false;
            CancelButton.IsDefault = true;
        }
    }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        PosConfirmAccent accent = PosConfirmAccent.Primary,
        bool enterCancels = false) =>
        PosDialogHost.Show(new PosConfirmDialog(title, message, confirmText, cancelText, accent, enterCancels), owner) == true;

    /// <summary>2026-10-04, Android-касса: то же из async-кода (в Windows — прежний синхронный Show).</summary>
    public static async Task<bool> ShowModalAsync(
        Window? owner,
        string title,
        string message,
        string? confirmText = null,
        string? cancelText = null,
        PosConfirmAccent accent = PosConfirmAccent.Primary,
        bool enterCancels = false) =>
        await PosDialogHost.ShowModalAsync(new PosConfirmDialog(title, message, confirmText, cancelText, accent, enterCancels), owner).ConfigureAwait(true) == true;

    /// <summary>2026-10-20, живая проверка: окно «Товар не найден» открывается прямо во время сканирования, и
    /// следующий скан уходил в него — цифры пропадали, а Enter сканера нажимал главную кнопку «Добавить на склад».
    /// В таком окне Enter — безопасная «Пропустить», а код, пришедший со сканера, закрывает окно («Пропустить»)
    /// и передаётся дальше (<paramref name="onScan"/>, обычно — в очередь сканов чека). Ручные «Добавить на
    /// склад» мышью/касанием и Esc работают как раньше.</summary>
    public void PassScannerThrough(IBarcodeInputService scanner, Action<string> onScan)
    {
        _scanGuard.Enabled = false; // 2026-10-27: сканер здесь не отбрасывается, а закрывает окно и идёт дальше
        ConfirmButton.IsDefault = false;
        CancelButton.IsDefault = true;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key != Key.Escape)
                scanner.ProcessKeyDown(e);
        }, RoutingStrategies.Tunnel);

        void OnScanned(string code)
        {
            if (_scanPassed)
                return;
            _scanPassed = true;
            onScan(code);
            Close(false);
        }

        scanner.BarcodeScanned += OnScanned;
        Closed += (_, _) => scanner.BarcodeScanned -= OnScanned;
    }

    private bool _scanPassed;

    /// <summary>2026-12-17 (тихая установка обновления): отсчёт до автоматического «Подтвердить». Каждую секунду текст и кнопка обновляются, на нуле окно закрывается как «Подтвердить».
    /// «Позже»/Esc останавливают отсчёт (окно закрывается с «Отмена»).</summary>
    /// <param name="seconds">Сколько секунд ждать.</param>
    /// <param name="message">Текст окна для оставшихся секунд.</param>
    /// <param name="confirmLabel">Подпись главной кнопки для оставшихся секунд.</param>
    public void StartCountdown(int seconds, Func<int, string> message, Func<int, string> confirmLabel)
    {
        var left = seconds;
        void Render()
        {
            MessageText.Text = message(left);
            ConfirmButton.Content = confirmLabel(left);
        }
        Render();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            left--;
            if (left <= 0)
            {
                timer.Stop();
                Close(true);
                return;
            }
            Render();
        };
        Closed += (_, _) => timer.Stop();
        Opened += (_, _) => timer.Start();
    }

    /// <summary>2026-12-20: какую из главных кнопок нажали: 0 — основная (ConfirmButton), 1 — вторая (<see cref="AddSecondChoice"/>). Смотреть, только если окно закрылось с true.</summary>
    public int Choice { get; private set; }

    /// <summary>2026-12-20 (окно «старая этикетка весов»: какой из двух товаров добавить): вторая равноправная кнопка между «Отмена» и основной.
    /// Окно шире, у кнопок перенос строки — длинные названия товаров не налезают друг на друга.</summary>
    public void AddSecondChoice(string text)
    {
        if (ConfirmButton.Parent is not Panel footer)
            return;
        Width = 680;
        var second = new Button
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center },
            MaxWidth = 220,
        };
        second.Classes.Add("modal-secondary");
        Avalonia.Automation.AutomationProperties.SetName(second, text);
        second.Click += (_, _) =>
        {
            Choice = 1;
            Close(true);
        };
        footer.Children.Insert(footer.Children.IndexOf(ConfirmButton), second);
        if (ConfirmButton.Content is string first)
        {
            ConfirmButton.Content = new TextBlock { Text = first, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };
            ConfirmButton.MaxWidth = 220;
        }
        CancelButton.MaxWidth = 160;
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void ConfirmButton_Click(object? sender, RoutedEventArgs e)
    {
        Choice = 0;
        Close(true);
    }
}
