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

    // 2026-12-23 (аудит №3 кассы, п. 8, У-2/У-3/У-4): PIN владельца проверяет сервер прямо в этом окне — «Проверяю PIN…», кнопки заняты, ошибка красным здесь же (одно сообщение,
    // без второго окна поверх). Неверный PIN — повтор в том же окне (не больше 3 попыток), «нет связи»/блокировка — текст здесь же, «Отмена» закрывает. Пустой ввод — «Введите PIN».
    private System.Func<string, System.Threading.Tasks.Task<NurMarketKassa.Core.Contracts.CodeCheckReply>>? _serverCheck;
    private bool _checking;
    private int _wrongLeft = 3;
    private bool _attemptsOver; // 2026-12-23 (аудит №4, У-2): три неверных PIN — дальше только «Отмена»

    /// <summary>2026-12-23: включить проверку кода на сервере в окне. Отменённое окно поздний ответ не подтверждает.</summary>
    internal void UseServerCheck(System.Func<string, System.Threading.Tasks.Task<NurMarketKassa.Core.Contracts.CodeCheckReply>> check, int attempts = 3)
    {
        _serverCheck = check;
        _wrongLeft = System.Math.Max(1, attempts);
        Closed += (_, _) => _closed = true;
    }

    /// <summary>2026-12-23: идёт ли сейчас проверка на сервере (для тестов окна).</summary>
    internal bool IsChecking => _checking;

    // 2026-12-23: Task, а не async void (храповик FireAndForgetRatchetTests); сбой — в журнал через FireAndForget.
    private async System.Threading.Tasks.Task TryServerConfirmAsync(System.Func<string, System.Threading.Tasks.Task<NurMarketKassa.Core.Contracts.CodeCheckReply>> check)
    {
        if (_checking || _closed || _badgeBusy || _attemptsOver)
            return;
        var entered = (PasswordBox.Text ?? "").Trim();
        if (entered.Length == 0)
        {
            ShowBadgeError(Tr.T("Введите PIN.", "PIN кодду киргизиңиз.", "Enter the PIN.", "PIN'i girin.", "PIN kodni kiriting."));
            PasswordBox.Focus();
            return;
        }
        _checking = true;
        ErrorText.IsVisible = false;
        ConfirmButton.IsEnabled = false;
        PasswordBox.IsEnabled = false;
        StatusText.Text = Tr.T("Проверяю PIN на сервере…", "PIN серверде текшерилүүдө…", "Checking the PIN on the server…", "PIN sunucuda doğrulanıyor…", "PIN serverda tekshirilmoqda…");
        StatusText.IsVisible = true;
        NurMarketKassa.Core.Contracts.CodeCheckReply reply;
        try
        {
            reply = await check(entered).ConfigureAwait(true);
        }
        catch (System.Exception ex) when (ex is not System.OutOfMemoryException)
        {
            PosLogger.Log($"Проверка PIN в окне не выполнена ({ex.GetType().Name}).", "WARNING");
            reply = new NurMarketKassa.Core.Contracts.CodeCheckReply(false, Tr.T("Не удалось проверить PIN. Повторите.", "PIN кодду текшерүү мүмкүн болгон жок. Кайталаңыз.",
                "The PIN could not be checked. Try again.", "PIN doğrulanamadı. Tekrar deneyin.", "PIN kodni tekshirib bo'lmadi. Qayta urinib ko'ring."), false);
        }
        finally
        {
            _checking = false;
        }
        if (_closed)
            return; // окно уже отменили — поздний ответ ничего не подтверждает
        StatusText.IsVisible = false;
        ConfirmButton.IsEnabled = true;
        PasswordBox.IsEnabled = true;
        PasswordBox.Text = "";
        if (reply.Ok)
        {
            Close(true);
            return;
        }
        if (reply.Final)
        {
            // 2026-12-26 (логи сервера: касса 4 раза слала PIN и 4 раза получала 400 pin_not_set): PIN не задан — любой код получит тот же отказ.
            // Текст причины остаётся в окне, ввод и «Подтвердить» выключены, кассир закрывает окно «Отменой».
            _attemptsOver = true;
            ShowBadgeError(reply.Error ?? "");
            ConfirmButton.IsEnabled = false;
            PasswordBox.IsEnabled = false;
            CancelButton.Focus();
            return;
        }
        if (reply.Wrong && --_wrongLeft <= 0)
        {
            // 2026-12-23 (аудит №4 кассы, п. 10, У-2): после трёх неверных PIN окно раньше закрывалось молча, дальше только «не хватает товара». Теперь — ясное сообщение
            // в этом же окне, ввод и «Подтвердить» выключены; закрывает кассир («Отмена» / Esc) — PIN не принят.
            _attemptsOver = true;
            // 2026-12-23 (ответ бэкенда #0019a): текст сервера (pin_invalid + attempts_left, pin_locked + retry_after) — первой строкой, чтобы кассир видел и его.
            ShowBadgeError((string.IsNullOrWhiteSpace(reply.Error) ? "" : reply.Error.Trim() + "\n") + Tr.T("Попытки закончились: PIN не принят. Нажмите «Отмена» и позовите владельца.", "Аракеттер бүттү: PIN кабыл алынган жок. «Жокко чыгаруу» баскычын басып, ээсин чакырыңыз.",
                "No attempts left: the PIN was not accepted. Press “Cancel” and call the owner.", "Deneme hakkı bitti: PIN kabul edilmedi. «İptal»e basın ve sahibi çağırın.",
                "Urinishlar tugadi: PIN qabul qilinmadi. «Bekor qilish»ni bosing va egasini chaqiring."));
            ConfirmButton.IsEnabled = false;
            PasswordBox.IsEnabled = false;
            CancelButton.Focus();
            return;
        }
        ShowBadgeError(reply.Error ?? Tr.T("Неверный PIN.", "PIN туура эмес.", "Wrong PIN.", "Yanlış PIN.", "PIN noto'g'ri."));
        PasswordBox.Focus();
    }

    private void TryConfirm()
    {
        if (_serverCheck is { } serverCheck)
        {
            TryServerConfirmAsync(serverCheck).FireAndForget("окно PIN: проверка на сервере");
            return;
        }
        var entered = PasswordBox.Text ?? "";
        var accepted = _validator != null
            ? _validator(entered)
            : !string.IsNullOrEmpty(_expectedPassword) && string.Equals(entered, _expectedPassword, System.StringComparison.Ordinal);
        if (accepted)
        {
            Close(true);
            return;
        }

        // 2026-12-23 (аудит №3 кассы, У-4): пустой ввод — «Введите пароль», а не «Неверный пароль».
        ErrorText.Text = entered.Length == 0
            ? Tr.T("Введите пароль или PIN.", "Сырсөздү же PIN кодду киргизиңиз.", "Enter the password or PIN.", "Şifreyi veya PIN'i girin.", "Parol yoki PIN kodni kiriting.")
            : Tr.T("Неверный пароль.", "Сырсөз туура эмес.", "Incorrect password.", "Yanlış şifre.", "Parol noto'g'ri.");
        ErrorText.IsVisible = true;
        PasswordBox.Text = "";
        PasswordBox.Focus();
    }
}
