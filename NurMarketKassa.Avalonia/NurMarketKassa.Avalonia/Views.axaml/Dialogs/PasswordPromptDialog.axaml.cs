using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class PasswordPromptDialog : Window, ICashierBadgeScanTarget
{
    private readonly string _expectedPassword;
    private readonly System.Func<string, bool>? _validator;
    // 2026-12-05 (просьба владельца): удаление из чека — это окно принимает и скан бейджа администратора или владельца.
    private RemovalBadgeApproval? _badgeApproval;
    private bool _badgeBusy;
    private bool _closed;

    /// <summary>2026-12-05: имя старшего, чей бейдж закрыл окно; null — подтвердили кодом или отменили.</summary>
    public string? BadgeApprover { get; private set; }

    public PasswordPromptDialog()
    {
        InitializeComponent();
        _expectedPassword = "";
    }

    public PasswordPromptDialog(string title, string message, string expectedPassword)
    {
        InitializeComponent();
        _expectedPassword = expectedPassword;
        Title = title;
        Shell.Title = title; // 2026-10-17, этап 3: заголовок — в шапке ModalShell
        MessageText.Text = message;
        Opened += (_, _) => PasswordBox.Focus();
    }

    /// <summary>2026-09-08: вариант с произвольной проверкой ввода вместо сравнения с одним
    /// заранее известным паролем — нужен для личных кодов сотрудников (EmployeeAccessGate),
    /// где верных значений несколько (свой код у каждого сотрудника).</summary>
    public PasswordPromptDialog(string title, string message, System.Func<string, bool> validator)
    {
        InitializeComponent();
        _expectedPassword = "";
        _validator = validator;
        Title = title;
        Shell.Title = title; // 2026-10-17, этап 3: заголовок — в шапке ModalShell
        MessageText.Text = message;
        Opened += (_, _) => PasswordBox.Focus();
    }

    /// <summary>Показывает диалог и сверяет ввод с паролем кассы (Company.cashier_password)
    /// прямо здесь — при неверном пароле окно не закрывается, а показывает ошибку.</summary>
    public static bool Show(Window? owner, string title, string message, string expectedPassword) =>
        PosDialogHost.Show(new PasswordPromptDialog(title, message, expectedPassword), owner) == true;

    public static bool Show(Window? owner, string title, string message, System.Func<string, bool> validator) =>
        PosDialogHost.Show(new PasswordPromptDialog(title, message, validator), owner) == true;

    /// <summary>2026-12-05: разрешить подтверждение бейджем старшего (кроме кода). Вызывается только окнами удаления из чека.</summary>
    internal void AllowSeniorBadge(RemovalBadgeApproval approval)
    {
        _badgeApproval = approval;
        BadgeText.Text = BadgeHintText();
        BadgeText.IsVisible = true;
        Closed += (_, _) => _closed = true;
    }

    private static string BadgeHintText() => Tr.T("Или отсканируйте бейдж администратора или владельца.", "Же администратордун же ээсинин бейджин сканерлеңиз.",
        "Or scan an administrator's or owner's badge.", "Veya yönetici ya da sahip rozetini okutun.", "Yoki administrator yoxud egasining beydjini skanerlang.");

    /// <summary>Скан бейджа (перехвачен CashierBadgeInputGuard до поля ввода). Без разрешения — отбрасывается, как раньше. Строка — секрет.</summary>
    public async void OnCashierBadgeScanned(string raw)
    {
        if (_badgeApproval is not { } approval)
        {
            PosLogger.Log("Скан QR-бейджа в окне ввода кода — отброшен (здесь бейдж не принимается).", "AUTH");
            return;
        }
        if (_badgeBusy || _closed)
            return;
        _badgeBusy = true;
        try
        {
            ErrorText.IsVisible = false;
            PasswordBox.Text = "";
            ConfirmButton.IsEnabled = false;
            BadgeText.Text = Tr.T("Проверяю бейдж на сервере…", "Бейдж серверде текшерилүүдө…", "Checking the badge on the server…", "Rozet sunucuda doğrulanıyor…", "Beydj serverda tekshirilmoqda…");
            var result = await approval.ApproveAsync(raw, record => CashierBadgePinWindow.AskAsync(this, record.Name, approval: true)).ConfigureAwait(true);
            if (_closed)
                return; // окно уже отменили — поздний ответ ничего не подтверждает
            if (result.Approved)
            {
                BadgeApprover = result.Name;
                Close(true);
                return;
            }
            ShowBadgeError(RemovalBadgeApproval.Message(result));
        }
        catch (System.Exception ex) when (ex is not System.OutOfMemoryException)
        {
            PosLogger.Log($"Подтверждение удаления бейджем не выполнено ({ex.GetType().Name}).", "WARNING");
            if (!_closed)
                ShowBadgeError(RemovalBadgeApproval.Message(new RemovalBadgeResult(RemovalBadgeStatus.Unverifiable)));
        }
        finally
        {
            _badgeBusy = false;
            if (!_closed)
            {
                ConfirmButton.IsEnabled = true;
                BadgeText.Text = BadgeHintText();
                PasswordBox.Focus();
            }
        }
    }

    private void ShowBadgeError(string text)
    {
        ErrorText.Text = text;
        ErrorText.IsVisible = text.Length > 0;
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void ConfirmButton_Click(object? sender, RoutedEventArgs e) => TryConfirm();

    private void PasswordBox_KeyDown(object? sender, KeyEventArgs e)
    {
        // 2026-10-22 (модалки, пакет 2): Enter обработан здесь — кнопка по умолчанию не проверяет пароль второй раз.
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryConfirm();
        }
    }

    private void TryConfirm()
    {
        var entered = PasswordBox.Text ?? "";
        var accepted = _validator != null
            ? _validator(entered)
            : !string.IsNullOrEmpty(_expectedPassword) && string.Equals(entered, _expectedPassword, System.StringComparison.Ordinal);
        if (accepted)
        {
            Close(true);
            return;
        }

        ErrorText.Text = Tr.T("Неверный пароль.", "Сырсөз туура эмес.", "Incorrect password.", "Yanlış şifre.", "Parol noto'g'ri.");
        ErrorText.IsVisible = true;
        PasswordBox.Text = "";
        PasswordBox.Focus();
    }
}
